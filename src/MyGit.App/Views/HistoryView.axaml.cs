using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MyGit.App.ViewModels.History;
using MyGit.Core.Changes;

namespace MyGit.App.Views;

/// <summary>
/// The History tab's list: right-click menu actions on the clicked commit, and loading more
/// commits as you scroll toward the end.
/// </summary>
public sealed partial class HistoryView : UserControl
{
    private CommitRowViewModel? _menuCommit;

    public HistoryView()
    {
        InitializeComponent();

        // Right-click selects the row under the pointer first, so the menu acts on what you clicked.
        CommitList.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);

        CommitMenu.Opening += (_, _) =>
        {
            _menuCommit = ViewModel?.SelectedCommit;
            var hasTag = _menuCommit?.HasTag == true;
            BranchFromTagItem.IsVisible = hasTag;
            BranchFromTagItem.Header = hasTag ? $"Create branch from tag {_menuCommit!.FirstTag}…" : "Create branch from tag…";

            var branch = ViewModel?.CurrentBranch;
            CherryPickItem.Header = branch is null ? "Cherry-pick onto the current commit" : $"Cherry-pick onto {branch}";
            ResetItem.Header = branch is null ? "Reset to here… (switch to a branch first)" : $"Reset {branch} to here…";
            ResetItem.IsEnabled = branch is not null;
            RebaseItem.Header = branch is null ? "Rebase onto here… (switch to a branch first)" : $"Rebase {branch} onto here…";
            RebaseItem.IsEnabled = branch is not null;
            InteractiveRebaseItem.Header = branch is null ? "Interactive rebase from here… (switch to a branch first)" : "Interactive rebase from here…";
            InteractiveRebaseItem.IsEnabled = branch is not null;
        };

        CreateBranchItem.Click += (_, _) => WithCommit((vm, commit) => vm.CreateBranchAsync(commit, fromTag: false));
        BranchFromTagItem.Click += (_, _) => WithCommit((vm, commit) => vm.CreateBranchAsync(commit, fromTag: true));
        CreateTagItem.Click += (_, _) => WithCommit((vm, commit) => vm.CreateTagAsync(commit));
        CherryPickItem.Click += (_, _) => WithCommit((vm, commit) => vm.CherryPickAsync(commit));
        CherryPickOntoItem.Click += (_, _) => WithCommit((vm, commit) => vm.CherryPickOntoAsync(commit));
        RevertItem.Click += (_, _) => WithCommit((vm, commit) => vm.RevertAsync(commit));
        ResetItem.Click += (_, _) => WithCommit((vm, commit) => vm.ResetAsync(commit));
        RebaseItem.Click += (_, _) => WithCommit((vm, commit) => vm.RebaseOntoAsync(commit));
        InteractiveRebaseItem.Click += (_, _) => WithCommit((vm, commit) => vm.RebaseInteractivelyFromAsync(commit));
        CheckoutItem.Click += (_, _) => WithCommit((vm, commit) => vm.CheckoutAsync(commit));
        CopyShaItem.Click += (_, _) => WithCommit((vm, commit) => vm.CopyShaAsync(commit));
        CopyMessageItem.Click += (_, _) => WithCommit((vm, commit) => vm.CopyMessageAsync(commit));

        // A file of the commit: right-click selects it first, too.
        FileList.AddHandler(PointerPressedEvent, OnFilePressed, RoutingStrategies.Tunnel);
        FileHistoryItem.Click += (_, _) =>
        {
            if (ViewModel is { SelectedFile: { } file } viewModel)
            {
                _ = viewModel.ShowFileHistoryAsync(file.Path);
            }
        };

        FileBlameItem.Click += (_, _) =>
        {
            if (ViewModel is { SelectedFile: { } file, Details: { } details } viewModel)
            {
                // A deleted file isn't in this commit any more: its lines are the ones from the commit before.
                var sha = file.Kind == ChangeKind.Deleted && details.Parents.Count > 0 ? details.Parents[0] : details.Sha;
                _ = viewModel.ShowBlameAsync(file.Path, sha);
            }
        };

        // Load the next page when the last rows come into view.
        CommitList.ContainerPrepared += (_, e) =>
        {
            if (ViewModel is { } viewModel && e.Index >= viewModel.Commits.Count - 30)
            {
                _ = viewModel.LoadMoreAsync();
            }
        };
    }

    private HistoryViewModel? ViewModel => DataContext as HistoryViewModel;

    private static readonly TimeSpan ScrollTime = TimeSpan.FromMilliseconds(380);

    // Bumped by every jump: a newer click takes over the scroll.
    private int _scrollGeneration;

    // A branch in the column (not its pin button): select its last commit and glide the list to it.
    private async void OnBranchTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<Button>(includeSelf: true) is not null
            || sender is not Control { DataContext: HistoryBranchItemViewModel branch }
            || ViewModel is not { } viewModel)
        {
            return;
        }

        if (await viewModel.JumpToBranchAsync(branch.Name) is not { } row)
        {
            return;
        }

        // Select without the list's own instant jump; the glide below brings it into view.
        CommitList.AutoScrollToSelectedItem = false;
        viewModel.SelectedCommit = row;
        try
        {
            await GlideToAsync(viewModel.Commits.IndexOf(row));
        }
        finally
        {
            CommitList.AutoScrollToSelectedItem = true;
        }
    }

    // Scrolls so the row sits in the middle, easing out. From far away it jumps to a few screens short first,
    // so the glide stays short and readable.
    private async Task GlideToAsync(int index)
    {
        if (index < 0 || CommitList.Scroll is not ScrollViewer scroll)
        {
            return;
        }

        var generation = ++_scrollGeneration;
        CommitList.UpdateLayout();
        var rowHeight = CommitList.GetRealizedContainers().FirstOrDefault()?.Bounds.Height is > 0 and var height ? height : 26;
        var viewport = scroll.Viewport.Height;
        var target = Math.Clamp(index * rowHeight - (viewport - rowHeight) / 2, 0, Math.Max(0, scroll.Extent.Height - viewport));

        var start = scroll.Offset.Y;
        if (Math.Abs(target - start) > viewport * 3)
        {
            start = target - Math.Sign(target - start) * viewport * 3;
        }

        var clock = Stopwatch.StartNew();
        while (generation == _scrollGeneration)
        {
            var t = Math.Min(1, clock.Elapsed / ScrollTime);
            var eased = 1 - Math.Pow(1 - t, 3);
            scroll.Offset = new Vector(scroll.Offset.X, start + (target - start) * eased);
            if (t >= 1)
            {
                break;
            }

            await Task.Delay(15);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(CommitList).Properties.IsRightButtonPressed || ViewModel is not { } viewModel)
        {
            return;
        }

        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is CommitRowViewModel row)
        {
            viewModel.SelectedCommit = row;
        }
    }

    private void OnFilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(FileList).Properties.IsRightButtonPressed && ViewModel is { } viewModel
            && (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FileChange file)
        {
            viewModel.SelectedFile = file;
        }
    }

    private void WithCommit(Func<HistoryViewModel, CommitRowViewModel, Task> action)
    {
        if (ViewModel is { } viewModel && _menuCommit is { } commit)
        {
            _ = action(viewModel, commit);
        }
    }
}
