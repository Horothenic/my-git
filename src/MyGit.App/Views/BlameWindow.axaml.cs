using MyGit.App.ViewModels.History;

namespace MyGit.App.Views;

/// <summary>A file's lines with who last changed each: ↑ ↓ to move, Enter or double-click to see that commit in History.</summary>
public sealed partial class BlameWindow : CardView
{
    public BlameWindow()
    {
        InitializeComponent();

        LineList.DoubleTapped += (_, _) => (DataContext as BlameViewModel)?.ShowInHistoryCommand.Execute(null);

        Opened += () =>
        {
            if (DataContext is BlameViewModel viewModel)
            {
                viewModel.Finished += Close;
                _ = viewModel.LoadAsync();
            }

            LineList.Focus();
        };
    }
}
