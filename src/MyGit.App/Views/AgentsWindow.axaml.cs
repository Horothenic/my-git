using Avalonia.Controls;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>The Agents window: setting them up, the paired ones, and Advanced. Everything happens in <see cref="AgentsViewModel"/>.</summary>
public sealed partial class AgentsWindow : CardView
{
    public AgentsWindow()
    {
        InitializeComponent();
        Opened += () =>
        {
            if (DataContext is AgentsViewModel viewModel)
            {
                viewModel.Finished += Close;
            }
        };
    }
}
