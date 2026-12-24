using Avalonia.Controls;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>The list of keyboard shortcuts (from <see cref="MainWindowViewModel.Shortcuts"/>).</summary>
public sealed partial class ShortcutsWindow : CardView
{
    /// <summary>A row of the list.</summary>
    public sealed record Row(string Keys, string Action);

    public ShortcutsWindow()
    {
        InitializeComponent();
        List.ItemsSource = MainWindowViewModel.Shortcuts.Select(shortcut => new Row(Hotkeys.Show(shortcut.Keys), Hotkeys.Show(shortcut.Action))).ToList();
        CloseButton.Click += (_, _) => Close();
    }
}
