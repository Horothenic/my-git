using System.Text.Json;
using MyGit.Core.Git;

namespace MyGit.Core.Operations;

/// <summary>A rebase running in the side folder: which branch, where it started, and where the side folder is.</summary>
/// <param name="Branch">The branch being rebased, e.g. "feature/inventory".</param>
/// <param name="OriginalTip">Where the branch was when the rebase started (it's only moved if it's still there).</param>
/// <param name="SidePath">The side folder (a sparse git worktree inside .git).</param>
/// <param name="Kind">"rebase" (an interactive rebase of the current branch) or "cherry-pick" (a commit onto another branch).</param>
public sealed record SideRebase(string Branch, string OriginalTip, string SidePath, string Kind = SideRebase.RebaseKind)
{
    public const string RebaseKind = "rebase";
    public const string CherryPickKind = "cherry-pick";

    public bool IsCherryPick => Kind == CherryPickKind;
}

public enum SideCherryPickOutcome
{
    /// <summary>The commit is on the branch now.</summary>
    Done,

    /// <summary>Stopped on a conflict in the side folder: resolve there, then continue.</summary>
    Conflict,

    /// <summary>The branch already has those changes (picked before): nothing was added.</summary>
    AlreadyThere,
}

public enum SideRebaseOutcome
{
    /// <summary>Rebased, the branch moved, and the project folder updated (only the files whose commits changed).</summary>
    Done,

    /// <summary>Stopped on a conflict in the side folder: resolve there, then continue.</summary>
    Conflict,

    /// <summary>
    /// Rebased, but an uncommitted change in the project folder clashes with the new commits, so the branch didn't move.
    /// Commit, stash or discard that change, then finish.
    /// </summary>
    LocalChangesClash,

    /// <summary>The branch moved in the meantime (another tool committed to it): nothing was changed.</summary>
    BranchMoved,
}

/// <summary>
/// Interactive rebase without touching the project folder: it runs in a "side folder", a sparse worktree with no files
/// written (only the ones that conflict), so editors like Unity that lock and re-import files don't get in the way, and
/// uncommitted changes never need stashing. When it's done the branch moves to the new commits and only the files whose
/// committed content changed are updated in the project folder (git reset --keep), keeping uncommitted changes.
/// </summary>
public sealed class SideRebaseService
{
    private const string SideBranch = "mygit-side/rebase";
    private const string StateFile = "MYGIT_SIDE_REBASE";

    // LFS files aren't needed to replay commits; don't download or write them in the side folder.
    private static readonly IReadOnlyDictionary<string, string> NoLfs = new Dictionary<string, string> { ["GIT_LFS_SKIP_SMUDGE"] = "1" };

    private readonly IGitRunner _git;
    private readonly RebaseService _rebase;

    public SideRebaseService(IGitRunner git, RebaseService rebase)
    {
        _git = git;
        _rebase = rebase;
    }

    /// <summary>The side rebase that's waiting (stopped on a conflict, or blocked by a clash), or null.</summary>
    public async Task<SideRebase?> GetPendingAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var file = await StatePathAsync(repositoryPath, cancellationToken);
        if (!File.Exists(file))
        {
            return null;
        }

        var state = JsonSerializer.Deserialize<SideRebase>(await File.ReadAllTextAsync(file, cancellationToken));
        return state is not null && Directory.Exists(state.SidePath) ? state : null;
    }

    /// <summary>The checked-out branch (what a side rebase moves), or null with a detached HEAD.</summary>
    public async Task<string?> GetCurrentBranchAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["branch", "--show-current"], cancellationToken: cancellationToken);
        var branch = result.StandardOutput.Trim();
        return result.Succeeded && branch.Length > 0 ? branch : null;
    }

    /// <summary>
    /// Rebases <paramref name="branch"/> with <paramref name="plan"/> onto <paramref name="upstream"/> (null: from the
    /// first commit) in the side folder. On success the branch moves and the project folder is updated.
    /// </summary>
    public async Task<SideRebaseOutcome> RebaseAsync(
        string repositoryPath,
        string branch,
        string? upstream,
        IReadOnlyList<RebaseStep> plan,
        CancellationToken cancellationToken = default)
    {
        await CleanUpAsync(repositoryPath, cancellationToken);

        var tip = (await _git.RunCheckedAsync(repositoryPath, ["rev-parse", $"refs/heads/{branch}"], cancellationToken: cancellationToken)).StandardOutput.Trim();
        var side = Path.Combine(await GitDirAsync(repositoryPath, cancellationToken), "mygit-side");

        RebaseOutcome outcome;
        try
        {
            // A worktree with every file skipped: instant to make, even for huge repositories.
            await _git.RunCheckedAsync(repositoryPath, ["worktree", "add", "--quiet", "--no-checkout", "--detach", side, tip], cancellationToken: cancellationToken);
            await _git.RunCheckedAsync(side, ["sparse-checkout", "set", "--no-cone", "/.mygit-side-nothing"], NoLfs, cancellationToken);
            await _git.RunCheckedAsync(side, ["read-tree", "-m", "-u", "HEAD"], NoLfs, cancellationToken);
            await _git.RunCheckedAsync(side, ["switch", "--quiet", "--create", SideBranch], NoLfs, cancellationToken);

            var state = new SideRebase(branch, tip, side);
            await File.WriteAllTextAsync(await StatePathAsync(repositoryPath, cancellationToken), JsonSerializer.Serialize(state), cancellationToken);

            outcome = await _rebase.RebaseInteractiveAsync(side, upstream, plan, autoStash: false, NoLfs, cancellationToken);
        }
        catch
        {
            // Failed for another reason than a conflict: nothing changed in the project; don't leave the side folder behind.
            await CleanUpAsync(repositoryPath, CancellationToken.None);
            throw;
        }

        return outcome is RebaseOutcome.Conflict or RebaseOutcome.Stopped
            ? SideRebaseOutcome.Conflict
            : await FinishAsync(repositoryPath, cancellationToken);
    }

    /// <summary>
    /// Copies <paramref name="commit"/> onto <paramref name="branch"/> (a local branch that isn't checked out) without
    /// touching the project folder: the branch is checked out in a side folder with no files written (only conflicting
    /// ones), and the new commit moves it. Throws when the branch is open in another folder (a worktree).
    /// </summary>
    public async Task<SideCherryPickOutcome> CherryPickAsync(string repositoryPath, string commit, string branch, CancellationToken cancellationToken = default)
    {
        await CleanUpAsync(repositoryPath, cancellationToken);

        var tip = (await _git.RunCheckedAsync(repositoryPath, ["rev-parse", $"refs/heads/{branch}"], cancellationToken: cancellationToken)).StandardOutput.Trim();
        var side = Path.Combine(await GitDirAsync(repositoryPath, cancellationToken), "mygit-side");

        GitResult result;
        try
        {
            // The branch itself is checked out there, so the cherry-pick's commit moves it; nothing to apply afterwards.
            await _git.RunCheckedAsync(repositoryPath, ["worktree", "add", "--quiet", "--no-checkout", side, branch], cancellationToken: cancellationToken);
            await _git.RunCheckedAsync(side, ["sparse-checkout", "set", "--no-cone", "/.mygit-side-nothing"], NoLfs, cancellationToken);
            await _git.RunCheckedAsync(side, ["read-tree", "-m", "-u", "HEAD"], NoLfs, cancellationToken);

            var state = new SideRebase(branch, tip, side, SideRebase.CherryPickKind);
            await File.WriteAllTextAsync(await StatePathAsync(repositoryPath, cancellationToken), JsonSerializer.Serialize(state), cancellationToken);

            var environment = new Dictionary<string, string>(NoLfs) { ["GIT_EDITOR"] = "true" };
            result = await _git.RunAsync(side, ["cherry-pick", commit], environment, cancellationToken);
        }
        catch
        {
            await CleanUpAsync(repositoryPath, CancellationToken.None);
            throw;
        }

        if (result.Succeeded)
        {
            await CleanUpAsync(repositoryPath, cancellationToken);
            return SideCherryPickOutcome.Done;
        }

        var output = result.StandardOutput + result.StandardError;
        if (output.Contains("now empty", StringComparison.OrdinalIgnoreCase) || output.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
        {
            await CleanUpAsync(repositoryPath, cancellationToken);
            return SideCherryPickOutcome.AlreadyThere;
        }

        if (IsInProgress(side))
        {
            return SideCherryPickOutcome.Conflict;
        }

        await CleanUpAsync(repositoryPath, cancellationToken);
        throw new GitCommandException(["cherry-pick", commit], result);
    }

    /// <summary>Your local branches that already contain <paramref name="commit"/> (it can't be picked onto them).</summary>
    public async Task<IReadOnlySet<string>> GetBranchesContainingAsync(string repositoryPath, string commit, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["branch", "--format=%(refname:lstrip=2)", "--contains", commit], cancellationToken: cancellationToken);
        return result.OutputLines.Where(line => line.Length > 0).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Branches checked out in another folder (worktrees): they can't be opened in the side folder.</summary>
    public async Task<IReadOnlySet<string>> GetBranchesInOtherFoldersAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["worktree", "list", "--porcelain"], cancellationToken: cancellationToken);
        return result.OutputLines
            .Where(line => line.StartsWith("branch refs/heads/", StringComparison.Ordinal))
            .Select(line => line["branch refs/heads/".Length..])
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// After the side rebase is complete: moves the branch to the new commits (if it's still where it was) and updates
    /// only the files that changed in the project folder, keeping uncommitted changes. Cleans up the side folder.
    /// </summary>
    public async Task<SideRebaseOutcome> FinishAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        if (await GetPendingAsync(repositoryPath, cancellationToken) is not { } state)
        {
            return SideRebaseOutcome.Done;
        }

        if (IsInProgress(state.SidePath))
        {
            return SideRebaseOutcome.Conflict;
        }

        // A cherry-pick moved the branch itself (it was checked out in the side folder): only clean up.
        if (state.IsCherryPick)
        {
            await CleanUpAsync(repositoryPath, cancellationToken);
            return SideRebaseOutcome.Done;
        }

        var newTip = (await _git.RunCheckedAsync(state.SidePath, ["rev-parse", "HEAD"], cancellationToken: cancellationToken)).StandardOutput.Trim();
        var now = await _git.RunAsync(repositoryPath, ["rev-parse", $"refs/heads/{state.Branch}"], cancellationToken: cancellationToken);
        if (!now.Succeeded || now.StandardOutput.Trim() != state.OriginalTip)
        {
            await CleanUpAsync(repositoryPath, cancellationToken);
            return SideRebaseOutcome.BranchMoved;
        }

        var current = (await _git.RunCheckedAsync(repositoryPath, ["branch", "--show-current"], cancellationToken: cancellationToken)).StandardOutput.Trim();
        if (current == state.Branch)
        {
            // Moves the branch and updates only the files that differ between the old and new commits.
            // Refuses (changing nothing) when one of them has an uncommitted change.
            var keep = await _git.RunAsync(repositoryPath, ["reset", "--quiet", "--keep", newTip], NoLfs, cancellationToken);
            if (!keep.Succeeded && !await ApplyAroundLocalChangesAsync(repositoryPath, newTip, cancellationToken))
            {
                return SideRebaseOutcome.LocalChangesClash;
            }
        }
        else
        {
            await _git.RunCheckedAsync(repositoryPath, ["update-ref", $"refs/heads/{state.Branch}", newTip, state.OriginalTip], cancellationToken: cancellationToken);
        }

        await CleanUpAsync(repositoryPath, cancellationToken);
        return SideRebaseOutcome.Done;
    }

    // Uncommitted changes touch files the new commits change (Unity re-saving an asset): stash them, move the branch,
    // and bring them back with their staging. A clash leaves only those files as conflicts (the stash stays as a copy).
    private async Task<bool> ApplyAroundLocalChangesAsync(string repositoryPath, string newTip, CancellationToken cancellationToken)
    {
        var restore = new MyGit.Core.Stashes.StashRestore(_git);
        var staged = await restore.StagedPathsAsync(repositoryPath, cancellationToken);
        var push = await _git.RunAsync(repositoryPath, ["stash", "push", "--include-untracked", "--message", "My Git: around a rebase"], cancellationToken: cancellationToken);
        if (!push.Succeeded || push.StandardOutput.Contains("No local changes", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var keep = await _git.RunAsync(repositoryPath, ["reset", "--quiet", "--keep", newTip], NoLfs, cancellationToken);
        await restore.PopAsync(repositoryPath, null, staged, cancellationToken);
        return keep.Succeeded;
    }

    /// <summary>Stops the side rebase and removes the side folder. The project folder and the branch were never changed.</summary>
    public Task AbortAsync(string repositoryPath, CancellationToken cancellationToken = default) => CleanUpAsync(repositoryPath, cancellationToken);

    // Removes the side folder, its branch and the note (from a finished, aborted or interrupted side rebase).
    private async Task CleanUpAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var gitDir = await GitDirAsync(repositoryPath, cancellationToken);
        var side = Path.Combine(gitDir, "mygit-side");
        if (Directory.Exists(side))
        {
            await _git.RunAsync(repositoryPath, ["worktree", "remove", "--force", side], cancellationToken: cancellationToken);
        }

        await _git.RunAsync(repositoryPath, ["worktree", "prune"], cancellationToken: cancellationToken);
        await _git.RunAsync(repositoryPath, ["branch", "--quiet", "--delete", "--force", SideBranch], cancellationToken: cancellationToken);

        var note = Path.Combine(gitDir, StateFile);
        if (File.Exists(note))
        {
            File.Delete(note);
        }
    }

    private static bool IsInProgress(string sidePath)
    {
        // A worktree's own git dir: <side>/.git is a file pointing at .git/worktrees/<name>.
        var pointer = Path.Combine(sidePath, ".git");
        var gitDir = File.Exists(pointer) && File.ReadAllText(pointer).Trim() is var text && text.StartsWith("gitdir:", StringComparison.Ordinal)
            ? text["gitdir:".Length..].Trim()
            : pointer;
        return Directory.Exists(Path.Combine(gitDir, "rebase-merge")) || Directory.Exists(Path.Combine(gitDir, "rebase-apply")) ||
               File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD"));
    }

    private async Task<string> StatePathAsync(string repositoryPath, CancellationToken cancellationToken) =>
        Path.Combine(await GitDirAsync(repositoryPath, cancellationToken), StateFile);

    // The repository's own .git folder (also from inside a worktree).
    /// <summary>Where a rebase or cherry-pick runs aside (it exists only while one does).</summary>
    public async Task<string> GetSideFolderAsync(string repositoryPath, CancellationToken cancellationToken = default) =>
        Path.Combine(await GitDirAsync(repositoryPath, cancellationToken), "mygit-side");

    private async Task<string> GitDirAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var result = await _git.RunCheckedAsync(repositoryPath, ["rev-parse", "--path-format=absolute", "--git-common-dir"], cancellationToken: cancellationToken);
        return result.StandardOutput.Trim();
    }
}
