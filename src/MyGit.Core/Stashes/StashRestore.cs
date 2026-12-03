using MyGit.Core.Git;

namespace MyGit.Core.Stashes;

public enum StashRestoreOutcome
{
    /// <summary>Everything is back as it was, staged files staged and the rest not.</summary>
    Restored,

    /// <summary>
    /// Some changes clash with the new commits: those files are in conflict, the rest is back (unstaged as before),
    /// and the stash is kept as a copy.
    /// </summary>
    Conflict,
}

/// <summary>
/// Brings back changes My Git stashed before an operation (a rebase). Plain "git stash pop" loses which files were
/// staged, and when it conflicts it leaves every cleanly restored file staged; this puts the staging back the way it
/// was in both cases.
/// </summary>
public sealed class StashRestore
{
    private const int PathsPerCommand = 100;

    private readonly IGitRunner _git;

    public StashRestore(IGitRunner git)
    {
        _git = git;
    }

    /// <summary>The files staged right now (to restore their staging after a stash).</summary>
    public async Task<IReadOnlyList<string>> StagedPathsAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["diff", "--cached", "--name-only", "-z"], cancellationToken: cancellationToken);
        return result.Succeeded ? result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>
    /// Pops <paramref name="entry"/> (null: the newest stash) with its staging. <paramref name="stagedBefore"/> are the
    /// files that were staged when it was made (null when unknown: then nothing is left staged except conflicts).
    /// </summary>
    public async Task<StashRestoreOutcome> PopAsync(string repositoryPath, string? entry, IReadOnlyCollection<string>? stagedBefore, CancellationToken cancellationToken = default)
    {
        string[] target = entry is null ? [] : [entry];

        // --index puts staged files back staged. It refuses (changing nothing) when the staging itself can't go back.
        var withIndex = await _git.RunAsync(repositoryPath, ["stash", "pop", "--index", .. target], cancellationToken: cancellationToken);
        if (withIndex.Succeeded)
        {
            return StashRestoreOutcome.Restored;
        }

        if ((await UnmergedAsync(repositoryPath, cancellationToken)).Count == 0)
        {
            var plain = await _git.RunAsync(repositoryPath, ["stash", "pop", .. target], cancellationToken: cancellationToken);
            if (plain.Succeeded)
            {
                await StageAsync(repositoryPath, stagedBefore ?? [], cancellationToken);
                return StashRestoreOutcome.Restored;
            }

            if ((await UnmergedAsync(repositoryPath, cancellationToken)).Count == 0)
            {
                throw new GitCommandException(["stash", "pop", .. target], plain);
            }
        }

        // A clash: git staged everything it could put back. Unstage what wasn't staged before; the clashing files
        // stay as conflicts (and the stash stays, as a copy).
        var unmerged = await UnmergedAsync(repositoryPath, cancellationToken);
        var keep = new HashSet<string>(stagedBefore ?? [], StringComparer.Ordinal);
        var unstage = (await StagedPathsAsync(repositoryPath, cancellationToken)).Where(path => !unmerged.Contains(path) && !keep.Contains(path)).ToList();
        foreach (var batch in unstage.Chunk(PathsPerCommand))
        {
            await _git.RunAsync(repositoryPath, ["restore", "--staged", "--", .. batch], cancellationToken: cancellationToken);
        }

        return StashRestoreOutcome.Conflict;
    }

    private async Task<HashSet<string>> UnmergedAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var result = await _git.RunAsync(repositoryPath, ["diff", "--name-only", "--diff-filter=U", "-z"], cancellationToken: cancellationToken);
        return result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    private async Task StageAsync(string repositoryPath, IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
    {
        foreach (var batch in paths.Chunk(PathsPerCommand))
        {
            await _git.RunAsync(repositoryPath, ["add", "--all", "--", .. batch], cancellationToken: cancellationToken);
        }
    }
}
