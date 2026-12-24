using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using MyGit.Agents.Commands;
using MyGit.Core.Branches;
using MyGit.Core.Changes;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Operations;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;
using MyGit.Core.Sync;

namespace MyGit.Agents.Tools;

/// <summary>
/// Tools that only look (every paired agent can use them). They run the same code the app's views use, so an agent
/// sees what My Git shows: stacks, ahead/behind, branches whose upstream is gone.
/// </summary>
[McpServerToolType]
public sealed class ReadTools(
    AgentCaller caller,
    AgentRepositories repositories,
    RepositoryService repositoryService,
    ChangesService changes,
    DiffService diffs,
    HistoryService history,
    BranchService branches,
    StackService stacks,
    SyncService sync,
    OperationService operations)
{
    private const int MaxLogCount = 200;
    private const int MaxComparedCommits = 100;

    [AgentCommand("repos", "The repositories in My Git, and the branch each is on")]
    [McpServerTool(Name = "list_repositories", ReadOnly = true, Idempotent = true)]
    [Description("The repositories added to My Git, with the branch each is on. Other tools take one of these names as \"repository\".")]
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
    [McpServerTool(Name = "get_status", ReadOnly = true, Idempotent = true)]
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

    [McpServerTool(Name = "get_diff", ReadOnly = true, Idempotent = true)]
    [Description("The diff of one changed file in the working tree, as a unified diff.")]
    public Task<string> GetDiff(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The file's path from get_status, relative to the repository, with forward slashes.")] string path,
        [Description("true: what's staged for this file. false (default): what isn't staged yet.")] bool staged = false,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var root = Resolve(repository);
            var status = await changes.GetStatusAsync(root, cancellationToken);
            var file = (staged ? status.Staged : status.Unstaged).FirstOrDefault(change => change.Path == path)
                ?? throw new AgentToolException(
                    $"\"{path}\" has no {(staged ? "staged" : "unstaged")} changes. get_status lists the files that do.");
            return FormatDiff(await diffs.GetDiffAsync(root, file, staged, cancellationToken));
        });

    [McpServerTool(Name = "get_log", ReadOnly = true, Idempotent = true)]
    [Description("Commits, newest first, with the branches and tags on each. By default the current branch's (and its upstream's); pass branch, path or text to look for certain ones.")]
    public Task<IReadOnlyList<CommitResult>> GetLog(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("How many commits (default 30, at most 200).")] int count = 30,
        [Description("Commits to skip first, to page back.")] int skip = 0,
        [Description("Optional: a branch, tag or commit id to start from.")] string? branch = null,
        [Description("Optional: only commits that changed this file (also under its earlier names).")] string? path = null,
        [Description("Optional: only commits with this text in their message.")] string? text = null,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var root = Resolve(repository);
            skip = Math.Max(0, skip);
            count = Math.Clamp(count, 1, MaxLogCount);
            var from = string.IsNullOrWhiteSpace(branch) ? null : await ResolveCommitAsync(root, branch, cancellationToken);
            var commits = from is null && string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(text)
                ? await history.GetCommitsAsync(root, skip, count, cancellationToken: cancellationToken)
                : await history.SearchAsync(root, new CommitSearch(from, string.IsNullOrWhiteSpace(path) ? null : path, text), skip, count, cancellationToken);
            commits = await history.ClassifyRefsAsync(root, commits, cancellationToken);
            return (IReadOnlyList<CommitResult>)[.. commits.Select(CommitResult.From)];
        });

    [McpServerTool(Name = "get_commit", ReadOnly = true, Idempotent = true)]
    [Description("One commit: its full message, author, parents and the files it changed. Pass path for that file's diff in the commit too, or include_diff=true for the whole diff.")]
    public Task<CommitDetailsResult> GetCommit(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("A commit id (full or short), branch or tag.")] string commit,
        [Description("Optional: a file the commit changed, to include its diff.")] string? path = null,
        [Description("true: include the diff of every file (cut when it's very long).")] bool include_diff = false,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var root = Resolve(repository);
            var sha = await ResolveCommitAsync(root, commit, cancellationToken);
            var details = await history.GetDetailsAsync(root, sha, cancellationToken);
            string? diff = null;
            if (path is not null)
            {
                var file = details.Files.FirstOrDefault(change => change.Path == path)
                    ?? throw new AgentToolException($"Commit {details.Sha[..7]} didn't change \"{path}\".");
                diff = FormatDiff(await history.GetFileDiffAsync(root, details, file, cancellationToken));
            }
            else if (include_diff)
            {
                diff = ToolText.CutDiff(await history.GetCommitPatchAsync(root, details, cancellationToken));
            }

            return new CommitDetailsResult(
                details.Sha, details.Parents, details.Author, details.AuthorEmail, details.AuthoredAt, details.Message,
                [.. details.Files.Select(FileResult.From)], diff);
        });

    [McpServerTool(Name = "compare_branches", ReadOnly = true, Idempotent = true)]
    [Description("What a branch has that another doesn't, as its pull request would show it: the commits, the files and the diff since they split (the diff is cut when it's very long; pass path for one file's).")]
    public Task<ComparisonResult> CompareBranches(
        [Description(ToolText.RepositoryArgument)] string repository,
        [Description("The branch to compare with (e.g. \"origin/main\", or the parent in a stack); a tag or commit id works too.")] string @base,
        [Description("The branch with the changes. Default: where you are now.")] string? head = null,
        [Description("Optional: only this file's diff.")] string? path = null,
        [Description("false: only the commits and files, without the diff.")] bool include_diff = true,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var root = Resolve(repository);
            var from = await ResolveCommitAsync(root, @base, cancellationToken);
            var to = await ResolveCommitAsync(root, string.IsNullOrWhiteSpace(head) ? "HEAD" : head, cancellationToken);
            var comparison = await history.CompareAsync(root, from, to, string.IsNullOrWhiteSpace(path) ? null : path, cancellationToken);
            var commits = await history.SearchAsync(root, new CommitSearch($"{from}..{to}"), 0, MaxComparedCommits, cancellationToken);
            return new ComparisonResult(
                comparison.MergeBase,
                [.. (await history.ClassifyRefsAsync(root, commits, cancellationToken)).Select(CommitResult.From)],
                [.. comparison.Files.Select(FileResult.From)],
                include_diff ? ToolText.CutDiff(comparison.Patch) : null);
        });

    [McpServerTool(Name = "list_branches", ReadOnly = true, Idempotent = true)]
    [Description("Local branches (with upstream, ahead/behind since the last fetch, and whether the upstream was deleted, e.g. after a merged PR) and remote branches not checked out yet.")]
    public Task<BranchesResult> ListBranches(
        [Description(ToolText.RepositoryArgument)] string repository,
        CancellationToken cancellationToken) =>
        Git(async () =>
        {
            var list = await branches.ListAsync(Resolve(repository), cancellationToken);
            return new BranchesResult(
                [.. list.Local.Select(branch => new LocalBranchResult(
                    branch.Name, branch.IsCurrent, branch.Upstream, branch.Ahead, branch.Behind, branch.UpstreamGone, branch.LastCommit))],
                [.. list.Remote.Select(branch => branch.Name)]);
        });

    [AgentCommand("stack list", "The stacks, with their branches bottom first")]
    [McpServerTool(Name = "list_stacks", ReadOnly = true, Idempotent = true)]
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

    /// <summary>A diff as an agent reads it: unified, with the hunk headers.</summary>
    internal static string FormatDiff(FileDiff diff)
    {
        if (diff.IsBinary)
        {
            return $"{diff.Path}: binary file, no text diff.";
        }

        if (diff.IsEmpty)
        {
            return $"{diff.Path}: no changes.";
        }

        var text = new StringBuilder();
        text.Append("--- ").AppendLine(diff.Path).Append("+++ ").AppendLine(diff.Path);
        foreach (var hunk in diff.Hunks)
        {
            text.AppendLine(hunk.Header);
            foreach (var line in hunk.Lines)
            {
                text.Append(line.Kind switch { DiffLineKind.Added => '+', DiffLineKind.Removed => '-', _ => ' ' }).AppendLine(line.Text);
                if (line.NoNewlineAtEnd)
                {
                    text.AppendLine("\\ No newline at end of file");
                }
            }
        }

        return text.ToString();
    }

    private async Task<string> ResolveCommitAsync(string root, string revision, CancellationToken cancellationToken) =>
        await history.ResolveCommitAsync(root, revision, cancellationToken)
        ?? throw new AgentToolException($"There's no commit, branch or tag \"{revision}\" here.");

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

/// <param name="MergeBase">The commit where the two split.</param>
public sealed record ComparisonResult(string MergeBase, IReadOnlyList<CommitResult> Commits, IReadOnlyList<FileResult> Files, string? Diff);

public sealed record CommitResult(string Sha, IReadOnlyList<string> Parents, string Author, DateTimeOffset Date, string Subject, IReadOnlyList<string> Refs)
{
    public static CommitResult From(CommitSummary commit) =>
        new(commit.Sha, commit.Parents, commit.Author, commit.AuthoredAt, commit.Subject, [.. commit.Refs.Select(label => label.Name)]);
}

public sealed record CommitDetailsResult(
    string Sha,
    IReadOnlyList<string> Parents,
    string Author,
    string AuthorEmail,
    DateTimeOffset Date,
    string Message,
    IReadOnlyList<FileResult> Files,
    string? Diff);

public sealed record LocalBranchResult(string Name, bool IsCurrent, string? Upstream, int Ahead, int Behind, bool UpstreamGone, string LastCommit);

public sealed record BranchesResult(IReadOnlyList<LocalBranchResult> Local, IReadOnlyList<string> Remote);

public sealed record StackBranchResult(string Name, string Parent, int CommitCount, bool NeedsRestack);

public sealed record StackResult(string Trunk, bool NeedsRestack, IReadOnlyList<StackBranchResult> Branches);
