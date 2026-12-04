using MyGit.Core.Git;
using MyGit.Core.History;

namespace MyGit.Core.Tests.History;

public sealed class HistoryBranchTests
{
    private readonly GitRunner _git = new();

    /// <summary>main: base → "main later"; feature (checked out): base → "mine 1" → "mine 2"; side: base → "side work".</summary>
    private static async Task<TempRepository> BranchesAsync()
    {
        var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "a", "base");
        await repository.RunAsync("branch", "side");
        await repository.RunAsync("checkout", "-q", "-b", "feature");
        await repository.CommitFileAsync("b.txt", "1", "mine 1");
        await repository.CommitFileAsync("b.txt", "2", "mine 2");
        await repository.RunAsync("checkout", "-q", "side");
        await repository.CommitFileAsync("s.txt", "s", "side work");
        await repository.RunAsync("checkout", "-q", "main");
        await repository.CommitFileAsync("a.txt", "later", "main later");
        await repository.RunAsync("checkout", "-q", "feature");
        return repository;
    }

    [Fact]
    public async Task OwnCommits_AreTheOnesOnNoOtherShownBranch()
    {
        using var repository = await BranchesAsync();
        var service = new HistoryBranchService(_git);

        var own = await service.GetOwnCommitsAsync(repository.Path, ["main"]);
        var subjects = (await repository.RunAsync("log", "--format=%H %s", "feature")).OutputLines
            .Where(line => own!.Contains(line[..40])).Select(line => line[41..]);
        Assert.Equal(["mine 2", "mine 1"], subjects);

        // Nothing else shown: everything is yours.
        Assert.Null(await service.GetOwnCommitsAsync(repository.Path, []));
    }

    [Fact]
    public async Task LocalBranches_MarkTheCurrentOne_AndTheDefaultIsMain()
    {
        using var repository = await BranchesAsync();
        var service = new HistoryBranchService(_git);

        var branches = await service.GetLocalBranchesAsync(repository.Path);
        Assert.Equal(["feature", "main", "side"], branches.Select(branch => branch.Name).Order());
        Assert.Equal("feature", Assert.Single(branches, branch => branch.IsCurrent).Name);
        Assert.Equal("main", await service.GetDefaultBranchAsync(repository.Path, branches.Select(branch => branch.Name).ToList()));
    }

    [Fact]
    public async Task PinnedBranches_ShowInTheLog()
    {
        using var repository = await BranchesAsync();
        var history = new HistoryService(_git);

        var alone = await history.GetCommitsAsync(repository.Path, 0, 50);
        Assert.DoesNotContain(alone, commit => commit.Subject == "side work");

        var withPins = await history.GetCommitsAsync(repository.Path, 0, 50, ["main", "side"]);
        Assert.Contains(withPins, commit => commit.Subject == "side work");
        Assert.Contains(withPins, commit => commit.Subject == "main later");
    }

    [Fact]
    public void PinsStore_RemembersPerRepository_AndIsNullUntilSet()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pins-{Guid.NewGuid():N}.json");
        try
        {
            var store = new HistoryPinsStore(file);
            Assert.Null(store.Get("github.com/a/b"));

            store.Set("github.com/a/b", ["main", "side", "main"]);
            Assert.Equal(["main", "side"], new HistoryPinsStore(file).Get("github.com/a/b"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Layout_GivesEachLineTheBranchWhoseTipStartedIt()
    {
        // feature: f2 → f1 → base; main: m1 → base. Newest first, topological.
        var layout = new GraphLayout();
        var f2 = layout.Add("f2", ["f1"], tipOf: "feature");
        var m1 = layout.Add("m1", ["base"], tipOf: "main");
        var f1 = layout.Add("f1", ["base"]);
        var root = layout.Add("base", []);

        Assert.Equal("feature", f2.NodeOwner);
        Assert.Equal("main", m1.NodeOwner);
        Assert.Equal("feature", f1.NodeOwner); // first parents carry the line down
        Assert.Contains(f1.Edges, edge => edge.Half == GraphHalf.Bottom && edge.Toward == "base" && edge.Owner == "feature");
        Assert.NotEqual(f2.NodeLane, m1.NodeLane);
        Assert.Equal(1, root.Edges.Count(edge => edge.Half == GraphHalf.Top && edge.Owner == "main"));
    }

    [Fact]
    public void Layout_StackedBranch_TheLowerBranchTakesTheLineFromItsTip()
    {
        // tests (stacked) → api → base, all in one line.
        var layout = new GraphLayout();
        var t1 = layout.Add("t1", ["a1"], tipOf: "tests");
        var a1 = layout.Add("a1", ["base"], tipOf: "api");

        Assert.Equal("tests", t1.NodeOwner);
        Assert.Equal("api", a1.NodeOwner);
        Assert.Contains(a1.Edges, edge => edge.Half == GraphHalf.Top && edge.Owner == "tests"); // the line into it is still tests'
        Assert.Contains(a1.Edges, edge => edge.Half == GraphHalf.Bottom && edge.Owner == "api");
    }
}
