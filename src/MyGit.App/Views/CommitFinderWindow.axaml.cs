using Avalonia.Input;
using Avalonia.Interactivity;
using MyGit.App.ViewModels.History;

namespace MyGit.App.Views;

/// <summary>Finds a commit, or lists a file's: type to search, ↑ ↓ to move, Enter or double-click to see it in History.</summary>
public sealed partial class CommitFinderWindow : CardView
{
    public CommitFinderWindow()
    {
        InitializeComponent();

        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && DataContext is CommitFinderViewModel viewModel)
            {
                viewModel.Move(e.Key == Key.Down ? +1 : -1);
                if (viewModel.Selected is { } row)
                {
                    CommitList.ScrollIntoView(row);
                }

                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        CommitList.DoubleTapped += (_, _) => (DataContext as CommitFinderViewModel)?.ShowInHistoryCommand.Execute(null);

        Opened += () =>
        {
            if (DataContext is CommitFinderViewModel viewModel)
            {
                viewModel.Finished += Close;
                _ = viewModel.LoadAsync();
            }

            SearchBox.Focus();
        };
    }
}
