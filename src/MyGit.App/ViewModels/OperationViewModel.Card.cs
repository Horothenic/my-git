using CommunityToolkit.Mvvm.ComponentModel;
using MyGit.App.ViewModels.Rebase;
using MyGit.Core.Git;
using MyGit.Core.Operations;

namespace MyGit.App.ViewModels;

/// <summary>A commit on the rebase card while it runs: done (✓), being replayed now, or still waiting.</summary>
public sealed record ProgressRowViewModel(string ShortSha, string Subject, bool IsDone, bool IsCurrent)
{
    public bool IsWaiting => !IsDone && !IsCurrent;
}

/// <summary>
/// The rebase card, in the window like the branch and repository popups: the interactive rebase plan, then the
/// progress while it runs (each commit ticks off as git takes it). When it stops, the Changes tab shows the stop.
/// </summary>
public sealed partial class OperationViewModel
{
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(400);

    /// <summary>The interactive rebase being planned (the popup is open), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlanning))]
    public partial InteractiveRebaseViewModel? Planner { get; set; }

    public bool IsPlanning => Planner is not null;

    /// <summary>While it runs: what it is, e.g. "Rebasing feature onto main".</summary>
    [ObservableProperty]
    public partial string ProgressTitle { get; set; } = string.Empty;

    /// <summary>While it runs: "commit 2 of 3" (empty until git has started on one).</summary>
    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    /// <summary>How far it got, 0 to 100.</summary>
    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    /// <summary>False while there's nothing to count (continue, abort, a cherry-pick): the bar just moves.</summary>
    [ObservableProperty]
    public partial bool IsProgressKnown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProgressRows))]
    public partial IReadOnlyList<ProgressRowViewModel> ProgressRows { get; set; } = [];

    public bool HasProgressRows => ProgressRows.Count > 0;

    // Opens the plan in the window and waits for Start or Cancel.
    private async Task<bool> PlanAsync(InteractiveRebaseViewModel planner)
    {
        var finished = new TaskCompletionSource();
        void Finish() => finished.TrySetResult();

        planner.Finished += Finish;
        Planner = planner;
        await finished.Task;
        planner.Finished -= Finish;
        Planner = null;
        return planner.Started;
    }

    // Runs a rebase step under the card. With commits, the card lists them and ticks them off as git takes them.
    private async Task RunAsync(Func<Task> action, string title, IReadOnlyList<RebaseCommit>? commits = null)
    {
        ProgressTitle = title;
        ProgressText = string.Empty;
        ProgressValue = 0;
        IsProgressKnown = commits is { Count: > 0 };
        ProgressRows = commits?.Select(commit => new ProgressRowViewModel(commit.ShortSha, commit.Subject, false, false)).ToList() ?? [];

        using var stop = new CancellationTokenSource();
        var watch = commits is { Count: > 0 } && _repositoryPath is { } repository
            ? WatchProgressAsync(repository, commits, stop.Token)
            : Task.CompletedTask;
        try
        {
            await RunAsync(action);
        }
        finally
        {
            await stop.CancelAsync();
            await watch;
            ProgressRows = [];
            ProgressText = string.Empty;
        }
    }

    // Reads git's "done" list every so often: the last commit in it is the one being replayed, the rest are done.
    private async Task WatchProgressAsync(string repository, IReadOnlyList<RebaseCommit> commits, CancellationToken token)
    {
        try
        {
            var side = await _side.GetSideFolderAsync(repository, token);
            while (true)
            {
                await Task.Delay(ProgressEvery, token);
                var folder = Directory.Exists(side) ? side : repository;
                var done = await _operations.GetRebaseDoneAsync(folder, token);
                if (done.Count == 0)
                {
                    continue;
                }

                bool Taken(RebaseCommit commit) => done.Any(sha => commit.Sha.StartsWith(sha, StringComparison.OrdinalIgnoreCase));
                var now = commits.ToList().FindLastIndex(commit => commit.Sha.StartsWith(done[^1], StringComparison.OrdinalIgnoreCase));
                ProgressRows = commits.Select((commit, index) => new ProgressRowViewModel(
                    commit.ShortSha, commit.Subject, IsDone: Taken(commit) && index != now, IsCurrent: index == now)).ToList();

                var finished = ProgressRows.Count(row => row.IsDone);
                ProgressValue = 100.0 * finished / commits.Count;
                ProgressText = now >= 0 ? $"commit {now + 1} of {commits.Count}" : string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            // It finished (or stopped): the card goes.
        }
        catch (Exception exception) when (exception is GitCommandException or IOException)
        {
            // Only the progress: the rebase itself reports how it went.
        }
    }
}
