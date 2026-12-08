using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>The Pair an agent card. Everything happens in <see cref="PairAgentViewModel"/>.</summary>
public sealed partial class PairAgentWindow : CardView
{
    public PairAgentWindow()
    {
        InitializeComponent();
        Opened += () =>
        {
            if (DataContext is PairAgentViewModel viewModel)
            {
                viewModel.Finished += Close;
            }

            NameBox.Focus();
        };
    }
}
