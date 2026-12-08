using MyGit.Core.Branches;
using MyGit.Core.Git;

namespace MyGit.Core.Tests.Branches;

/// <summary>A bare repository playing GitHub, "me" (the app's side) and "teammate".</summary>
public sealed class BranchServiceTests : IAsyncLifetime
{
    private readonly GitRunner _git = new();
    private readonly BranchService _branches;
    private string _root = string.Empty;

    public BranchServiceTests()
    {
        _branches = new BranchService(_git);
    }

    private string Remote => Path.Combine(_root, "remote.git");

    private string Me => Path.Combine(_root, "me");

    private string Teammate => Path.Combine(_root, "teammate");

    public async Task InitializeAsync()
    {
        _root = TempRepository.CreateEmptyFolder();
        await Git(_root, "init", "--bare", "-b", "main", Remote);

        foreach (var clone in new[] { Me, Teammate })
        {
            await Git(_root, "clone", "-q", Remote, clone);
            await Git(clone, "config", "user.name", "Test");
            await Git(clone, "config", "user.email", "test@example.com");
            await Git(clone, "config", "commit.gpgsign", "false");
        }

        await CommitAsync(Me, "readme.md", "hello", "first");
        await Git(Me, "push", "-q", "-u", "origin", "main");
        await Git(Teammate, "pull", "-q", "origin", "main");
        await Git(Teammate, "branch", "--set-upstream-to=origin/main", "main");
    }

    public Task DisposeAsync()
    {
        TempRepository.DeleteFolder(_root);
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("ahead 1, behind 4", 1, 4, false)]
    [InlineData("behind 2", 0, 2, false)]
    [InlineData("gone", 0, 0, true)]
    [InlineData("", 0, 0, false)]
    public void ParseTrack_ReadsGitsTrackingText(string text, int ahead, int behind, bool gone)
    {
        Assert.Equal((ahead, behind, gone), BranchService.ParseTrack(text));
    }

    [Fact]
    public async Task List_ShowsLocalWithCounts_AndUntrackedRemoteBranches()
    {
        await Git(Teammate, "checkout", "-q", "-b", "fix-login");
        await CommitAsync(Teammate, "login.txt", "x", "fix login");
        await Git(Teammate, "push", "-q", "-u", "origin", "fix-login");
        await Git(Teammate, "checkout", "-q", "main");
        await CommitAsync(Teammate, "a.txt", "a", "teammate on main");
        await Git(Teammate, "push", "-q");
        await Git(Me, "checkout", "-q", "-b", "experiment");
        await Git(Me, "fetch", "-q");

        var list = await _branches.ListAsync(Me);

        var current = list.Local[0];
        Assert.Equal(("experiment", true, (string?)null), (current.Name, current.IsCurrent, current.Upstream));
        Assert.Equal("Test", current.LastAuthor);
        Assert.False(string.IsNullOrEmpty(current.LastCommit));
        Assert.Contains("ago", current.LastCommitWhen);

        var main = list.Local.Single(b => b.Name == "main");
        Assert.Equal(("origin/main", 0, 1), (main.Upstream, main.Ahead, main.Behind));
        Assert.True(main.CanFastForward);

        var remote = Assert.Single(list.Remote);
        Assert.Equal(("origin/fix-login", "fix-login"), (remote.Name, remote.LocalName));
    }

    [Fact]
    public async Task List_FindsYourBranchesOnGitHubThatArentHere_NewestFirst()
    {
        // "Teammate" plays my other computer for the branches with my email, and a teammate for the one without.
        await Git(Me, "config", "user.email", "me@example.com");
        await Git(Teammate, "config", "user.email", "Me@Example.com");
        foreach (var branch in new[] { "mine-old", "mine-new", "mine-checked-out" })
        {
            await Git(Teammate, "checkout", "-q", "-b", branch, "main");
            await CommitAsync(Teammate, $"{branch}.txt", "x", branch);
            await Git(Teammate, "push", "-q", "-u", "origin", branch);
            await Task.Delay(1100); // committer dates are in seconds
        }

        await Git(Teammate, "config", "user.email", "someone@example.com");
        await Git(Teammate, "checkout", "-q", "-b", "theirs", "main");
        await CommitAsync(Teammate, "theirs.txt", "x", "theirs");
        await Git(Teammate, "push", "-q", "-u", "origin", "theirs");
        await Git(Me, "fetch", "-q");
        await Git(Me, "branch", "-q", "--track", "mine-checked-out", "origin/mine-checked-out");

        var list = await _branches.ListAsync(Me);

        Assert.Equal(["origin/mine-new", "origin/mine-old"], list.Yours.Select(branch => branch.Name));
        Assert.Contains(list.Remote, branch => branch.Name == "origin/theirs");
        var newest = list.Yours[0];
        Assert.Equal("me@example.com", newest.AuthorEmail);
        Assert.Contains("ago", newest.LastCommitWhen);
        Assert.NotNull(newest.CommittedAt);
    }

    [Fact]
    public void FindYours_MatchesTheEmailInAnyCase_OnceEach_AndNoneWithoutAnEmail()
    {
        var now = DateTimeOffset.Now;
        RemoteBranch Branch(string name, string email, int daysAgo)
        {
            var slash = name.IndexOf('/');
            return new RemoteBranch(name, name[..slash], name[(slash + 1)..]) { AuthorEmail = email, CommittedAt = now.AddDays(-daysAgo) };
        }

        var remote = new[]
        {
            Branch("origin/old", "me@example.com", 9),
            Branch("upstream/shared", "me@example.com", 1),
            Branch("origin/shared", "me@example.com", 1),
            Branch("origin/recent", "me@example.com", 0),
            Branch("origin/other", "you@example.com", 0),
        };

        var yours = BranchService.FindYours(remote, " ME@example.com ");

        Assert.Equal(["origin/recent", "origin/shared", "origin/old"], yours.Select(branch => branch.Name));
        Assert.Empty(BranchService.FindYours(remote, null));
        Assert.Empty(BranchService.FindYours(remote, "  "));
    }

    [Fact]
    public async Task FastForward_UpdatesABranchYouAreNotOn()
    {
        await CommitAsync(Teammate, "a.txt", "a", "teammate on main");
        await Git(Teammate, "push", "-q");
        await Git(Me, "checkout", "-q", "-b", "feature");
        await Git(Me, "fetch", "-q");
        var main = (await _branches.ListAsync(Me)).Local.Single(b => b.Name == "main");

        Assert.Equal(FastForwardOutcome.Done, await _branches.FastForwardAsync(Me, main));

        var updated = (await _branches.ListAsync(Me)).Local.Single(b => b.Name == "main");
        Assert.Equal(0, updated.Behind);
        Assert.Equal("feature", (await Git(Me, "branch", "--show-current")).StandardOutput.Trim()); // still on feature
    }

    [Fact]
    public async Task FastForward_RefusesWhenTheBranchHasItsOwnCommits()
    {
        await CommitAsync(Teammate, "a.txt", "a", "teammate on main");
        await Git(Teammate, "push", "-q");
        await CommitAsync(Me, "mine.txt", "m", "mine on main");
        await Git(Me, "checkout", "-q", "-b", "feature");
        await Git(Me, "fetch", "-q");
        var main = (await _branches.ListAsync(Me)).Local.Single(b => b.Name == "main");

        Assert.False(main.CanFastForward);
        Assert.Equal(FastForwardOutcome.Diverged, await _branches.FastForwardAsync(Me, main));
    }

    [Fact]
    public async Task Switch_AsksToStash_ThenCarriesTheChangesOver()
    {
        await Git(Me, "checkout", "-q", "-b", "other");
        await CommitAsync(Me, "readme.md", "other version", "other edit");
        await Git(Me, "checkout", "-q", "main");
        await File.WriteAllTextAsync(Path.Combine(Me, "notes.txt"), "untracked notes");
        await File.WriteAllTextAsync(Path.Combine(Me, "readme.md"), "my uncommitted edit");

        Assert.Equal(SwitchOutcome.NeedsStash, await _branches.SwitchAsync(Me, "other"));
        Assert.Equal("main", (await Git(Me, "branch", "--show-current")).StandardOutput.Trim());

        var outcome = await _branches.SwitchAsync(Me, "other", stash: true);

        // Same file changed on both sides: the branch switch works, the stash can't go back cleanly.
        Assert.Equal(SwitchOutcome.StashConflict, outcome);
        Assert.Equal("other", (await Git(Me, "branch", "--show-current")).StandardOutput.Trim());
        Assert.NotEmpty((await Git(Me, "stash", "list")).OutputLines); // nothing lost
        Assert.Empty((await Git(Me, "status", "--porcelain")).OutputLines); // and no half-applied conflict left behind

        await Git(Me, "checkout", "-q", "main");
        await Git(Me, "stash", "pop");
        Assert.Equal("my uncommitted edit", await File.ReadAllTextAsync(Path.Combine(Me, "readme.md")));
        Assert.Equal("untracked notes", await File.ReadAllTextAsync(Path.Combine(Me, "notes.txt")));
    }

    [Fact]
    public async Task Switch_WithStash_BringsChangesBack_WhenTheyDontClash()
    {
        await Git(Me, "branch", "other");
        await File.WriteAllTextAsync(Path.Combine(Me, "notes.txt"), "untracked notes");

        Assert.Equal(SwitchOutcome.Done, await _branches.SwitchAsync(Me, "other", stash: true));
        Assert.Equal("untracked notes", await File.ReadAllTextAsync(Path.Combine(Me, "notes.txt")));
        Assert.Empty((await Git(Me, "stash", "list")).OutputLines);
    }

    [Fact]
    public async Task CheckoutRemote_CreatesATrackingBranch()
    {
        await Git(Teammate, "checkout", "-q", "-b", "fix-login");
        await CommitAsync(Teammate, "login.txt", "x", "fix login");
        await Git(Teammate, "push", "-q", "-u", "origin", "fix-login");
        await Git(Me, "fetch", "-q");
        var remote = Assert.Single((await _branches.ListAsync(Me)).Remote);

        Assert.Equal(SwitchOutcome.Done, await _branches.CheckoutRemoteAsync(Me, remote));

        var list = await _branches.ListAsync(Me);
        Assert.Equal(("fix-login", "origin/fix-login"), (list.Local[0].Name, list.Local[0].Upstream));
        Assert.Empty(list.Remote);
    }

    [Fact]
    public async Task RenameAndDelete()
    {
        await Git(Me, "branch", "old-name");
        await _branches.RenameAsync(Me, "old-name", "new-name");
        Assert.Contains((await _branches.ListAsync(Me)).Local, b => b.Name == "new-name");

        Assert.Equal(DeleteOutcome.Done, await _branches.DeleteAsync(Me, "new-name"));

        await Git(Me, "checkout", "-q", "-b", "unmerged");
        await CommitAsync(Me, "x.txt", "x", "only here");
        await Git(Me, "checkout", "-q", "main");

        Assert.Equal(DeleteOutcome.NotMerged, await _branches.DeleteAsync(Me, "unmerged"));
        Assert.Equal(DeleteOutcome.Done, await _branches.DeleteAsync(Me, "unmerged", force: true));
        Assert.DoesNotContain((await _branches.ListAsync(Me)).Local, b => b.Name == "unmerged");
    }

    [Fact]
    public async Task IsContainedIn_TrueForWhatWasMerged_FalseOnceTheBranchHasMore()
    {
        await Git(Me, "switch", "-q", "-c", "feature");
        await CommitAsync(Me, "a.txt", "a", "feature work");
        var merged = (await Git(Me, "rev-parse", "HEAD")).StandardOutput.Trim();
        await Git(Me, "switch", "-q", "main");

        Assert.True(await _branches.IsContainedInAsync(Me, "feature", merged));

        await Git(Me, "switch", "-q", "feature");
        await CommitAsync(Me, "b.txt", "b", "after the merge");
        await Git(Me, "switch", "-q", "main");

        Assert.False(await _branches.IsContainedInAsync(Me, "feature", merged));
        Assert.False(await _branches.IsContainedInAsync(Me, "feature", "0000000000000000000000000000000000000000"));
    }

    [Fact]
    public async Task DeleteOnRemote_DeletesTheGitHubBranch_AndIsFineWhenItsAlreadyGone()
    {
        await Git(Me, "switch", "-q", "-c", "feature");
        await CommitAsync(Me, "a.txt", "a", "feature work");
        await Git(Me, "push", "-q", "-u", "origin", "feature");
        await Git(Me, "switch", "-q", "main");

        await _branches.DeleteOnRemoteAsync(Me, "origin/feature");
        var left = await _git.RunAsync(Remote, ["rev-parse", "--verify", "--quiet", "refs/heads/feature"]);
        Assert.False(left.Succeeded);

        await _branches.DeleteOnRemoteAsync(Me, "origin/feature"); // already gone: no error
    }

    [Fact]
    public async Task StackParents_ReadsMyGitsConfig()
    {
        await Git(Me, "config", "branch.feature/x.mygit-parent", "main");
        await Git(Me, "config", "branch.ui.mygit-parent", "feature/x");

        var parents = await _branches.GetStackParentsAsync(Me);

        Assert.Equal("main", parents["feature/x"]);
        Assert.Equal("feature/x", parents["ui"]);
    }

    private async Task CommitAsync(string repository, string file, string content, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(repository, file), content);
        await Git(repository, "add", file);
        await Git(repository, "commit", "-q", "-m", message);
    }

    private Task<GitResult> Git(string directory, params string[] arguments) => _git.RunCheckedAsync(directory, arguments);
}
