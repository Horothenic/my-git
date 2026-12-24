using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Animation;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using MyGit.App.ViewModels.Changes;

namespace MyGit.App.Views;

/// <summary>
/// Keyboard and mouse handling for the Changes tab. The view model does the work; this file
/// only turns keys, double-clicks and menu clicks into calls with the selected tree nodes.
///
/// Keys: Enter = stage / unstage, Del = discard, H = hide / unhide,
///       Ctrl+H = show hidden files, Ctrl+Enter = commit.
/// </summary>
public sealed partial class ChangesView : UserControl
{
    // Set while one tree clears the other's selection, so that doesn't clear the diff.
    private bool _syncingSelection;

    public ChangesView()
    {
        InitializeComponent();

        UnstagedTree.SelectionChanged += (_, _) => OnSelectionChanged(UnstagedTree, StagedTree, staged: false);
        StagedTree.SelectionChanged += (_, _) => OnSelectionChanged(StagedTree, UnstagedTree, staged: true);

        // Tunnel: on a file inside a folder, the folder's row would take Enter first (to expand or collapse) and stop it.
        UnstagedTree.AddHandler(KeyDownEvent, (_, e) => OnTreeKeyDown(e, staged: false), RoutingStrategies.Tunnel);
        StagedTree.AddHandler(KeyDownEvent, (_, e) => OnTreeKeyDown(e, staged: true), RoutingStrategies.Tunnel);

        // Tunnel too: a folder's row takes a double-click to expand or collapse and stops it, so folders never moved.
        UnstagedTree.AddHandler(DoubleTappedEvent, (_, e) => OnTreeDoubleTapped(e, staged: false), RoutingStrategies.Tunnel);
        StagedTree.AddHandler(DoubleTappedEvent, (_, e) => OnTreeDoubleTapped(e, staged: true), RoutingStrategies.Tunnel);

        // Unstaged menu
        UnstagedStageItem.Click += (_, _) => RunAndSelectNext(UnstagedTree, staged: false, vm => vm.StageAsync(Selection(UnstagedTree)));
        UnstagedDiscardItem.Click += (_, _) => RunAndSelectNext(UnstagedTree, staged: false, vm => vm.DiscardAsync(Selection(UnstagedTree)));
        UnstagedHideItem.Click += (_, _) => RunAndSelectNext(UnstagedTree, staged: false, vm => vm.ToggleHiddenAsync(Selection(UnstagedTree)));
        UnstagedHistoryItem.Click += (_, _) => WithFirst(UnstagedTree, (vm, node) => vm.ShowFileHistory(node));
        UnstagedBlameItem.Click += (_, _) => WithFirst(UnstagedTree, (vm, node) => vm.ShowBlame(node));
        UnstagedOpenItem.Click += (_, _) => WithFirst(UnstagedTree, (vm, node) => vm.OpenInEditor(node));
        UnstagedExplorerItem.Click += (_, _) => WithFirst(UnstagedTree, (vm, node) => vm.ShowInExplorer(node));
        UnstagedCopyItem.Click += (_, _) => WithFirst(UnstagedTree, (vm, node) => _ = vm.CopyPathAsync(node));
        UnstagedTree.ContextMenu!.Opening += (_, _) =>
        {
            UnstagedHideItem.Header = ViewModel?.IsShowingHidden == true ? "Unhide" : "Hide";
            UnstagedHistoryItem.IsEnabled = UnstagedBlameItem.IsEnabled = Selection(UnstagedTree).FirstOrDefault() is { IsFile: true };
        };

        // Staged menu
        StagedTree.ContextMenu!.Opening += (_, _) =>
            StagedHistoryItem.IsEnabled = StagedBlameItem.IsEnabled = Selection(StagedTree).FirstOrDefault() is { IsFile: true };
        StagedUnstageItem.Click += (_, _) => RunAndSelectNext(StagedTree, staged: true, vm => vm.UnstageAsync(Selection(StagedTree)));
        StagedHistoryItem.Click += (_, _) => WithFirst(StagedTree, (vm, node) => vm.ShowFileHistory(node));
        StagedBlameItem.Click += (_, _) => WithFirst(StagedTree, (vm, node) => vm.ShowBlame(node));
        StagedOpenItem.Click += (_, _) => WithFirst(StagedTree, (vm, node) => vm.OpenInEditor(node));
        StagedExplorerItem.Click += (_, _) => WithFirst(StagedTree, (vm, node) => vm.ShowInExplorer(node));
        StagedCopyItem.Click += (_, _) => WithFirst(StagedTree, (vm, node) => _ = vm.CopyPathAsync(node));

        UnstagedStashItem.Click += (_, _) => RunAndSelectNext(UnstagedTree, staged: false, vm => vm.StashAsync(Selection(UnstagedTree)));

        // The resolver's ↑/↓ (and each choice) scroll to the conflict they land on.
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } viewModel)
            {
                RestoreFileListWidth(viewModel);
                viewModel.Resolver.ScrollRequested -= ScrollToConflict;
                viewModel.Resolver.ScrollRequested += ScrollToConflict;
                viewModel.Resolver.SaveRefused -= ShakeSaveButton;
                viewModel.Resolver.SaveRefused += ShakeSaveButton;
            }
        };

        // A conflict takes over the right side; picking a normal file gives it back.
        UnstagedTree.SelectionChanged += (_, _) => { if (UnstagedTree.SelectedItems.Count > 0) { ConflictList.SelectedItem = null; } };
        StagedTree.SelectionChanged += (_, _) => { if (StagedTree.SelectedItems.Count > 0) { ConflictList.SelectedItem = null; } };

        // Picking a file in a tree takes the diff back from a stash file, and the other way round.
        StashFilesList.SelectionChanged += (_, _) =>
        {
            if (StashFilesList.SelectedItem is not null)
            {
                _syncingSelection = true;
                UnstagedTree.SelectedItems.Clear();
                StagedTree.SelectedItems.Clear();
                _syncingSelection = false;
            }
        };

        // Shortcuts that work anywhere in the tab, even while typing the commit message.
        AddHandler(KeyDownEvent, OnViewKeyDown, RoutingStrategies.Tunnel);

    }

    private ChangesViewModel? ViewModel => DataContext as ChangesViewModel;

    // The file lists' width: as dragged last time (kept within the minimums), and saved when a drag ends.
    private void RestoreFileListWidth(ChangesViewModel viewModel)
    {
        var files = ColumnsGrid.ColumnDefinitions[0];
        if (viewModel.FileListWidth is { } saved && saved > 0)
        {
            files.Width = new GridLength(Math.Max(files.MinWidth, saved));
        }

        ColumnSplitter.DragCompleted -= SaveFileListWidth;
        ColumnSplitter.DragCompleted += SaveFileListWidth;
        ColumnsGrid.SizeChanged -= KeepDiffVisible;
        ColumnsGrid.SizeChanged += KeepDiffVisible;
    }

    // A width saved on a bigger window must still leave the diff its minimum (the saved width stays for next time).
    private void KeepDiffVisible(object? sender, SizeChangedEventArgs e)
    {
        var files = ColumnsGrid.ColumnDefinitions[0];
        var room = e.NewSize.Width - ColumnsGrid.ColumnDefinitions[1].Width.Value - ColumnsGrid.ColumnDefinitions[2].MinWidth;
        var wanted = ViewModel?.FileListWidth ?? files.Width.Value;
        var fits = Math.Max(files.MinWidth, Math.Min(wanted, room));
        if (Math.Abs(fits - files.Width.Value) > 0.5)
        {
            files.Width = new GridLength(fits);
        }
    }

    private void SaveFileListWidth(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.FileListWidth = Math.Round(ColumnsGrid.ColumnDefinitions[0].ActualWidth);
        }
    }

    private void ScrollToConflict(ConflictBlockViewModel block) =>
        ResolverSegments.ContainerFromItem(block)?.BringIntoView();

    // A quick side-to-side shake: "not yet, some conflicts are undecided".
    private static readonly Animation Shake = new()
    {
        Duration = TimeSpan.FromMilliseconds(400),
        Children =
        {
            ShakeFrame(0.0, 0),
            ShakeFrame(0.15, -7),
            ShakeFrame(0.3, 7),
            ShakeFrame(0.45, -5),
            ShakeFrame(0.6, 5),
            ShakeFrame(0.8, -2),
            ShakeFrame(1.0, 0),
        },
    };

    private void ShakeSaveButton() => _ = Shake.RunAsync(SaveResolvedButton);

    private static KeyFrame ShakeFrame(double cue, double x) => new()
    {
        Cue = new Cue(cue),
        Setters = { new Setter(TranslateTransform.XProperty, x) },
    };

    private static List<FileTreeNodeViewModel> Selection(TreeView tree) =>
        tree.SelectedItems.OfType<FileTreeNodeViewModel>().ToList();

    private void OnSelectionChanged(TreeView tree, TreeView other, bool staged)
    {
        if (_syncingSelection || ViewModel is not { } viewModel)
        {
            return;
        }

        var selection = Selection(tree);

        if (selection.Count > 0 && other.SelectedItems.Count > 0)
        {
            _syncingSelection = true;
            other.SelectedItems.Clear();
            _syncingSelection = false;
        }

        if (selection.Count > 0)
        {
            StashFilesList.SelectedItem = null;
        }

        // Show the most recently selected file.
        var file = tree.SelectedItem as FileTreeNodeViewModel ?? selection.LastOrDefault();
        if (file is { IsFile: true })
        {
            _ = viewModel.SelectFileAsync(file, staged);
        }
        else if (selection.Count == 0 && other.SelectedItems.Count == 0)
        {
            _ = viewModel.SelectFileAsync(null, staged);
        }
    }

    private void OnTreeKeyDown(KeyEventArgs e, bool staged)
    {
        var tree = staged ? StagedTree : UnstagedTree;

        // Ctrl+A selects every file shown (then Enter stages or unstages them all).
        if (e.KeyModifiers == Services.Hotkeys.Command && e.Key == Key.A)
        {
            tree.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                RunAndSelectNext(tree, staged, vm => vm.ToggleStageAsync(Selection(tree), staged));
                e.Handled = true;
                break;
            case var key when !staged && Services.Hotkeys.IsDiscard(key):
                RunAndSelectNext(tree, staged, vm => vm.DiscardAsync(Selection(tree)));
                e.Handled = true;
                break;
            case Key.H when !staged:
                RunAndSelectNext(tree, staged, vm => vm.ToggleHiddenAsync(Selection(tree)));
                e.Handled = true;
                break;
        }
    }

    private void OnTreeDoubleTapped(TappedEventArgs e, bool staged)
    {
        // Double-click on a file or folder row moves it (and the folder doesn't open or close); double-clicking the
        // expander arrow doesn't.
        if (e.Source is Control { DataContext: FileTreeNodeViewModel node } source
            && source.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(includeSelf: true) is null)
        {
            e.Handled = true;
            RunAndSelectNext(staged ? StagedTree : UnstagedTree, staged, vm => vm.ToggleStageAsync([node], staged));
        }
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != Services.Hotkeys.Command || ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.H)
        {
            viewModel.ToggleHiddenViewCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            viewModel.CommitCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Runs an action that takes the selected files out of their list (stage, unstage, hide, discard, stash), then
    /// selects the file that came after them (or before, at the end of the list), so Enter / H / Del can go on with
    /// the next one. When the files are still there afterwards (a cancelled discard), the selection stays.
    /// </summary>
    private void RunAndSelectNext(TreeView tree, bool staged, Func<ChangesViewModel, Task> action)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var list = staged ? viewModel.Staged : viewModel.Unstaged;
        var order = list.Files.Select(file => file.Path).ToList();
        var picked = Selection(tree).SelectMany(node => node.Files()).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        string? next = null;
        if (picked.Count > 0)
        {
            var first = order.FindIndex(picked.Contains);
            var last = order.FindLastIndex(picked.Contains);
            next = order.Skip(last + 1).FirstOrDefault(path => !picked.Contains(path))
                   ?? order.Take(Math.Max(first, 0)).LastOrDefault(path => !picked.Contains(path));
        }

        _ = RunThenSelectAsync();

        async Task RunThenSelectAsync()
        {
            await action(viewModel);
            if (next is null || list.Files.Any(file => picked.Contains(file.Path)) || list.FindFile(next) is not { } node)
            {
                return;
            }

            tree.SelectedItems.Clear();
            tree.SelectedItem = node;
            tree.ScrollIntoView(node);

            // Focus the row itself (not just the list), so the next Enter / H / Del acts on it right away.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var row = tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item => ReferenceEquals(item.DataContext, node));
                if (row is not null)
                {
                    row.Focus();
                }
                else
                {
                    tree.Focus();
                }
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void Run(Func<ChangesViewModel, Task> action)
    {
        if (ViewModel is { } viewModel)
        {
            _ = action(viewModel);
        }
    }

    private void WithFirst(TreeView tree, Action<ChangesViewModel, FileTreeNodeViewModel> action)
    {
        if (ViewModel is { } viewModel && Selection(tree).FirstOrDefault() is { } node)
        {
            action(viewModel, node);
        }
    }
}
