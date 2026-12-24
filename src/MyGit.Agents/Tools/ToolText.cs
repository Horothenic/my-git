namespace MyGit.Agents.Tools;

/// <summary>Wording the commands share, so every one says the same thing the same way.</summary>
internal static class ToolText
{
    public const string RepositoryArgument = "A name from mygit repos (or its path, when two have the same name).";
    public const string NeedsLocal = " Needs \"Read and local changes\" access.";
    public const string NeedsEverything = " Needs \"Everything\" access.";
    public const string Asks = " The user is asked in My Git first: nothing happens until they answer (they have 10 minutes) or if they deny it.";

    /// <summary>What to do about conflicts, after "… stopped on conflicts. ".</summary>
    public const string HowToResolve = "mygit status shows the conflicted files. Resolve and stage them, then mygit continue; or the user can do it in My Git";

    /// <summary>"1 branch", "2 branches", "3 files".</summary>
    public static string Plural(int count, string word) =>
        count == 1 ? $"1 {word}" : $"{count} {(word.EndsWith("ch", StringComparison.Ordinal) ? word + "es" : word + "s")}";

    /// <summary>The file's path, or "3 files".</summary>
    public static string Files(IReadOnlyCollection<string> paths) =>
        paths.Count == 1 ? paths.First() : Plural(paths.Count, "file");

    public static bool IsOpen(AgentPullRequest pullRequest) => pullRequest.State is "open" or "draft";
}
