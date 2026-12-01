using MyGit.Core.Git;

namespace MyGit.Core.PullRequests;

/// <summary>A branch a pull request could go into, with why it's suggested and how many commits the PR would have.</summary>
/// <param name="Reason">e.g. "you branched from it", "stack parent", "default branch".</param>
/// <param name="Commits">Commits on the PR's branch that this base doesn't have (null when it couldn't be counted).</param>
public sealed record BaseSuggestion(string Branch, string Reason, int? Commits);

/// <summary>
/// Works out which branch a new pull request should go into: the branch you started from, not just the repository's
/// default (going into the wrong one lists thousands of commits that aren't yours).
/// </summary>
public sealed class BaseBranchFinder
{
    // Local branches compared for "closest", newest first: enough to find the one you started from, fast in big repositories.
    private const int ClosestCandidates = 20;

    private readonly IGitRunner _git;

    public BaseBranchFinder(IGitRunner git)
    {
        _git = git;
    }

    /// <summary>
    /// Suggestions, best first: the stack parent, the branch <paramref name="head"/> was created from (git notes that
    /// in the branch's reflog), the closest branch (fewest commits on top of it), then the default branch.
    /// Only branches that exist on GitHub (<paramref name="onGitHub"/>) are suggested.
    /// </summary>
    public async Task<IReadOnlyList<BaseSuggestion>> SuggestAsync(
        string repositoryPath,
        string head,
        string defaultBranch,
        IReadOnlySet<string> onGitHub,
        CancellationToken cancellationToken = default)
    {
        var found = new List<(string Branch, string Reason)>();
        void Add(string? branch, string reason)
        {
            if (branch is not null && branch != head && onGitHub.Contains(branch) && found.All(item => item.Branch != branch))
            {
                found.Add((branch, reason));
            }
        }

        var parent = await _git.RunAsync(repositoryPath, ["config", "--local", "--get", $"branch.{head}.mygit-parent"], cancellationToken: cancellationToken);
        Add(parent.Succeeded ? parent.StandardOutput.Trim() : null, "stack parent");
        Add(await CreatedFromAsync(repositoryPath, head, cancellationToken), "you branched from it");

        var counts = new Dictionary<string, int?>();
        if (found.Count == 0)
        {
            var closest = await ClosestAsync(repositoryPath, head, defaultBranch, onGitHub, counts, cancellationToken);
            Add(closest, "closest branch");
        }

        Add(defaultBranch, "default branch");

        var suggestions = new List<BaseSuggestion>();
        foreach (var (branch, reason) in found)
        {
            var commits = counts.TryGetValue(branch, out var known) ? known : await CountAsync(repositoryPath, branch, cancellationToken);
            suggestions.Add(new BaseSuggestion(branch, reason, commits));
        }

        return suggestions;
    }

    /// <summary>
    /// Every branch GitHub has, as of the last fetch (origin/…), plus the default branch. Read from git, so it's instant
    /// even with thousands of branches (asking GitHub's API would take a page per 100).
    /// </summary>
    public async Task<IReadOnlyList<string>> ListOnGitHubAsync(string repositoryPath, string defaultBranch, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(repositoryPath, ["for-each-ref", "--format=%(refname:lstrip=3)", "refs/remotes/origin"], cancellationToken: cancellationToken);
        return result.OutputLines
            .Where(branch => branch.Length > 0 && branch != "HEAD")
            .Append(defaultBranch)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>How many commits HEAD has that <paramref name="branch"/> (preferably GitHub's copy, origin/…) doesn't.</summary>
    public async Task<int?> CountAsync(string repositoryPath, string branch, CancellationToken cancellationToken = default)
    {
        var reference = await RefForAsync(repositoryPath, branch, cancellationToken);
        if (reference is null)
        {
            return null;
        }

        var result = await _git.RunAsync(repositoryPath, ["rev-list", "--count", $"{reference}..HEAD"], cancellationToken: cancellationToken);
        return result.Succeeded && int.TryParse(result.StandardOutput.Trim(), out var count) ? count : null;
    }

    /// <summary>Reads "branch: Created from origin/develop" from the branch's reflog (its oldest entry).</summary>
    private async Task<string?> CreatedFromAsync(string repositoryPath, string head, CancellationToken cancellationToken)
    {
        var reflog = await _git.RunAsync(repositoryPath, ["reflog", "show", "--format=%gs", $"refs/heads/{head}", "--"], cancellationToken: cancellationToken);
        if (!reflog.Succeeded || reflog.OutputLines.LastOrDefault() is not { } oldest)
        {
            return null;
        }

        const string prefix = "branch: Created from ";
        if (!oldest.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var from = oldest[prefix.Length..].Trim();
        foreach (var strip in new[] { "refs/remotes/origin/", "refs/heads/", "origin/" })
        {
            if (from.StartsWith(strip, StringComparison.Ordinal))
            {
                return from[strip.Length..];
            }
        }

        return from == "HEAD" ? null : from;
    }

    // The branch with the fewest commits under HEAD: among your recent local branches (that GitHub has) and the default.
    private async Task<string?> ClosestAsync(
        string repositoryPath,
        string head,
        string defaultBranch,
        IReadOnlySet<string> onGitHub,
        Dictionary<string, int?> counts,
        CancellationToken cancellationToken)
    {
        var local = await _git.RunAsync(
            repositoryPath,
            ["for-each-ref", "--sort=-committerdate", $"--count={ClosestCandidates * 3}", "--format=%(refname:lstrip=2)", "refs/heads"],
            cancellationToken: cancellationToken);
        var candidates = local.OutputLines
            .Where(branch => branch != head && onGitHub.Contains(branch))
            .Take(ClosestCandidates)
            .Append(defaultBranch)
            .Distinct()
            .ToList();

        var measured = await Task.WhenAll(candidates.Select(async branch => (Branch: branch, Commits: await CountAsync(repositoryPath, branch, cancellationToken))));
        foreach (var (branch, commits) in measured)
        {
            counts[branch] = commits;
        }

        // On a tie the default branch wins: it's the usual place a PR goes.
        return measured
            .Where(item => item.Commits is not null)
            .OrderBy(item => item.Commits)
            .ThenBy(item => item.Branch == defaultBranch ? 0 : 1)
            .Select(item => item.Branch)
            .FirstOrDefault();
    }

    private async Task<string?> RefForAsync(string repositoryPath, string branch, CancellationToken cancellationToken)
    {
        foreach (var reference in new[] { $"refs/remotes/origin/{branch}", $"refs/heads/{branch}" })
        {
            var exists = await _git.RunAsync(repositoryPath, ["rev-parse", "--verify", "--quiet", reference], cancellationToken: cancellationToken);
            if (exists.Succeeded)
            {
                return reference;
            }
        }

        return null;
    }
}
