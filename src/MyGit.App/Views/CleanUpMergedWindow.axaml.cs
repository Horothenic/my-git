using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>"Delete 3 merged branches?". Everything happens in <see cref="CleanUpMergedViewModel"/>.</summary>
public sealed partial class CleanUpMergedWindow : CardView
{
    public CleanUpMergedWindow()
    {
        InitializeComponent();
        Opened += () =>
        {
            if (DataContext is CleanUpMergedViewModel viewModel)
            {
                viewModel.Finished += Close;
            }
        };
    }
}
