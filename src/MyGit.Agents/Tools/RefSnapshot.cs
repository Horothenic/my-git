using MyGit.Core.Git;

namespace MyGit.Agents.Tools;

/// <summary>
/// Where the branches on an approval card were when it was shown. The user can take minutes to answer, and what they
/// allow is what the card says: when something moved in between, the change is refused instead of doing something else.
/// </summary>
internal sealed class RefSnapshot
{
    private readonly IGitRunner _git;
    private readonly string _path;
    private readonly IReadOnlyList<string> _refs;
    private readonly IReadOnlyList<string> _tips;

    private RefSnapshot(IGitRunner git, string path, IReadOnlyList<string> refs, IReadOnlyList<string> tips)
    {
        _git = git;
        _path = path;
        _refs = refs;
        _tips = tips;
    }

    /// <param name="refs">Full names, e.g. "refs/heads/fix-login". One that doesn't exist is remembered as missing.</param>
    public static async Task<RefSnapshot> TakeAsync(IGitRunner git, string path, IReadOnlyList<string> refs, CancellationToken cancellationToken) =>
        new(git, path, refs, await ReadAsync(git, path, refs, cancellationToken));

    /// <summary>Throws when a branch moved, or another one was checked out, since the card was shown.</summary>
    public async Task RequireUnchangedAsync(CancellationToken cancellationToken)
    {
        if (!_tips.SequenceEqual(await ReadAsync(_git, _path, _refs, cancellationToken)))
        {
            throw new AgentToolException("The branches changed while the user was being asked, so what they allowed isn't what would happen now. Nothing was done; check them and ask again.");
        }
    }

    // The checked-out branch first, then each ref's commit (empty when it doesn't exist).
    private static async Task<IReadOnlyList<string>> ReadAsync(IGitRunner git, string path, IReadOnlyList<string> refs, CancellationToken cancellationToken)
    {
        var tips = new List<string>
        {
            (await git.RunAsync(path, ["rev-parse", "--symbolic-full-name", "HEAD"], cancellationToken: cancellationToken)).StandardOutput.Trim(),
        };
        foreach (var name in refs)
        {
            var tip = await git.RunAsync(path, ["rev-parse", "--verify", "--quiet", name], cancellationToken: cancellationToken);
            tips.Add(tip.Succeeded ? tip.StandardOutput.Trim() : string.Empty);
        }

        return tips;
    }
}
