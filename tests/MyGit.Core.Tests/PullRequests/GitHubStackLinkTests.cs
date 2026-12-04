using MyGit.GitHub.PullRequests;

namespace MyGit.Core.Tests.PullRequests;

public sealed class GitHubStackLinkTests
{
    [Fact]
    public void NoStackOnGitHub_CreatesOne_WithEveryPullRequest()
    {
        var link = Assert.IsType<StackLink.Create>(StackLink.Plan([39, 40, 41], existing: null));
        Assert.Equal([39, 40, 41], link.PullRequests);
    }

    [Fact]
    public void OnePullRequest_IsNoStackYet()
    {
        Assert.IsType<StackLink.Nothing>(StackLink.Plan([39], existing: null));
    }

    [Fact]
    public void ANewBranchOnTop_IsAddedToTheStackGitHubHas()
    {
        var link = Assert.IsType<StackLink.Add>(StackLink.Plan([39, 40, 41, 43], new GitHubStack(42, [39, 40, 41])));
        Assert.Equal(42, link.Stack);
        Assert.Equal([43], link.PullRequests);
    }

    [Fact]
    public void AlreadyLinked_DoesNothing()
    {
        Assert.IsType<StackLink.Nothing>(StackLink.Plan([39, 40, 41], new GitHubStack(42, [39, 40, 41])));
    }

    [Fact]
    public void AfterTheBottomWasMerged_TheRestStillContinuesGitHubsStack()
    {
        // Sync stack removed #39's branch; GitHub's stack still lists it (merged) first.
        var link = Assert.IsType<StackLink.Add>(StackLink.Plan([40, 41, 43], new GitHubStack(42, [39, 40, 41])));
        Assert.Equal([43], link.PullRequests);
    }

    [Fact]
    public void AStackWithOtherPullRequests_IsLeftAlone()
    {
        Assert.IsType<StackLink.Mismatch>(StackLink.Plan([40, 41], new GitHubStack(7, [40, 55])));
    }
}
