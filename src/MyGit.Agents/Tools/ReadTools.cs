using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using MyGit.Core.Branches;
using MyGit.Core.Changes;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;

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
    StackService stacks)
{
    private const int MaxLogCount = 200;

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

    [McpServerTool(Name = "get_status", ReadOnly = true, Idempotent = true)]
    [Description("The working tree: the branch, and the files that are staged and unstaged (a file can be in both when only part of it is staged).")]
    public Task<StatusResult> GetStatus(
        [Description("A name from list_repositories.")] string repository,
        CancellationToken cancellationToken) =>
        Git(async () =>
        {
            var path = Resolve(repository);
            var status = await changes.GetStatusAsync(path, cancellationToken);
            var branch = await repositoryService.GetCurrentBranchAsync(path, cancellationToken);
            return new StatusResult(branch, [.. status.Staged.Select(FileResult.From)], [.. status.Unstaged.Select(FileResult.From)]);
        });

    [McpServerTool(Name = "get_diff", ReadOnly = true, Idempotent = true)]
    [Description("The diff of one changed file in the working tree, as a unified diff.")]
    public Task<string> GetDiff(
        [Description("A name from list_repositories.")] string repository,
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
    [Description("Recent commits on the current branch (and its upstream), newest first, with the branches and tags on each.")]
    public Task<IReadOnlyList<CommitResult>> GetLog(
        [Description("A name from list_repositories.")] string repository,
        [Description("How many commits (default 30, at most 200).")] int count = 30,
        [Description("Commits to skip first, to page back.")] int skip = 0,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var path = Resolve(repository);
            var commits = await history.GetCommitsAsync(path, Math.Max(0, skip), Math.Clamp(count, 1, MaxLogCount), cancellationToken: cancellationToken);
            commits = await history.ClassifyRefsAsync(path, commits, cancellationToken);
            return (IReadOnlyList<CommitResult>)[.. commits.Select(CommitResult.From)];
        });

    [McpServerTool(Name = "get_commit", ReadOnly = true, Idempotent = true)]
    [Description("One commit: its full message, author, parents and the files it changed. Pass path for that file's diff in the commit too.")]
    public Task<CommitDetailsResult> GetCommit(
        [Description("A name from list_repositories.")] string repository,
        [Description("A commit id (full or short), branch or tag.")] string commit,
        [Description("Optional: a file the commit changed, to include its diff.")] string? path = null,
        CancellationToken cancellationToken = default) =>
        Git(async () =>
        {
            var root = Resolve(repository);
            var sha = await history.ResolveCommitAsync(root, commit, cancellationToken)
                ?? throw new AgentToolException($"There's no commit, branch or tag \"{commit}\" here.");
            var details = await history.GetDetailsAsync(root, sha, cancellationToken);
            string? diff = null;
            if (path is not null)
            {
                var file = details.Files.FirstOrDefault(change => change.Path == path)
                    ?? throw new AgentToolException($"Commit {details.Sha[..7]} didn't change \"{path}\".");
                diff = FormatDiff(await history.GetFileDiffAsync(root, details, file, cancellationToken));
            }

            return new CommitDetailsResult(
                details.Sha, details.Parents, details.Author, details.AuthorEmail, details.AuthoredAt, details.Message,
                [.. details.Files.Select(FileResult.From)], diff);
        });

    [McpServerTool(Name = "list_branches", ReadOnly = true, Idempotent = true)]
    [Description("Local branches (with upstream, ahead/behind since the last fetch, and whether the upstream was deleted, e.g. after a merged PR) and remote branches not checked out yet.")]
    public Task<BranchesResult> ListBranches(
        [Description("A name from list_repositories.")] string repository,
        CancellationToken cancellationToken) =>
        Git(async () =>
        {
            var list = await branches.ListAsync(Resolve(repository), cancellationToken);
            return new BranchesResult(
                [.. list.Local.Select(branch => new LocalBranchResult(
                    branch.Name, branch.IsCurrent, branch.Upstream, branch.Ahead, branch.Behind, branch.UpstreamGone, branch.LastCommit))],
                [.. list.Remote.Select(branch => branch.Name)]);
        });

    [McpServerTool(Name = "list_stacks", ReadOnly = true, Idempotent = true)]
    [Description("The stacks of branches in My Git: each one's trunk and its branches bottom first, each with its parent, commit count and whether it needs a restack.")]
    public Task<IReadOnlyList<StackResult>> ListStacks(
        [Description("A name from list_repositories.")] string repository,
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

    private string Resolve(string repository) => repositories.Resolve(repository);

    // Every tool checks the level first, and git's own error goes back to the agent as the tool's error.
    private async Task<T> Git<T>(Func<Task<T>> run)
    {
        caller.Require(AgentLevel.Read);
        try
        {
            return await run();
        }
        catch (GitCommandException exception)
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

public sealed record StatusResult(string? Branch, IReadOnlyList<FileResult> Staged, IReadOnlyList<FileResult> Unstaged);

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
