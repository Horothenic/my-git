using CommunityToolkit.Mvvm.ComponentModel;

namespace MyGit.App.ViewModels;

/// <summary>
/// The "working…" overlay: while a rebase runs (plain, interactive, restack, stack sync, continue, skip, abort) the
/// window takes no clicks or keys, so nothing else starts git on the same files halfway through. It can't be cancelled
/// (stopping git midway would leave a half-done rebase); after a while it says it's still going.
/// </summary>
public sealed partial class MainWindowViewModel
{
    // When the overlay starts saying "still working".
    private static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(30);

    private CancellationTokenSource? _slowTimer;

    /// <summary>True while a rebase (or a restack or stack sync) runs: the overlay covers the window. Pushes don't block it.</summary>
    public bool IsBlocked => Operation.IsBusy || Stacks.BlocksWindow;

    public string BlockedTitle => Operation.IsBusy
        ? (Operation.ProgressTitle.Length > 0 ? Operation.ProgressTitle : "Rebasing…")
        : Stacks.BlockedTitle;

    /// <summary>Shown under the title: what's going on, then (after a while) that it's still going.</summary>
    [ObservableProperty]
    public partial string BlockedDetail { get; set; } = string.Empty;

    // A stack update also pushes and updates pull requests, so it doesn't claim to be replaying commits.
    private const string BlockedNormally = "This takes a moment.";

    private const string BlockedSlowly = "Still working… big repositories can take a while. Please don't close My Git until it's done.";

    private void WatchBusy()
    {
        Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Operation.IsBusy))
            {
                OnBusyChanged();
            }
        };
        Stacks.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Stacks.BlocksWindow) or nameof(Stacks.BlockedTitle))
            {
                OnBusyChanged();
            }
        };
    }

    private void OnBusyChanged()
    {
        OnPropertyChanged(nameof(IsBlocked));
        OnPropertyChanged(nameof(BlockedTitle));

        _slowTimer?.Cancel();
        _slowTimer = null;
        if (!IsBlocked)
        {
            return;
        }

        BlockedDetail = BlockedNormally;
        var timer = _slowTimer = new CancellationTokenSource();
        _ = SayStillWorkingAsync(timer.Token);
    }

    private async Task SayStillWorkingAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SlowAfter, token);
            BlockedDetail = BlockedSlowly;
        }
        catch (TaskCanceledException)
        {
            // Finished before it got slow.
        }
    }
}
