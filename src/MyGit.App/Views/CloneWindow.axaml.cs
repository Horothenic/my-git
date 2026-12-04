using System.ComponentModel;
using Avalonia.Controls;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

public sealed partial class CloneWindow : CardView
{
    private const double FormWidth = 560;
    private const double FormHeight = 600;
    private const double PopupWidth = 460;

    public CloneWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is CloneViewModel viewModel)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    // The form is a resizable dialog; while cloning the window shrinks to a compact popup.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CloneViewModel.IsForm) || sender is not CloneViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsForm)
        {
            Width = FormWidth;
            Height = FormHeight;
        }
        else
        {
            Width = PopupWidth;
            Height = double.NaN; // as tall as the progress needs
        }
    }
}
