using MyGit.Agents;
using MyGit.Core.Repositories;
using MyGit.GitHub.PullRequests;
using Octokit;

namespace MyGit.App.Services;

/// <summary>
/// GitHub for agents, through the account signed in to My Git: the repository is the one its origin points at.
/// GitHub's refusals come back as messages the agent can act on.
/// </summary>
public sealed class AgentGitHub(PullRequestService pullRequests, RepositoryService repositories) : IAgentGitHub
{
    public Task<IReadOnlyList<AgentPullRequest>> ListPullRequestsAsync(string repositoryPath, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
            (IReadOnlyList<AgentPullRequest>)[.. (await pullRequests.ListAsync(repository)).Select(ToAgent)], cancellationToken);

    public Task<AgentPullRequest> CreatePullRequestAsync(
        string repositoryPath, string head, string @base, string title, string body, bool draft, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository => ToAgent(await pullRequests.CreateAsync(repository, head, @base, title, body, draft)), cancellationToken);

    public Task SetBaseAsync(string repositoryPath, int number, string @base, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            await pullRequests.UpdateBaseAsync(repository, number, @base);
            return true;
        }, cancellationToken);

    public Task MergeAsync(string repositoryPath, int number, string method, CancellationToken cancellationToken) =>
        CallAsync(repositoryPath, async repository =>
        {
            await pullRequests.MergeAsync(repository, number, method);
            return true;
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
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            throw new AgentToolException($"Couldn't reach GitHub: {exception.Message}");
        }
    }

    private static AgentPullRequest ToAgent(PullRequestInfo pullRequest) => new(
        pullRequest.Number, pullRequest.Title, pullRequest.Url, pullRequest.HeadBranch, pullRequest.BaseBranch,
        pullRequest.State.ToString().ToLowerInvariant());
}
