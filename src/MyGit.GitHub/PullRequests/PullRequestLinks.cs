namespace MyGit.GitHub.PullRequests;

/// <summary>A link to GitHub's "Open a pull request" page, filled in; <see cref="BodyLeftOut"/> when the description didn't fit.</summary>
public sealed record FinishOnGitHubLink(string Url, bool BodyLeftOut);

/// <summary>Links to GitHub's own pages for pull requests.</summary>
public static class PullRequestLinks
{
    /// <summary>
    /// Past this length GitHub (and some browsers) refuse the link, so a longer description is left out and pasted by hand.
    /// </summary>
    public const int MaxUrlLength = 8000;

    /// <summary>
    /// GitHub's "Open a pull request" page from <paramref name="head"/> into <paramref name="base"/>, with the title and
    /// description filled in. Adding images and creating the PR then happen there (GitHub has no API to upload images).
    /// </summary>
    public static FinishOnGitHubLink FinishOnGitHub(GitHubRepositoryId repository, string @base, string head, string title, string body)
    {
        var page = $"https://github.com/{repository.Owner}/{repository.Name}/compare/{Branch(@base)}...{Branch(head)}?expand=1&title={Uri.EscapeDataString(title)}";
        var withBody = $"{page}&body={Uri.EscapeDataString(body)}";
        return body.Length > 0 && withBody.Length > MaxUrlLength ? new FinishOnGitHubLink(page, BodyLeftOut: true) : new FinishOnGitHubLink(body.Length > 0 ? withBody : page, false);
    }

    // Each part escaped, the slashes of "feature/inventory" kept (GitHub reads them as part of the name).
    private static string Branch(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
}
