using MyGit.Core.Git;

namespace MyGit.App.Services;

/// <summary>
/// Turns git's error output into a message for the bottom bar: the line that says what went wrong first (git often ends
/// with a warning or a hint instead, e.g. "You are in 'detached HEAD' state"), then the rest of git's message, without
/// the hints, for the bar's tooltip.
/// </summary>
public static class GitErrorText
{
    /// <summary>Added when a file seems to be held open by another program.</summary>
    public const string LockedFileHint = "A program (Unity, an IDE) may be holding one of the files: close it and try again.";

    public static string Describe(GitCommandException exception, string? lockedFileHint = LockedFileHint) =>
        Describe(exception.Result.StandardError, exception.Message, lockedFileHint);

    public static string Describe(string standardError, string fallback, string? lockedFileHint = LockedFileHint)
    {
        var lines = standardError.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        if (lines.Count == 0)
        {
            return fallback;
        }

        var meaningful = lines.Where(line => !line.StartsWith("hint:", StringComparison.OrdinalIgnoreCase)).ToList();
        if (meaningful.Count == 0)
        {
            meaningful = lines;
        }

        var main = meaningful.FirstOrDefault(line => line.StartsWith("error:", StringComparison.OrdinalIgnoreCase) ||
                                                     line.StartsWith("fatal:", StringComparison.OrdinalIgnoreCase))
                   ?? meaningful[^1];
        var summary = Sentence(main);
        if (lockedFileHint is not null && LooksLikeALockedFile(standardError))
        {
            summary = $"{summary} {lockedFileHint}";
        }

        var rest = meaningful.Where(line => !ReferenceEquals(line, main)).ToList();
        return rest.Count == 0 ? summary : $"{summary}\n{string.Join('\n', rest)}";
    }

    /// <summary>What git says when another program has a file open (Windows refuses to replace or delete it).</summary>
    public static bool LooksLikeALockedFile(string standardError) =>
        standardError.Contains("unable to unlink", StringComparison.OrdinalIgnoreCase) ||
        standardError.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
        standardError.Contains("Invalid argument", StringComparison.OrdinalIgnoreCase) ||
        standardError.Contains("resource busy", StringComparison.OrdinalIgnoreCase) ||
        standardError.Contains("unable to create file", StringComparison.OrdinalIgnoreCase) ||
        standardError.Contains("Deletion of directory", StringComparison.OrdinalIgnoreCase);

    // "error: could not apply 1a2b3c..." → "Could not apply 1a2b3c..."
    private static string Sentence(string line)
    {
        foreach (var prefix in new[] { "error:", "fatal:", "warning:" })
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                line = line[prefix.Length..].Trim();
                break;
            }
        }

        return line.Length == 0 ? line : char.ToUpperInvariant(line[0]) + line[1..];
    }
}
