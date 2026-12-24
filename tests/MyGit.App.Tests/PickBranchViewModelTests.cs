using MyGit.App.ViewModels;

namespace MyGit.App.Tests;

public sealed class PickBranchViewModelTests
{
    private readonly PickBranchViewModel _picker = new("Cherry-pick", "Which branch?", "Cherry-pick",
    [
        new BranchChoice("done", "already has it", CanPick: false),
        new BranchChoice("feat/one", string.Empty, CanPick: true),
        new BranchChoice("open", "open in another folder", CanPick: false),
        new BranchChoice("feat/two", string.Empty, CanPick: true),
    ]);

    [Fact]
    public void The_arrows_skip_branches_that_cant_be_picked()
    {
        Assert.Equal("feat/one", _picker.Selected?.Name);

        _picker.Move(+1);
        Assert.Equal("feat/two", _picker.Selected?.Name);

        _picker.Move(+1); // already the last one
        Assert.Equal("feat/two", _picker.Selected?.Name);
    }

    [Fact]
    public void A_search_that_only_finds_unpickable_branches_cant_be_confirmed()
    {
        _picker.Query = "OPEN";

        Assert.Equal(["open"], _picker.Rows.Select(row => row.Name));
        Assert.False(_picker.PickCommand.CanExecute(null));
    }

    [Fact]
    public void Picking_says_which_branch_and_closes()
    {
        var closed = false;
        _picker.Finished += () => closed = true;

        _picker.Query = "two";
        _picker.PickCommand.Execute(null);

        Assert.True(closed);
        Assert.Equal("feat/two", _picker.Chosen);
    }
}
