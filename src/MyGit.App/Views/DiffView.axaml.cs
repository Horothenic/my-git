using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MyGit.App.Controls;
using MyGit.App.ViewModels.Changes;

namespace MyGit.App.Views;

/// <summary>
/// Mouse and keys in the diff.
/// Text, like a read-only editor: drag over one side to select, double-click a word, triple-click a line, Shift+click to
/// extend, Ctrl+A for the whole side, Ctrl+C copies (cut long lines are copied whole).
/// Picking lines (the Changes tab): click a red or green line number, Shift+click for a range, Ctrl+click to add, drag to
/// extend. Selected text picks its changed lines too (like Fork). A box goes around the picked lines (else the hunk under
/// the pointer) with Stage and Discard at its top right; Enter stages (or unstages) the lines, Del (⌫ on a Mac) discards, Esc clears.
/// </summary>
public sealed partial class DiffView : UserControl
{
    private enum Drag
    {
        None,
        Picking,
        Selecting,
    }

    // How far (in pixels) past the top or bottom of the list a drag scrolls it each time the mouse moves.
    private const double ScrollStep = 18;

    private Drag _drag;

    public DiffView()
    {
        InitializeComponent();

        // Tunnel, so the list doesn't treat the click as its own selection.
        DiffList.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        DiffList.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        DiffList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // Only let go of the pointer if the text selection took it: a button in the list (Stage hunk) holds it
            // while pressed, and taking it away before its release cancels the click.
            if (_drag == Drag.Selecting && ReferenceEquals(e.Pointer.Captured, DiffList))
            {
                e.Pointer.Capture(null);
            }

            _drag = Drag.None;
        }, RoutingStrategies.Tunnel);
        DiffList.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        // The hunk under the pointer gets the box. Leaving the list for the box's buttons keeps it (they're in DiffArea).
        DiffList.AddHandler(PointerMovedEvent, (_, e) => ViewModel?.HoverHunk(RowAt(e.Source)?.HunkIndex), RoutingStrategies.Bubble, handledEventsToo: true);
        DiffArea.PointerExited += (_, _) => ViewModel?.HoverHunk(null);

        // The box follows its rows as the list scrolls or resizes.
        DiffList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => PlaceBox(), RoutingStrategies.Bubble, handledEventsToo: true);
        DiffArea.SizeChanged += (_, _) => PlaceBox();

        // Search: keys in the box, focus when it opens, and scrolling to the current match.
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == Services.Hotkeys.Command && ViewModel is { } viewModel)
            {
                viewModel.OpenSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.F3 && ViewModel is { IsSearchOpen: true } searching)
            {
                (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? searching.PreviousMatchCommand : searching.NextMatchCommand).Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.MatchShown -= ScrollToMatch;
                viewModel.MatchShown += ScrollToMatch;
                viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                viewModel.PropertyChanged += OnViewModelPropertyChanged;
                viewModel.BoxChanged -= OnBoxChanged;
                viewModel.BoxChanged += OnBoxChanged;
            }
        };
    }

    // After the rows are laid out (a new file realizes its rows a moment later).
    private void OnBoxChanged()
    {
        PlaceBox();
        Avalonia.Threading.Dispatcher.UIThread.Post(PlaceBox, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Draws the box over its rows (only the part in view) and puts the buttons on its top right edge, kept in view
    // while the box's top is scrolled away.
    private void PlaceBox()
    {
        if (ViewModel is not { Box: { } box, HasLines: true })
        {
            BoxFrame.IsVisible = false;
            BoxActions.IsVisible = false;
            return;
        }

        int? firstShown = null;
        var lastShown = -1;
        double? top = null;
        double bottom = 0;
        double left = 0;
        double width = 0;
        foreach (var container in DiffList.GetRealizedContainers())
        {
            var index = DiffList.IndexFromContainer(container);
            if (index < 0 || !container.IsVisible)
            {
                continue;
            }

            firstShown = firstShown is { } shown ? Math.Min(shown, index) : index;
            lastShown = Math.Max(lastShown, index);
            if (index < box.First || index > box.Last || container.TranslatePoint(new Point(0, 0), BoxLayer) is not { } at)
            {
                continue;
            }

            // A hunk header has a gap above it (its margin): the box starts at the header itself.
            var gap = index == box.First && ViewModel.Rows[index].IsHunkHeader ? 6 : 0;
            top = top is { } y ? Math.Min(y, at.Y + gap) : at.Y + gap;
            bottom = Math.Max(bottom, at.Y + container.Bounds.Height);
            left = at.X;
            width = container.Bounds.Width;
        }

        if (top is not { } boxTop || firstShown is not { } first)
        {
            BoxFrame.IsVisible = false;
            BoxActions.IsVisible = false;
            return;
        }

        // Rows above or below the realized ones: the box runs off that edge.
        if (box.First < first)
        {
            boxTop = -4;
        }

        if (box.Last > lastShown)
        {
            bottom = BoxLayer.Bounds.Height + 4;
        }

        // One side's lines: the box covers that column only (old | 1 px line | new).
        if (ViewModel.BoxSide is { } side)
        {
            var half = (width - 1) / 2;
            left = side == DiffSide.Left ? left : left + half + 1;
            width = half;
        }

        Canvas.SetLeft(BoxFrame, left + 2);
        Canvas.SetTop(BoxFrame, boxTop);
        BoxFrame.Width = Math.Max(0, width - 4);
        BoxFrame.Height = Math.Max(0, bottom - boxTop);
        BoxFrame.IsVisible = true;

        BoxActions.Margin = new Thickness(0, Math.Clamp(boxTop - 13, 2, Math.Max(2, BoxLayer.Bounds.Height - 34)), Math.Max(0, BoxLayer.Bounds.Width - left - width) + 12, 0);
        BoxActions.IsVisible = true;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiffViewModel.IsSearchOpen) && ViewModel is { IsSearchOpen: true })
        {
            FocusSearch();
        }
    }

    /// <summary>Puts the cursor in the search box with its text selected (Ctrl+F again just selects it).</summary>
    public void FocusSearch() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }, Avalonia.Threading.DispatcherPriority.Input);

    private void ScrollToMatch(DiffRowViewModel row) => DiffList.ScrollIntoView(row);

    // In the search box: Enter / ↓ next, Shift+Enter / ↑ previous, Esc closes (back to the diff).
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Up:
                viewModel.PreviousMatchCommand.Execute(null);
                break;
            case Key.Enter:
            case Key.Down:
                viewModel.NextMatchCommand.Execute(null);
                break;
            case Key.Escape:
                viewModel.CloseSearchCommand.Execute(null);
                DiffList.Focus();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private DiffViewModel? ViewModel => DataContext as DiffViewModel;

    /// <summary>The red/green side under the pointer, with its row, which side it is, and whether it's on the line number.</summary>
    private static (DiffRowViewModel Row, DiffSide Side, bool OnNumber)? SideAt(object? source)
    {
        var onNumber = false;
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is TextBlock { Classes: var classes } && classes.Contains("line-number"))
            {
                onNumber = true;
            }

            if (visual is Border { Tag: string tag, DataContext: DiffRowViewModel row } border && border.Classes.Contains("diff-side"))
            {
                return (row, tag == "Left" ? DiffSide.Left : DiffSide.Right, onNumber);
            }
        }

        return null;
    }

    /// <summary>The text control of one side of the row under <paramref name="source"/> (or of a given row's container).</summary>
    private static DiffCodeText? CodeTextOf(Visual? container, DiffSide side)
    {
        var tag = side == DiffSide.Left ? "Left" : "Right";
        return container?.GetVisualDescendants().OfType<DiffCodeText>().FirstOrDefault(text => Equals(text.Tag, tag));
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } viewModel || !e.GetCurrentPoint(DiffList).Properties.IsLeftButtonPressed || SideAt(e.Source) is not { } hit)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(Services.Hotkeys.Command); // ⌘ on a Mac
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        DiffList.Focus(); // so Ctrl+C / Enter / Del / Esc reach the diff
        e.Handled = true;

        // A changed line's number picks it (to stage, unstage or discard just that line).
        if (hit.OnNumber && viewModel.CanEditLines && hit.Row.RefFor(hit.Side) is not null)
        {
            viewModel.ClearTextSelection();
            viewModel.Pick(hit.Row, hit.Side, ctrl, shift);
            _drag = !ctrl && !shift ? Drag.Picking : Drag.None;
            return;
        }

        // The text: select like an editor.
        var container = DiffList.ContainerFromItem(hit.Row);
        if (CodeTextOf(container, hit.Side) is not { } code)
        {
            return;
        }

        var position = code.CharacterAt(e.GetPosition(code));
        switch (e.ClickCount)
        {
            case 2:
                viewModel.SelectWord(hit.Row, hit.Side, position);
                _drag = Drag.None;
                break;
            case >= 3:
                viewModel.SelectLine(hit.Row, hit.Side);
                _drag = Drag.None;
                break;
            default:
                viewModel.BeginTextSelection(hit.Row, hit.Side, position, extend: shift);
                _drag = Drag.Selecting;
                e.Pointer.Capture(DiffList); // keep getting moves when the mouse leaves the list
                break;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drag == Drag.None || ViewModel is not { } viewModel || !e.GetCurrentPoint(DiffList).Properties.IsLeftButtonPressed)
        {
            _drag = Drag.None;
            return;
        }

        var point = e.GetPosition(DiffList);
        if (_drag == Drag.Picking)
        {
            if (SideAt(DiffList.InputHitTest(point)) is { } hit)
            {
                viewModel.DragTo(hit.Row, hit.Side);
            }

            return;
        }

        // Past the top or bottom: scroll, and select up to the first or last line in view.
        var scroller = DiffList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scroller is not null && (point.Y < 0 || point.Y > DiffList.Bounds.Height))
        {
            var step = point.Y < 0 ? -ScrollStep : ScrollStep;
            scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + step, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
        }

        var probe = new Point(Math.Clamp(point.X, 1, DiffList.Bounds.Width - 2), Math.Clamp(point.Y, 1, DiffList.Bounds.Height - 2));
        var row = RowAt(DiffList.InputHitTest(probe));
        if (row is null || !row.HasText(viewModel.TextSide))
        {
            return;
        }

        if (CodeTextOf(DiffList.ContainerFromItem(row), viewModel.TextSide) is { } code)
        {
            var local = e.GetPosition(code);
            var position = point.Y < 0 ? 0
                : point.Y > DiffList.Bounds.Height ? row.ShownText(viewModel.TextSide).Length
                : code.CharacterAt(new Point(Math.Max(0, local.X), local.Y));
            viewModel.ExtendTextSelection(row, position);
        }
    }

    private static DiffRowViewModel? RowAt(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is Control { DataContext: DiffRowViewModel row })
            {
                return row;
            }
        }

        return null;
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        // Ctrl+C (⌘C) copies the selected text; Ctrl+A (⌘A) selects one whole side.
        if (e.KeyModifiers == Services.Hotkeys.Command && e.Key is Key.C or Key.A)
        {
            e.Handled = true;
            if (e.Key == Key.A)
            {
                viewModel.SelectAllText();
            }
            else if (viewModel.GetSelectedText() is { } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }

            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape && viewModel.HasTextSelection && !viewModel.HasSelection)
        {
            viewModel.ClearTextSelection();
            e.Handled = true;
            return;
        }

        if (!viewModel.HasChosenLines)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                viewModel.StageBoxCommand.Execute(null);
                e.Handled = true;
                break;
            case var key when viewModel.IsUnstaged && Services.Hotkeys.IsDiscard(key):
                viewModel.DiscardBoxCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                viewModel.ClearPickedCommand.Execute(null);
                viewModel.ClearTextSelection();
                e.Handled = true;
                break;
        }
    }
}
