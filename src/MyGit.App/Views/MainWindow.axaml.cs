using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>
/// The main window. Besides the toolbar wiring: the command palette's keys (↑ ↓ Enter Esc),
/// and Ctrl+B / Ctrl+R to open the Branch and Repository dropdowns with their filter focused.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        TitleBarIcon.Attach(this);

        // Pick up branch switches made outside the app (terminal, IDE) when the user comes back.
        Activated += (_, _) => ViewModel?.RefreshCommand.Execute(null);

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        PaletteBox.AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
        PaletteList.AddHandler(TappedEvent, (_, _) => ViewModel?.Palette.RunSelected(), RoutingStrategies.Bubble);

        // A click outside the palette closes it.
        PaletteOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == PaletteOverlay)
            {
                ViewModel?.Palette.Close();
            }
        };
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (ViewModel is not null)
        {
            ViewModel.RepositoryPicker.CloseRequested += () => RepositoryButton.Flyout?.Hide();
            ViewModel.Branches.CloseRequested += () => BranchButton.Flyout?.Hide();
            if (BranchButton.Flyout is PopupFlyoutBase branchFlyout)
            {
                branchFlyout.Opening += (_, _) => _ = ViewModel.Branches.LoadAsync(ViewModel.CurrentRepository?.Path);
            }
            ViewModel.DialogOpening += () => RepositoryButton.Flyout?.Hide();
            ViewModel.Account.DialogOpening += () => AccountButton.Flyout?.Hide();

            AddShortcuts(ViewModel);

            // Branch dropdown: double-click a row (or Enter on the selected one) to switch to it / check it out.
            if (BranchButton.Flyout is Flyout { Content: Control branchList })
            {
                branchList.AddHandler(DoubleTappedEvent, (_, args) =>
                {
                    var row = (args.Source as Control)?.DataContext;
                    if (row is LocalBranchItemViewModel or RemoteBranchItemViewModel)
                    {
                        _ = ViewModel.Branches.RunPrimaryAsync(row);
                    }
                }, RoutingStrategies.Bubble);
                branchList.AddHandler(KeyDownEvent, (_, args) =>
                {
                    if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None && ViewModel.Branches.SelectedRow is { } selected)
                    {
                        args.Handled = true;
                        _ = ViewModel.Branches.RunPrimaryAsync(selected);
                    }
                }, RoutingStrategies.Tunnel);
            }

            ViewModel.Palette.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && ViewModel.Palette.IsOpen)
                {
                    Dispatcher.UIThread.Post(() => PaletteBox.Focus(), DispatcherPriority.Input);
                }
            };
        }
    }

    // Window-wide shortcuts, with ⌘ instead of Ctrl on a Mac (listed in MainWindowViewModel.Shortcuts).
    private void AddShortcuts(MainWindowViewModel viewModel)
    {
        var command = Hotkeys.Command;
        void Add(Key key, KeyModifiers modifiers, System.Windows.Input.ICommand action, string? parameter = null)
        {
            var binding = new KeyBinding { Gesture = new KeyGesture(key, modifiers), Command = action };
            if (parameter is not null)
            {
                binding.CommandParameter = parameter;
            }

            KeyBindings.Add(binding);
        }

        Add(Key.P, command | KeyModifiers.Shift, viewModel.OpenPaletteCommand);
        Add(Key.F, command | KeyModifiers.Shift, viewModel.Sync.FetchCommand);
        Add(Key.L, command | KeyModifiers.Shift, viewModel.Sync.PullCommand);
        Add(Key.U, command | KeyModifiers.Shift, viewModel.Sync.PushCommand);
        Add(Key.N, command | KeyModifiers.Shift, viewModel.Branches.NewBranchCommand);
        Add(Key.F5, KeyModifiers.None, viewModel.RefreshCommand);
        Add(Key.D1, command, viewModel.SelectTabCommand, "0");
        Add(Key.D2, command, viewModel.SelectTabCommand, "1");
        Add(Key.D3, command, viewModel.SelectTabCommand, "2");
        if (Hotkeys.IsMac)
        {
            Add(Key.OemComma, command, viewModel.OpenSettingsCommand); // ⌘, is Settings in every Mac app
        }
    }

    // Ctrl+B / Ctrl+R (⌘B / ⌘R): the Branch / Repository dropdown, ready to type a filter.
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != Hotkeys.Command || ViewModel is not { HasRepository: true } && e.Key == Key.B)
        {
            return;
        }

        var button = e.Key switch
        {
            Key.B => BranchButton,
            Key.R => RepositoryButton,
            _ => null,
        };

        if (button?.Flyout is not Flyout { Content: Control content } flyout)
        {
            return;
        }

        e.Handled = true;
        flyout.ShowAt(button);
        Dispatcher.UIThread.Post(() => content.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Input);
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.Palette is not { } palette)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                palette.Move(+1);
                break;
            case Key.Up:
                palette.Move(-1);
                break;
            case Key.Enter:
                palette.RunSelected();
                break;
            case Key.Escape:
                palette.Close();
                break;
            default:
                return;
        }

        if (palette.SelectedItem is { } selected)
        {
            PaletteList.ScrollIntoView(selected);
        }

        e.Handled = true;
    }
}
