using System.Globalization;
using System.Text.RegularExpressions;
using MyGit.Core.Git;

namespace MyGit.Core.Branches;

/// <summary>
/// Lists, switches, renames, deletes and fast-forwards branches.
/// </summary>
public sealed partial class BranchService
{
    private readonly IGitRunner _git;

    public BranchService(IGitRunner git)
    {
        _git = git;
    }

    /// <summary>
    /// Local branches (current first, then by name) and remote branches nobody tracks here yet.
    /// Ahead/behind counts come from the last fetch.
    /// </summary>
    public async Task<BranchList> ListAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var local = await _git.RunCheckedAsync(
            repositoryPath,
            [
                "for-each-ref",
                "--format=%(refname:lstrip=2)%00%(upstream:short)%00%(upstream:track,nobracket)%00%(HEAD)%00%(contents:subject)%00%(authorname)%00%(committerdate:relative)",
                "refs/heads",
            ],
            cancellationToken: cancellationToken);

        var branches = new List<LocalBranch>();
        foreach (var line in local.OutputLines)
        {
            var fields = line.Split('\0');
            // My Git's own branch while an interactive rebase runs aside: not the user's.
            if (fields.Length < 7 || fields[0].StartsWith("mygit-side/", StringComparison.Ordinal))
            {
                continue;
            }

            var upstream = fields[1].Length == 0 ? null : fields[1];
            var (ahead, behind, gone) = ParseTrack(fields[2]);
            branches.Add(new LocalBranch(fields[0], upstream, ahead, behind, fields[3] == "*", gone)
            {
                LastCommit = fields[4],
                LastAuthor = fields[5],
                LastCommitWhen = fields[6],
            });
        }

        var tracked = branches.Where(b => b.Upstream is not null).Select(b => b.Upstream!).ToHashSet(StringComparer.Ordinal);
        var localNames = branches.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);

        // "lstrip=2" ("origin/feature/x") and not ":short": short names are checked against every other ref for
        // ambiguity, which takes seconds with thousands of GitHub branches (2.3 s against 0.1 s for 9,398 of them).
        // The author and date of each tip (to find yours) add about 0.15 s for 9,479 branches.
        var remote = await _git.RunCheckedAsync(
            repositoryPath,
            ["for-each-ref", "--format=%(refname:lstrip=2)%00%(authoremail)%00%(committerdate:unix)%00%(committerdate:relative)", "refs/remotes"],
            cancellationToken: cancellationToken);

        var remotes = new List<RemoteBranch>();
        foreach (var line in remote.OutputLines)
        {
            var fields = line.Split('\0');
            var name = fields[0];
            var slash = name.IndexOf('/', StringComparison.Ordinal);

            // Skip "origin/HEAD" (a pointer, not a branch), and branches already tracked or checked out here.
            if (slash < 0 || name.EndsWith("/HEAD", StringComparison.Ordinal) || tracked.Contains(name))
            {
                continue;
            }

            var localName = name[(slash + 1)..];
            if (!localNames.Contains(localName))
            {
                remotes.Add(new RemoteBranch(name, name[..slash], localName)
                {
                    AuthorEmail = fields.Length > 1 ? fields[1].Trim('<', '>', ' ').ToLowerInvariant() : string.Empty,
                    CommittedAt = fields.Length > 2 && long.TryParse(fields[2], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null,
                    LastCommitWhen = fields.Length > 3 ? fields[3] : string.Empty,
                });
            }
        }

        var email = await _git.RunAsync(repositoryPath, ["config", "user.email"], cancellationToken: cancellationToken);
        var sorted = remotes.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new BranchList(
            branches.OrderByDescending(b => b.IsCurrent).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            sorted)
        {
            Yours = FindYours(sorted, email.Succeeded ? email.StandardOutput.Trim() : null),
        };
    }

    /// <summary>
    /// The branches whose last commit has <paramref name="email"/> (any case), newest first. The same branch on two
    /// remotes counts once (origin's). No email set: none.
    /// </summary>
    public static IReadOnlyList<RemoteBranch> FindYours(IEnumerable<RemoteBranch> remote, string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return [];
        }

        var mine = email.Trim().ToLowerInvariant();
        return remote
            .Where(branch => branch.AuthorEmail == mine)
            .OrderByDescending(branch => branch.Remote == "origin")
            .DistinctBy(branch => branch.LocalName, StringComparer.Ordinal)
            .OrderByDescending(branch => branch.CommittedAt ?? DateTimeOffset.MinValue)
            .ThenBy(branch => branch.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Switches to a local branch. If uncommitted changes would be overwritten, nothing happens and
    /// <see cref="SwitchOutcome.NeedsStash"/> is returned; call again with <paramref name="stash"/>
    /// to stash them, switch, and bring them back.
    /// </summary>
    public Task<SwitchOutcome> SwitchAsync(string repositoryPath, string branch, bool stash = false, CancellationToken cancellationToken = default) =>
        RunSwitchAsync(repositoryPath, ["switch", branch], branch, stash, cancellationToken);

    /// <summary>Checks out a remote branch as a new local branch that tracks it (e.g. origin/fix-login → fix-login).</summary>
    public Task<SwitchOutcome> CheckoutRemoteAsync(string repositoryPath, RemoteBranch branch, bool stash = false, CancellationToken cancellationToken = default) =>
        RunSwitchAsync(repositoryPath, ["switch", "--create", branch.LocalName, "--track", branch.Name], branch.LocalName, stash, cancellationToken);

    /// <summary>Renames a local branch. Its link to GitHub (if any) stays pointed at the old remote branch.</summary>
    public async Task RenameAsync(string repositoryPath, string oldName, string newName, CancellationToken cancellationToken = default)
    {
        await _git.RunCheckedAsync(repositoryPath, ["branch", "--move", oldName, newName], cancellationToken: cancellationToken);

        // A branch stacked on the renamed one keeps pointing at it (git moves the renamed branch's own settings).
        var children = await _git.RunAsync(repositoryPath, ["config", "--local", "--get-regexp", @"^branch\..*\.mygit-parent$"], cancellationToken: cancellationToken);
        foreach (var line in children.Succeeded ? children.OutputLines : [])
        {
            var space = line.IndexOf(' ');
            if (space > 0 && line[(space + 1)..].Trim() == oldName)
            {
                await _git.RunCheckedAsync(repositoryPath, ["config", line[..space], newName], cancellationToken: cancellationToken);
            }
        }
    }

    /// <summary>
    /// Deletes a local branch (never the one you're on). Without <paramref name="force"/>, refuses
    /// when the branch has commits that aren't merged anywhere.
    /// </summary>
    public async Task<DeleteOutcome> DeleteAsync(string repositoryPath, string branch, bool force = false, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["branch", force ? "-D" : "-d", branch], cancellationToken: cancellationToken);

        if (result.Succeeded)
        {
            return DeleteOutcome.Done;
        }

        if (result.StandardError.Contains("not fully merged", StringComparison.OrdinalIgnoreCase))
        {
            return DeleteOutcome.NotMerged;
        }

        throw new GitCommandException(["branch", "-d", branch], result);
    }

    /// <summary>
    /// True when every commit on <paramref name="branch"/> is in <paramref name="commit"/> (e.g. the branch as its
    /// pull request was merged on GitHub): deleting the branch loses nothing. False when the commit isn't here.
    /// </summary>
    public async Task<bool> IsContainedInAsync(string repositoryPath, string branch, string commit, CancellationToken cancellationToken = default) =>
        (await _git.RunAsync(repositoryPath, ["merge-base", "--is-ancestor", $"refs/heads/{branch}", commit], cancellationToken: cancellationToken)).Succeeded;

    /// <summary>Deletes the GitHub branch a local branch tracks (e.g. "origin/fix-login"). Already gone there: nothing to do.</summary>
    public async Task DeleteOnRemoteAsync(string repositoryPath, string upstream, CancellationToken cancellationToken = default)
    {
        var slash = upstream.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            return;
        }

        string[] arguments = ["push", "--quiet", upstream[..slash], "--delete", upstream[(slash + 1)..]];
        var result = await _git.RunAsync(repositoryPath, arguments, cancellationToken: cancellationToken);
        if (!result.Succeeded && !result.StandardError.Contains("remote ref does not exist", StringComparison.OrdinalIgnoreCase))
        {
            throw new GitCommandException(arguments, result);
        }
    }

    /// <summary>Stacked branches and the branch each sits on (My Git's stacks, from local git config).</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetStackParentsAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = await _git.RunAsync(repositoryPath, ["config", "--local", "--get-regexp", @"^branch\..*\.mygit-parent$"], cancellationToken: cancellationToken);
        foreach (var line in result.Succeeded ? result.OutputLines : [])
        {
            // "branch.feature/x.mygit-parent main"
            var space = line.IndexOf(' ');
            if (space > 0 && line.StartsWith("branch.", StringComparison.Ordinal) && line[..space].EndsWith(".mygit-parent", StringComparison.Ordinal))
            {
                parents[line["branch.".Length..(space - ".mygit-parent".Length)]] = line[(space + 1)..].Trim();
            }
        }

        return parents;
    }

    /// <summary>
    /// Brings a branch you're not on up to date with its GitHub copy, without switching to it.
    /// Only moves forward: if the branch has its own commits, nothing changes.
    /// </summary>
    /// <summary>Where a local branch points, or null when there's no such branch.</summary>
    public async Task<string?> GetTipAsync(string repositoryPath, string branch, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"], cancellationToken: cancellationToken);
        return result.Succeeded ? result.StandardOutput.Trim() : null;
    }

    /// <summary>How many commits <paramref name="to"/> has that <paramref name="from"/> doesn't.</summary>
    public async Task<int> CountCommitsAsync(string repositoryPath, string from, string to, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["rev-list", "--count", $"{from}..{to}"], cancellationToken: cancellationToken);
        return result.Succeeded && int.TryParse(result.StandardOutput.Trim(), out var count) ? count : 0;
    }

    public async Task<FastForwardOutcome> FastForwardAsync(string repositoryPath, LocalBranch branch, CancellationToken cancellationToken = default)
    {
        if (branch.IsCurrent || branch.Upstream is null)
        {
            throw new InvalidOperationException("Only a branch you're not on, that tracks a remote branch, can be fast-forwarded like this.");
        }

        var target = await _git.RunCheckedAsync(
            repositoryPath,
            ["for-each-ref", "--format=%(upstream:remotename)%00%(upstream:remoteref)", $"refs/heads/{branch.Name}"],
            cancellationToken: cancellationToken);
        var fields = target.StandardOutput.Trim().Split('\0');

        // "git fetch origin main:main" updates refs/heads/main only if that's a fast-forward.
        var result = await _git.RunAsync(
            repositoryPath,
            ["fetch", fields[0], $"{fields[1]}:refs/heads/{branch.Name}"],
            cancellationToken: cancellationToken);

        if (result.Succeeded)
        {
            return FastForwardOutcome.Done;
        }

        if (result.StandardError.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase) ||
            result.StandardError.Contains("[rejected]", StringComparison.Ordinal))
        {
            return FastForwardOutcome.Diverged;
        }

        throw new GitCommandException(["fetch", fields[0], $"{fields[1]}:refs/heads/{branch.Name}"], result);
    }

    /// <summary>Parses %(upstream:track,nobracket): "ahead 1, behind 4", "behind 2", "gone", or "".</summary>
    public static (int Ahead, int Behind, bool Gone) ParseTrack(string track)
    {
        if (track.Trim() == "gone")
        {
            return (0, 0, true);
        }

        var ahead = TrackAhead().Match(track);
        var behind = TrackBehind().Match(track);

        return (
            ahead.Success ? int.Parse(ahead.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            behind.Success ? int.Parse(behind.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
            false);
    }

    private async Task<SwitchOutcome> RunSwitchAsync(string repositoryPath, IReadOnlyList<string> switchArguments, string branch, bool stash, CancellationToken cancellationToken)
    {
        var stashed = false;

        if (stash)
        {
            var push = await _git.RunCheckedAsync(
                repositoryPath,
                ["stash", "push", "--include-untracked", "--message", $"My Git: switching to {branch}"],
                cancellationToken: cancellationToken);
            stashed = !push.StandardOutput.Contains("No local changes", StringComparison.OrdinalIgnoreCase);
        }

        var result = await _git.RunAsync(repositoryPath, switchArguments, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            if (stashed)
            {
                // The switch failed for another reason: put the changes back where they were.
                await _git.RunAsync(repositoryPath, ["stash", "pop"], cancellationToken: cancellationToken);
            }

            if (result.StandardError.Contains("would be overwritten", StringComparison.OrdinalIgnoreCase))
            {
                return SwitchOutcome.NeedsStash;
            }

            throw new GitCommandException(switchArguments, result);
        }

        if (stashed)
        {
            var pop = await _git.RunAsync(repositoryPath, ["stash", "pop"], cancellationToken: cancellationToken);
            if (!pop.Succeeded)
            {
                // The changes clash with this branch. git leaves them half-applied with conflicts;
                // undo that so the branch is clean. Nothing is lost: a failed pop keeps the stash, and
                // everything uncommitted went into it before the switch.
                await _git.RunAsync(repositoryPath, ["reset", "--hard", "--quiet"], cancellationToken: cancellationToken);
                await _git.RunAsync(repositoryPath, ["clean", "-fd", "--quiet"], cancellationToken: cancellationToken);
                return SwitchOutcome.StashConflict;
            }
        }

        return SwitchOutcome.Done;
    }

    [GeneratedRegex(@"ahead (\d+)")]
    private static partial Regex TrackAhead();

    [GeneratedRegex(@"behind (\d+)")]
    private static partial Regex TrackBehind();
}
