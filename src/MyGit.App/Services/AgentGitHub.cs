using MyGit.Agents;
using MyGit.Core.Repositories;
using MyGit.GitHub.PullRequests;
using Octokit;

namespace MyGit.App.Services;

/// <summary>
/// GitHub for agents, through the account signed in to My Git: the repository is the one its origin points at.
/// GitHub's refusals come back as messages the agent can act on.
/// </summary>
public sealed class AgentGitHub(
    PullRequestService pullRequests, PullRequestDetailsService details, GitHubStackService stacks, RepositoryService repositories) : IAgentGitHub
{
    public Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
            (IReadOnlyList<AgentPullRequest>)[.. (await pullRequests.ListAsync(repository)).Select(ToAgent)], cancellationToken);

    public Task<AgentPullRequestDetails> GetPullRequestAsync(string repositoryPath, int number, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository => ToAgent(await details.GetAsync(repository, number, cancellationToken)), cancellationToken);

    public Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository => ToAgent(await pullRequests.CreateAsync(repository, head, @base, title, body, draft)), cancellationToken);

    public Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            await pullRequests.UpdateBaseAsync(repository, number, @base);
            return true;
        }, cancellationToken);

    public Task MergeAsync(string repositoryPath, int number, string method, string? expectedHead, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            await pullRequests.MergeAsync(repository, number, method, expectedHead);
            return true;
        }, cancellationToken);

    public Task<string> GetBodyAsync(string repositoryPath, int number, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository => await pullRequests.GetBodyAsync(repository, number) ?? string.Empty, cancellationToken);

    public Task SetBodyAsync(string repositoryPath, int number, string body, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            await pullRequests.UpdateBodyAsync(repository, number, body);
            return true;
        }, cancellationToken);

    // As the Stacks tab's Create PRs does: continue the stack GitHub already has for the bottom ones, or make one.
    public Task<string?> LinkStackAsync(string repositoryPath, IReadOnlyList<int> bottomFirst, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            GitHubStack? existing = null;
            foreach (var number in bottomFirst)
            {
                if ((existing = await stacks.FindAsync(repository, number)) is not null)
                {
                    break;
                }
            }

            return StackLink.Plan(bottomFirst, existing) switch
            {
                StackLink.Create create => $"linked as stack #{(await stacks.CreateAsync(repository, create.PullRequests)).Number} on GitHub",
                StackLink.Add add => $"added {string.Join(", ", add.PullRequests.Select(number => $"#{number}"))} to stack #{(await stacks.AddAsync(repository, add.Stack, add.PullRequests)).Number} on GitHub",
                StackLink.Mismatch mismatch => $"stack #{mismatch.Stack} on GitHub holds other pull requests, so it was left as it is",
                _ => existing is null ? null : $"in stack #{existing.Number} on GitHub",
            };
        }, cancellationToken);

    private async Task<T> CallAsync<T>(string repositoryPath, Func<GitHubRepositoryId, Task<T>> call, CancellationToken cancellationToken)
    {
        if (!pullRequests.IsSignedIn)
        {
            throw new AgentToolException("My Git isn't signed in to GitHub. The user signs in with the account button, top right.");
        }

        var remote = await repositories.GetRemoteUrlAsync(repositoryPath, cancellationToken: cancellationToken);
        var repository = GitHubRepositoryId.FromNormalizedRemote(remote is null ? null : RepositoryService.NormalizeRemoteUrl(remote))
            ?? throw new AgentToolException("This repository's origin isn't on GitHub.");
        try
        {
            return await call(repository);
        }
        catch (PullRequestException exception)
        {
            throw new AgentToolException($"GitHub refused: {exception.Message}");
        }
        catch (ApiException exception)
        {
            pullRequests.HandleRejected(exception);
            throw new AgentToolException($"GitHub refused: {exception.ApiError?.Message ?? exception.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentToolException("GitHub took too long to answer. Try again in a moment.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            pullRequests.HandleRejected(exception);
            throw new AgentToolException($"Couldn't reach GitHub: {exception.Message}");
        }
    }

    private static AgentPullRequest ToAgent(PullRequestInfo pullRequest) => new(
        pullRequest.Number, pullRequest.Title, pullRequest.Url, pullRequest.HeadBranch, pullRequest.BaseBranch,
        pullRequest.State.ToString().ToLowerInvariant(), pullRequest.HeadSha);

    private static AgentPullRequestDetails ToAgent(PullRequestDetails pullRequest) => new(
        pullRequest.Number, pullRequest.Title, pullRequest.Url, pullRequest.Head, pullRequest.Base,
        pullRequest.State.ToString().ToLowerInvariant(), pullRequest.Author, pullRequest.Body, pullRequest.ReviewDecision, pullRequest.Mergeable,
        pullRequest.CheckState.ToString().ToLowerInvariant(),
        [.. pullRequest.Checks.Select(check => new AgentCheck(check.Name, check.State.ToString().ToLowerInvariant(), check.Url))],
        [.. pullRequest.Reviews.Select(review => new AgentReview(review.Author, review.State, review.Body, review.At))],
        [.. pullRequest.Comments.Select(comment => new AgentComment(comment.Author, comment.Body, comment.At))],
        [.. pullRequest.Threads.Select(thread => new AgentThread(
            thread.Path, thread.Line, thread.IsResolved, [.. thread.Comments.Select(comment => new AgentComment(comment.Author, comment.Body, comment.At))]))]);
}
