namespace MyGit.Agents.Tools;

/// <summary>Wording the tools share, so every one says the same thing the same way.</summary>
internal static class ToolText
{
    public const string RepositoryArgument = "A name from list_repositories (or its path, when two have the same name).";
    public const string NeedsLocal = " Needs \"Read and local changes\" access.";
    public const string NeedsEverything = " Needs \"Everything\" access.";
    public const string Asks = " The user is asked in My Git first: the call waits for their answer (up to 10 minutes) and fails if they deny it.";

    /// <summary>What to do about conflicts, after "… stopped on conflicts. ".</summary>
    public const string HowToResolve = "get_status shows the conflicted files. Resolve and stage them, then call continue_operation; or the user can do it in My Git";

    /// <summary>"1 branch", "2 branches", "3 files".</summary>
    public static string Plural(int count, string word) =>
        count == 1 ? $"1 {word}" : $"{count} {(word.EndsWith("ch", StringComparison.Ordinal) ? word + "es" : word + "s")}";

    /// <summary>The file's path, or "3 files".</summary>
    public static string Files(IReadOnlyCollection<string> paths) =>
        paths.Count == 1 ? paths.First() : Plural(paths.Count, "file");

    /// <summary>The longest diff a tool returns: more than this costs an agent more than it tells.</summary>
    public const int MaxDiff = 60_000;

    /// <summary>A diff cut at the last whole line that fits, saying so and how to see the rest.</summary>
    public static string CutDiff(string diff, int max = MaxDiff)
    {
        if (diff.Length <= max)
        {
            return diff;
        }

        var end = diff.LastIndexOf('\n', max - 1);
        return $"{diff[..(end < 0 ? max : end + 1)]}[Cut here: the whole diff has {diff.Length:N0} characters. Pass path to see one file's.]";
    }

    public static bool IsOpen(AgentPullRequest pullRequest) => pullRequest.State is "open" or "draft";
}
