using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>Picks one of your local branches: type to filter, ↑ ↓ to move, Enter or double-click to pick, Esc to cancel.</summary>
public sealed partial class PickBranchWindow : Window
{
    public PickBranchWindow()
    {
        InitializeComponent();
        TitleBarIcon.Attach(this);

        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not PickBranchViewModel viewModel)
            {
                return;
            }

            switch (e.Key)
            {
                case Key.Down or Key.Up:
                    viewModel.Move(e.Key == Key.Down ? +1 : -1);
                    if (viewModel.Selected is { } row)
                    {
                        BranchList.ScrollIntoView(row);
                    }

                    e.Handled = true;
                    break;
                case Key.Enter:
                    viewModel.PickCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }, RoutingStrategies.Tunnel);

        BranchList.DoubleTapped += (_, _) => (DataContext as PickBranchViewModel)?.PickCommand.Execute(null);

        Opened += (_, _) =>
        {
            if (DataContext is PickBranchViewModel viewModel)
            {
                viewModel.Finished += Close;
            }

            SearchBox.Focus();
        };
    }
}
