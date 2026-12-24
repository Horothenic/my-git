using CommunityToolkit.Mvvm.Input;
using Material.Icons;
using MyGit.App.ViewModels;

namespace MyGit.App.Tests;

public sealed class CommandPaletteViewModelTests
{
    private readonly CommandPaletteViewModel _palette = new();
    private readonly List<string> _ran = [];

    [Fact]
    public void Every_word_typed_has_to_be_in_the_title()
    {
        _palette.Open([Item("Push"), Item("Push stack"), Item("Pull (rebase)")]);

        _palette.Query = "stack PUSH";

        Assert.Equal(["Push stack"], Titles());
    }

    [Fact]
    public void Titles_that_start_with_it_come_first()
    {
        _palette.Open([Item("Force push"), Item("New branch"), Item("Push")]);

        _palette.Query = "push";

        Assert.Equal(["Push", "Force push"], Titles());
    }

    [Fact]
    public void What_cant_run_now_is_listed_last_and_does_nothing()
    {
        _palette.Open([Item("Abort", canRun: false), Item("Fetch")]);
        Assert.Equal(["Fetch", "Abort"], Titles());

        _palette.SelectedItem = _palette.Items[1];
        _palette.RunSelected();

        Assert.True(_palette.IsOpen);
        Assert.Empty(_ran);
    }

    [Fact]
    public void Running_one_closes_the_palette()
    {
        _palette.Open([Item("Fetch"), Item("Push")]);

        _palette.Move(+1);
        _palette.RunSelected();

        Assert.False(_palette.IsOpen);
        Assert.Equal(["Push"], _ran);
    }

    private IEnumerable<string> Titles() => _palette.Items.Select(item => item.Title);

    private PaletteItem Item(string title, bool canRun = true) =>
        new(title, MaterialIconKind.Refresh, new RelayCommand(() => _ran.Add(title), () => canRun));
}
