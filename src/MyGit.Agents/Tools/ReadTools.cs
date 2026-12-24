using System.ComponentModel;
using MyGit.Agents.Commands;
using MyGit.Core.Changes;
using MyGit.Core.Git;
using MyGit.Core.Operations;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;
using MyGit.Core.Sync;

namespace MyGit.Agents.Tools;

/// <summary>
/// Commands that only look (every paired agent can use them). They run the same code the app's views use, so an agent
/// sees what My Git shows. What plain git tells just as well (diffs, the log) isn't here.
/// </summary>
public sealed class ReadTools(
    AgentCaller caller,
    AgentRepositories repositories,
    RepositoryService repositoryService,
    ChangesService changes,
    StackService stacks,
    SyncService sync,
    OperationService operations)
{
    [AgentCommand("repos", "The repositories in My Git, and the branch each is on")]
    [Description("The repositories added to My Git, with the branch each is on. Any of these names works with --repo.")]
    public async Task<IReadOnlyList<RepositoryResult>> ListRepositories(CancellationToken cancellationToken)
    {
        caller.Require(AgentLevel.Read);
        var results = new List<RepositoryResult>();
        foreach (var repository in repositories.All)
        {
            string? branch = null;
            var exists = Directory.Exists(repository.Path);
            if (exists)
            {
                try
                {
                    branch = await repositoryService.GetCurrentBranchAsync(repository.Path, cancellationToken);
                }
                catch (GitCommandException)
                {
                    // Not a repository anymore; listed with no branch.
                }
            }

            results.Add(new RepositoryResult(repository.Name, repository.Path, branch, exists));
        }

        return results;
    }

    [AgentCommand("status", "The branch, ahead and behind, what stopped halfway, and the changed files")]
    [Description("The working tree: the branch, its upstream and how far ahead and behind it is (as of the last fetch), a rebase, merge, cherry-pick or revert that stopped halfway (operation), and the files that are staged and unstaged (a file can be in both when only part of it is staged; files with conflicts have kind Conflicted).")]
    public Task<StatusResult> GetStatus(
        [Description(ToolText.RepositoryArgument)] string repository,
        CancellationToken cancellationToken) =>
        Git(async () =>
        {
            var path = Resolve(repository);
            var status = await changes.GetStatusAsync(path, cancellationToken);
            var tracking = await sync.GetTrackingAsync(path, cancellationToken);
            var operation = await operations.GetStateAsync(path, cancellationToken);
            return new StatusResult(
                tracking.Branch, tracking.Upstream, tracking.Ahead, tracking.Behind,
                operation.IsActive ? OperationResult.From(operation) : null,
                [.. status.Staged.Select(FileResult.From)], [.. status.Unstaged.Select(FileResult.From)]);
        });

    [AgentCommand("stack list", "The stacks, with their branches bottom first")]
    [Description("The stacks of branches in My Git: each one's trunk and its branches bottom first, each with its parent, commit count and whether it needs a restack.")]
    public Task<IReadOnlyList<StackResult>> ListStacks(
        [Description(ToolText.RepositoryArgument)] string repository,
        CancellationToken cancellationToken) =>
        Git(async () =>
        {
            var all = await stacks.GetStacksAsync(Resolve(repository), cancellationToken);
            return (IReadOnlyList<StackResult>)[.. all.Select(stack => new StackResult(
                stack.Trunk,
                stack.NeedsRestack,
                [.. stack.Branches.Select(branch => new StackBranchResult(branch.Name, branch.Parent, branch.CommitCount, branch.NeedsRestack))]))];
        });

    private string Resolve(string repository) => repositories.Resolve(repository);

    // Every tool checks the level first, and git's own error goes back to the agent as the tool's error.
    private async Task<T> Git<T>(Func<Task<T>> run)
    {
        caller.Require(AgentLevel.Read);
        try
        {
            return await run();
        }
        catch (Exception exception) when (exception is GitCommandException or InvalidOperationException)
        {
            throw new AgentToolException(exception.Message);
        }
    }
}

public sealed record RepositoryResult(string Name, string Path, string? Branch, bool Exists);

public sealed record FileResult(string Path, string Kind, string? OriginalPath)
{
    public static FileResult From(FileChange change) => new(change.Path, change.Kind.ToString(), change.OriginalPath);
}

/// <param name="Ahead">Commits to push; 0 when there's no upstream.</param>
/// <param name="Behind">Commits to pull.</param>
/// <param name="Operation">What stopped halfway, or null.</param>
public sealed record StatusResult(
    string? Branch,
    string? Upstream,
    int Ahead,
    int Behind,
    OperationResult? Operation,
    IReadOnlyList<FileResult> Staged,
    IReadOnlyList<FileResult> Unstaged);

/// <param name="Kind">"Rebase", "Merge", "CherryPick" or "Revert".</param>
/// <param name="Commit">The commit it stopped at (its message's first line).</param>
public sealed record OperationResult(string Kind, string? Branch, string? Onto, int Step, int TotalSteps, string? Commit)
{
    public static OperationResult From(OperationState state) =>
        new(state.Kind.ToString(), state.Branch, state.Onto, state.Step, state.TotalSteps, state.CurrentCommit);
}

public sealed record StackBranchResult(string Name, string Parent, int CommitCount, bool NeedsRestack);

public sealed record StackResult(string Trunk, bool NeedsRestack, IReadOnlyList<StackBranchResult> Branches);
