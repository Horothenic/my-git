using MyGit.GitHub.PullRequests;

namespace MyGit.Core.Tests.GitHub;

public sealed class PullRequestLinksTests
{
    private static readonly GitHubRepositoryId Repository = new("Horothenic", "my-git");

    [Fact]
    public void FinishOnGitHub_FillsInBaseHeadTitleAndBody()
    {
        var link = PullRequestLinks.FinishOnGitHub(Repository, "release/1.2", "feature/signup date", "Add signup date", "## Summary\n- one & two");

        Assert.False(link.BodyLeftOut);
        Assert.Equal(
            "https://github.com/Horothenic/my-git/compare/release/1.2...feature/signup%20date?expand=1" +
            "&title=Add%20signup%20date&body=%23%23%20Summary%0A-%20one%20%26%20two",
            link.Url);
    }

    [Fact]
    public void FinishOnGitHub_LeavesOutADescriptionTooLongForALink()
    {
        var link = PullRequestLinks.FinishOnGitHub(Repository, "main", "feature", "Title", new string('x', PullRequestLinks.MaxUrlLength));

        Assert.True(link.BodyLeftOut);
        Assert.DoesNotContain("&body=", link.Url);
        Assert.Contains("&title=Title", link.Url);
    }
}
