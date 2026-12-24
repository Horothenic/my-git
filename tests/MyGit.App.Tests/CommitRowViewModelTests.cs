using MyGit.App.ViewModels.History;
using MyGit.Core.History;

namespace MyGit.App.Tests;

public sealed class CommitRowViewModelTests
{
    [Fact]
    public void Your_branch_is_one_label_with_its_remote_copy_joined_on()
    {
        var label = Assert.Single(Row(
            new RefLabel(RefKind.Head, "HEAD"),
            new RefLabel(RefKind.LocalBranch, "main"),
            new RefLabel(RefKind.RemoteBranch, "origin/main")).Refs);

        Assert.True(label.IsCurrent);
        Assert.Equal("main", label.Name);
        Assert.Equal("origin", label.JoinedRemote);
    }

    [Fact]
    public void A_remote_branch_with_another_name_keeps_its_own_label()
    {
        var row = Row(
            new RefLabel(RefKind.LocalBranch, "feat/one"),
            new RefLabel(RefKind.RemoteBranch, "origin/feat/two"),
            new RefLabel(RefKind.Tag, "v1.0.0"));

        Assert.Equal(["feat/one", "origin/feat/two", "v1.0.0"], row.Refs.Select(label => label.Name));
        Assert.DoesNotContain(row.Refs, label => label.HasJoinedRemote);
        Assert.Equal("v1.0.0", row.FirstTag);
    }

    [Fact]
    public void A_detached_head_stays_a_label_of_its_own()
    {
        var row = Row(new RefLabel(RefKind.Head, "HEAD"), new RefLabel(RefKind.Tag, "v1.0.0"));

        Assert.True(row.Refs[0].IsHead);
        Assert.False(row.IsCurrentTip);
    }

    // The graph and its colors aren't looked at here (brushes need a running app).
    private static CommitRowViewModel Row(params RefLabel[] refs) =>
        new(new CommitSummary(new string('a', 40), [], "Test User", DateTimeOffset.Now, "A commit", refs), null!, null!);
}
