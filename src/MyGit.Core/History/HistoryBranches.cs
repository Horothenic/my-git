using System.Text.Json;
using MyGit.Core.Git;

namespace MyGit.Core.History;

/// <summary>A local branch for History's branch column.</summary>
/// <param name="When">When its last commit was made, e.g. "2 days ago".</param>
public sealed record HistoryBranch(string Name, bool IsCurrent, string When);

/// <summary>
/// Which branches History draws, besides the current one, and what's "yours": the branch column lists the local
/// branches; pinned ones get their own line in the graph. Commits on your branch (and its upstream) that none of the
/// other shown branches have are yours: drawn in blue, the rest dimmed.
/// </summary>
public sealed class HistoryBranchService
{
    // Enough for any real branch; past this, older commits just aren't counted as yours.
    private const int MaxOwnCommits = 20000;

    private readonly IGitRunner _git;

    public HistoryBranchService(IGitRunner git)
    {
        _git = git;
    }

    /// <summary>The local branches, most recently committed first (the current one marked).</summary>
    public async Task<IReadOnlyList<HistoryBranch>> GetLocalBranchesAsync(string repositoryPath, CancellationToken cancellationToken = default)
    {
        var result = await _git.RunAsync(
            repositoryPath,
            ["--no-optional-locks", "for-each-ref", "--sort=-committerdate", "--format=%(HEAD)%00%(refname:short)%00%(committerdate:relative)", "refs/heads"],
            cancellationToken: cancellationToken);
        return result.OutputLines
            .Select(line => line.Split('\0'))
            .Where(fields => fields.Length == 3)
            .Select(fields => new HistoryBranch(fields[1], fields[0] == "*", fields[2]))
            .ToList();
    }

    /// <summary>
    /// The repository's main branch, for what History pins at first: GitHub's default (origin/HEAD) if you have it
    /// locally, else main, master or develop. Null when there's none of those.
    /// </summary>
    public async Task<string?> GetDefaultBranchAsync(string repositoryPath, IReadOnlyCollection<string> localBranches, CancellationToken cancellationToken = default)
    {
        var originHead = await _git.RunAsync(repositoryPath, ["symbolic-ref", "--short", "-q", "refs/remotes/origin/HEAD"], cancellationToken: cancellationToken);
        var fromGitHub = originHead.StandardOutput.Trim() is { Length: > 0 } name && name.StartsWith("origin/", StringComparison.Ordinal) ? name["origin/".Length..] : null;

        return new[] { fromGitHub, "main", "master", "develop" }.FirstOrDefault(branch => branch is not null && localBranches.Contains(branch));
    }

    /// <summary>
    /// The commits that are yours: on HEAD (and its upstream) but on none of <paramref name="others"/>. Null when
    /// there's nothing to compare with (no other branch shown): then everything shown is yours.
    /// </summary>
    public async Task<IReadOnlySet<string>?> GetOwnCommitsAsync(
        string repositoryPath, IReadOnlyList<string> others, bool? hasUpstream = null, CancellationToken cancellationToken = default)
    {
        if (others.Count == 0)
        {
            return null;
        }

        var heads = new List<string> { "HEAD" };
        hasUpstream ??= (await _git.RunAsync(repositoryPath, ["rev-parse", "--verify", "-q", "@{u}"], cancellationToken: cancellationToken)).Succeeded;
        if (hasUpstream.Value)
        {
            heads.Add("@{u}");
        }

        var result = await _git.RunAsync(
            repositoryPath,
            ["--no-optional-locks", "rev-list", $"--max-count={MaxOwnCommits}", .. heads, "--not", .. others.Select(branch => $"refs/heads/{branch}"), "--"],
            cancellationToken: cancellationToken);
        return result.Succeeded ? result.OutputLines.ToHashSet(StringComparer.Ordinal) : null;
    }
}

/// <summary>
/// The branches pinned in History, per repository (same keys as the hidden files). A repository not in the file yet
/// gets its main branch pinned. Saved in %APPDATA%\MyGit\history-pins.json.
/// </summary>
public sealed class HistoryPinsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly Dictionary<string, List<string>> _pins = new(StringComparer.OrdinalIgnoreCase);

    public HistoryPinsStore(string filePath)
    {
        _filePath = filePath;
        try
        {
            if (File.Exists(filePath) && JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(filePath)) is { } saved)
            {
                foreach (var (key, branches) in saved)
                {
                    _pins[key] = branches;
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file: start over (pins are only a view setting).
        }
    }

    public static string DefaultFilePath => Platform.AppPaths.DataFile("history-pins.json");

    /// <summary>The pinned branches in pin order, or null when this repository hasn't been set up yet.</summary>
    public IReadOnlyList<string>? Get(string repositoryKey) => _pins.TryGetValue(repositoryKey, out var branches) ? branches : null;

    public void Set(string repositoryKey, IReadOnlyList<string> branches)
    {
        _pins[repositoryKey] = branches.Distinct(StringComparer.Ordinal).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_pins, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Not saved this time; it still applies until My Git closes.
        }
    }
}
