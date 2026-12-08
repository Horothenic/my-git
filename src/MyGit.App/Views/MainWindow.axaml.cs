using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MyGit.App.Services;
using MyGit.App.ViewModels;

namespace MyGit.App.Views;

/// <summary>
/// The main window. Besides the toolbar wiring: the command palette's and branch picker's keys (↑ ↓ Enter Esc),
/// Ctrl+B for the branch picker, and Ctrl+R for the Repository dropdown with its filter focused.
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

        // The branch picker: a click outside closes it; double-click a branch to switch to it (or check it out).
        BranchPickerOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == BranchPickerOverlay)
            {
                ViewModel?.Branches.ClosePickerCommand.Execute(null);
            }
        };
        BranchPickerOverlay.AddHandler(DoubleTappedEvent, (_, e) =>
        {
            var row = (e.Source as Control)?.DataContext;
            if (ViewModel is { } viewModel && row is LocalBranchItemViewModel or RemoteBranchItemViewModel)
            {
                _ = viewModel.Branches.RunPrimaryAsync(row);
            }
        }, RoutingStrategies.Bubble);
        BranchPickerOverlay.AddHandler(KeyDownEvent, OnBranchPickerKeyDown, RoutingStrategies.Tunnel);

        // The "running" list: a click outside closes it.
        ActivityOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == ActivityOverlay)
            {
                ViewModel?.Activity.CloseListCommand.Execute(null);
            }
        };

        // The repositories popup: a click outside closes it; keys and drag to reorder.
        RepositoryOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == RepositoryOverlay)
            {
                ViewModel?.RepositoryPicker.ClosePickerCommand.Execute(null);
            }
        };
        RepositoryOverlay.AddHandler(KeyDownEvent, OnRepositoryKeyDown, RoutingStrategies.Tunnel);
        RepositoryRows.AddHandler(PointerPressedEvent, OnRepositoryDragStart, RoutingStrategies.Tunnel);
        RepositoryRows.AddHandler(PointerMovedEvent, OnRepositoryDragMove, RoutingStrategies.Tunnel);
        RepositoryRows.AddHandler(PointerReleasedEvent, (_, _) => _draggedRepository = null, RoutingStrategies.Tunnel);

        // The account popup: a click outside closes it, and so does picking anything in it.
        AccountOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == AccountOverlay && ViewModel is { } viewModel)
            {
                viewModel.IsAccountMenuOpen = false;
            }
        };
        AccountPanel.AddHandler(Button.ClickEvent, (_, _) =>
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.IsAccountMenuOpen = false;
            }
        }, RoutingStrategies.Bubble);

        // The bell's list: a click outside closes it.
        BellOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == BellOverlay)
            {
                ViewModel?.Notifications.CloseHistoryCommand.Execute(null);
            }
        };

        // The agents' list: a click outside closes it.
        AgentActivityOverlay.PointerPressed += (_, e) =>
        {
            if (e.Source == AgentActivityOverlay)
            {
                ViewModel?.AgentActivity?.CloseListCommand.Execute(null);
            }
        };

        // A green toast waits while the pointer is on it.
        ToastList.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var hovered = (e.Source as Control)?.FindAncestorOfType<Border>(includeSelf: true) is { } border
                ? border.GetSelfAndLogicalAncestors().OfType<Control>().Select(control => control.DataContext).OfType<ToastViewModel>().FirstOrDefault()
                : null;
            foreach (var toast in ViewModel?.Notifications.Shown ?? [])
            {
                toast.IsHovered = ReferenceEquals(toast, hovered);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        ToastList.PointerExited += (_, _) =>
        {
            foreach (var toast in ViewModel?.Notifications.Shown ?? [])
            {
                toast.IsHovered = false;
            }
        };

        // The branch picker: half the window wide, at least 560 px (but never wider than the window).
        // As tall as its branches need (a handful of rows for most), up to the window's height when a search lists many.
        // The interactive rebase plan: up to 820 px wide and the window's height (its list scrolls).
        RebasePlanOverlay.SizeChanged += (_, e) =>
        {
            RebasePlanPanel.Width = Math.Min(820, Math.Max(0, e.NewSize.Width - 40));
            RebasePlanPanel.MaxHeight = Math.Max(240, e.NewSize.Height - 72);
        };

        BranchPickerOverlay.SizeChanged += (_, e) =>
        {
            BranchPickerPanel.Width = Math.Min(Math.Max(BranchPickerMinWidth, e.NewSize.Width / 2), Math.Max(0, e.NewSize.Width - 40));
            BranchPickerPanel.MaxHeight = Math.Max(240, e.NewSize.Height - 72);
        };
    }

    private const double BranchPickerMinWidth = 560;

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    // Closes the popup on top (if any is open); true when one was.
    private static bool CloseTopPopup(MainWindowViewModel viewModel)
    {
        if (viewModel.Palette.IsOpen)
        {
            viewModel.Palette.Close();
        }
        else if (viewModel.Operation.Planner is { } plan)
        {
            plan.CancelCommand.Execute(null);
        }
        else if (viewModel.RepositoryPicker.IsOpen)
        {
            viewModel.RepositoryPicker.ClosePickerCommand.Execute(null);
        }
        else if (viewModel.Branches.IsPickerOpen)
        {
            viewModel.Branches.ClosePickerCommand.Execute(null);
        }
        else if (viewModel.IsAccountMenuOpen)
        {
            viewModel.IsAccountMenuOpen = false;
        }
        else if (viewModel.Notifications.IsHistoryOpen)
        {
            viewModel.Notifications.CloseHistoryCommand.Execute(null);
        }
        else if (viewModel.AgentActivity?.IsListOpen == true)
        {
            viewModel.AgentActivity.CloseListCommand.Execute(null);
        }
        else if (viewModel.Activity.IsListOpen)
        {
            viewModel.Activity.CloseListCommand.Execute(null);
        }
        else
        {
            return false;
        }

        return true;
    }

    // The repository being dragged by its handle (to a new place in the list), or null.
    private RepositoryItemViewModel? _draggedRepository;

    private static RepositoryItemViewModel? RepositoryAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext).OfType<RepositoryItemViewModel>().FirstOrDefault();

    private void OnRepositoryDragStart(object? sender, PointerPressedEventArgs e)
    {
        var onGrip = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("repo-grip")) == true;
        if (onGrip && RepositoryAt(e.Source) is { } item)
        {
            _draggedRepository = item;
            e.Pointer.Capture(RepositoryRows);
            e.Handled = true; // the row's own click (open) doesn't run
        }
    }

    private void OnRepositoryDragMove(object? sender, PointerEventArgs e)
    {
        if (_draggedRepository is not { } dragged || ViewModel?.RepositoryPicker is not { } picker || !e.GetCurrentPoint(RepositoryRows).Properties.IsLeftButtonPressed)
        {
            _draggedRepository = null;
            return;
        }

        if (RepositoryAt(RepositoryRows.InputHitTest(e.GetPosition(RepositoryRows))) is { } over && !ReferenceEquals(over, dragged))
        {
            var target = picker.Items.IndexOf(over);
            picker.MoveTo(dragged, target);
            _draggedRepository = picker.Find(dragged.Path);
        }
    }

    // In the repositories popup: ↑ ↓ move, Enter opens, Alt+↑ ↓ moves the repository in the list, Esc closes.
    private void OnRepositoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.RepositoryPicker is not { } picker)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                picker.ClosePickerCommand.Execute(null);
                break;
            case Key.Enter:
                picker.OpenSelected();
                break;
            case Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.Alt && picker.SelectedItem is { } moving:
                picker.MoveBy(moving, e.Key == Key.Down ? +1 : -1);
                break;
            case Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.None:
                picker.MoveSelection(e.Key == Key.Down ? +1 : -1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (ViewModel is not null)
        {
            ViewModel.DialogOpening += () => ViewModel.RepositoryPicker.ClosePickerCommand.Execute(null);
            ViewModel.RepositoryPicker.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(RepositoryPickerViewModel.IsOpen) && ViewModel.RepositoryPicker.IsOpen)
                {
                    Dispatcher.UIThread.Post(() => RepositorySearchBox.Focus(), DispatcherPriority.Input);
                }
            };
            ViewModel.Account.DialogOpening += () => ViewModel.IsAccountMenuOpen = false;

            AddShortcuts(ViewModel);

            ViewModel.Branches.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BranchesViewModel.IsPickerOpen) && ViewModel.Branches.IsPickerOpen)
                {
                    Dispatcher.UIThread.Post(() => BranchSearchBox.Focus(), DispatcherPriority.Input);
                }
            };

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
        // The tabs are Alt+1…3 (Ctrl+1…9 opens repositories).
        Add(Key.D1, KeyModifiers.Alt, viewModel.SelectTabCommand, "0");
        Add(Key.D2, KeyModifiers.Alt, viewModel.SelectTabCommand, "1");
        Add(Key.D3, KeyModifiers.Alt, viewModel.SelectTabCommand, "2");
        if (Hotkeys.IsMac)
        {
            Add(Key.OemComma, command, viewModel.OpenSettingsCommand); // ⌘, is Settings in every Mac app
        }
    }

    // Ctrl+B (⌘B): the branch picker. Ctrl+R (⌘R): the Repository dropdown, ready to type a filter.
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // A card (confirm, Settings, ...) is open: it takes the keys. Esc goes on to it (it cancels the top card);
        // the window's shortcuts wait.
        if (Dialogs.IsOpen)
        {
            if (e.Key != Key.Escape && KeyBindings.Any(binding => binding.Gesture?.Matches(e) == true))
            {
                e.Handled = true;
            }

            return;
        }

        // Esc closes the open popup wherever the focus is (after switching repositories it isn't inside the popup).
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && ViewModel is { } open && CloseTopPopup(open))
        {
            e.Handled = true;
            return;
        }

        // While a rebase runs the window takes no keys either (shortcuts would start other git commands).
        if (ViewModel is { IsBlocked: true })
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != Hotkeys.Command || ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.F && viewModel.HasRepository && viewModel.SelectedTabIndex is 0 or 1)
        {
            e.Handled = true;
            (viewModel.SelectedTabIndex == 0 ? viewModel.Changes.Diff : viewModel.History.Diff).OpenSearch();
            return;
        }

        if (e.Key == Key.B && viewModel.HasRepository)
        {
            e.Handled = true;
            viewModel.Branches.OpenPickerCommand.Execute(null);
            return;
        }

        if (e.Key == Key.R)
        {
            e.Handled = true;
            viewModel.RepositoryPicker.OpenPickerCommand.Execute(null);
            return;
        }

        // Ctrl+1…9: the repositories, in your order.
        if (e.Key is >= Key.D1 and <= Key.D9)
        {
            e.Handled = true;
            viewModel.RepositoryPicker.OpenNumber(e.Key - Key.D0);
        }
    }

    // In the branch picker: ↑ ↓ move through the branches, Enter switches (or checks out), Esc closes.
    private void OnBranchPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.Branches is not { } branches || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                branches.ClosePickerCommand.Execute(null);
                break;
            case Key.Enter when branches.SelectedRow is { } selected:
                _ = branches.RunPrimaryAsync(selected);
                break;
            case Key.Down or Key.Up:
                if (branches.MoveSelection(e.Key == Key.Down ? +1 : -1) is { } row)
                {
                    (LocalBranchRows.ContainerFromItem(row) ?? RemoteBranchRows.ContainerFromItem(row))?.BringIntoView();
                }

                break;
            default:
                return;
        }

        e.Handled = true;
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
