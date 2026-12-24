using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.App.ViewModels.Rebase;
using MyGit.Core.Git;
using MyGit.Core.Operations;

namespace MyGit.App.ViewModels;

/// <summary>
/// The panel shown (in the Changes tab) while a rebase, merge, cherry-pick or revert is stopped
/// (Continue / Skip / Abort), and starting a rebase.
/// </summary>
public sealed partial class OperationViewModel : ObservableObject
{
    private readonly OperationService _operations;
    private readonly RebaseService _rebase;
    private readonly SideRebaseService _side;
    private readonly IDialogService _dialogs;
    private string? _repositoryPath;

    public OperationViewModel(OperationService operations, RebaseService rebase, SideRebaseService side, IDialogService dialogs)
    {
        _operations = operations;
        _rebase = rebase;
        _side = side;
        _dialogs = dialogs;
    }

    /// <summary>Raised with an error or explanation for the message bar.</summary>
    public event Action<string>? MessageRaised;

    /// <summary>Raised with a short success note.</summary>
    public event Action<Notice>? NoticeRaised;

    /// <summary>Whether "stash my changes" starts ticked (from Settings).</summary>
    public Func<bool> AutoStashByDefault { get; set; } = () => true;

    /// <summary>Raised when a stopped operation ends: true when it was aborted, false when it finished.</summary>
    public event Action<bool>? Ended;

    /// <summary>Raised after the operation moved on, so the window refreshes.</summary>
    public event Func<Task>? RepositoryChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(Title), nameof(Details), nameof(CanSkip))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand), nameof(SkipCommand), nameof(AbortCommand))]
    public partial OperationState State { get; set; } = OperationState.Idle;

    /// <summary>An interactive rebase running aside (in a side folder), or null. Its conflicts are resolved there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(Title), nameof(Details), nameof(CanSkip), nameof(CanContinue), nameof(OperationPath))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand), nameof(SkipCommand), nameof(AbortCommand))]
    public partial SideRebase? Side { get; set; }

    /// <summary>Where the stopped operation's files are: the side folder for a rebase running aside, else the repository.</summary>
    public string? OperationPath => Side?.SidePath ?? _repositoryPath;

    /// <summary>The side rebase is done, but uncommitted changes in the project clash with it, so the branch hasn't moved.</summary>
    private bool IsSideWaiting => Side is not null && !State.IsActive;

    /// <summary>How many files still have conflicts (set by the window from the Changes tab).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details), nameof(CanContinue))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial int ConflictCount { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand), nameof(SkipCommand), nameof(AbortCommand))]
    public partial bool IsBusy { get; set; }

    public bool IsActive => State.IsActive || Side is not null;

    public bool CanSkip => State.CanSkip && !IsSideWaiting;

    public bool CanContinue => IsActive && ConflictCount == 0 && !IsBusy;

    public string Title => Side is { } side
        ? side.IsCherryPick ? $"Cherry-picking onto {side.Branch}"
        : IsSideWaiting ? $"The rebase of {side.Branch} is done, but not applied yet" : $"Rebasing {side.Branch} onto {State.Onto ?? "another branch"}"
        : State.Kind switch
    {
        OperationKind.Rebase => $"Rebasing {State.Branch ?? "your branch"} onto {State.Onto ?? "another branch"}",
        OperationKind.Merge => "Merging",
        OperationKind.CherryPick => "Cherry-picking",
        OperationKind.Revert => "Reverting",
        _ => string.Empty,
    };

    /// <summary>Under the title: how far it got and what's left, as a sentence.</summary>
    public string Details => DetailsText is { Length: > 0 } text ? char.ToUpperInvariant(text[0]) + text[1..] : string.Empty;

    private string DetailsText
    {
        get
        {
            var parts = new List<string>();

            if (IsSideWaiting)
            {
                return "your uncommitted changes touch files the new commits change: stash or discard them, then press Continue";
            }

            if (State.IsEditStop)
            {
                var subject = State.CurrentCommit is { Length: > 0 } stoppedAt ? $"“{stoppedAt}”" : "this commit";
                return $"stopped at {subject} so you can change it: stage changes to add them to it, then Continue";
            }

            if (State.Kind == OperationKind.Rebase && State.TotalSteps > 0)
            {
                parts.Add($"commit {State.Step} of {State.TotalSteps}");
            }

            if (State.CurrentCommit is { Length: > 0 } commit)
            {
                parts.Add($"“{commit}”");
            }

            parts.Add(ConflictCount switch
            {
                0 => "conflicts resolved, ready to continue",
                1 => "1 conflict left",
                _ => $"{ConflictCount} conflicts left",
            });

            return string.Join(" · ", parts);
        }
    }

    public async Task RefreshAsync(string? repositoryPath)
    {
        _repositoryPath = repositoryPath;

        try
        {
            Side = repositoryPath is null ? null : await _side.GetPendingAsync(repositoryPath);
            State = repositoryPath is null ? OperationState.Idle : await _operations.GetStateAsync(Side?.SidePath ?? repositoryPath);
        }
        catch (GitCommandException)
        {
            Side = null;
            State = OperationState.Idle;
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(CanSkip));
    }

    /// <summary>
    /// Rebase the current branch onto <paramref name="onto"/> (a branch name or commit id), after confirming.
    /// </summary>
    public async Task StartRebaseAsync(string branch, string onto, string ontoLabel)
    {
        if (_repositoryPath is not { } repository || IsActive)
        {
            return;
        }

        if (await _rebase.ContainsAsync(repository, onto))
        {
            NoticeRaised?.Invoke(new Notice("Nothing to rebase", $"{branch} already contains {ontoLabel}"));
            return;
        }

        var commits = await _rebase.CountCommitsToReplayAsync(repository, onto);
        var what = commits switch { 0 => "your branch (nothing new to replay)", 1 => "your 1 commit", _ => $"your {commits} commits" };

        // Like an interactive rebase that keeps every commit: it runs aside (your files, Unity and uncommitted changes
        // aren't touched until it's done; nothing to stash), with the same overlay, conflicts and messages.
        if (commits > 0 && await _side.GetCurrentBranchAsync(repository) is { } current)
        {
            if (!await _dialogs.ConfirmAsync(
                    $"Rebase {branch} onto {ontoLabel}?",
                    $"Replays {what} on top of {ontoLabel}. Their ids change, so if {branch} is already pushed, the next push has to be a force push. " +
                    "It runs aside: your files and uncommitted changes aren't touched until it's done, and Abort puts everything back.",
                    "Rebase"))
            {
                return;
            }

            var toReplay = await _rebase.GetCommitsToRebaseAsync(repository, onto);
            var plan = toReplay.Select(commit => new RebaseStep(commit, RebaseAction.Pick)).ToList();
            await RunAsync(
                async () => ReportSide(await _side.RebaseAsync(repository, current, onto, plan), current, new Notice("Rebased", $"{branch} onto {ontoLabel}")),
                $"Rebasing {branch} onto {ontoLabel}",
                toReplay);
            return;
        }

        var (confirmed, autoStash) = await _dialogs.ConfirmWithOptionAsync(
            $"Rebase {branch} onto {ontoLabel}?",
            $"Replays {what} on top of {ontoLabel}. Their ids change, so if {branch} is already pushed, the next push has to be a force push. " +
            "If something goes wrong, Abort puts everything back.",
            "Rebase",
            "Stash my uncommitted changes (new files too) and bring them back after",
            optionDefault: AutoStashByDefault(),
            dangerous: false);

        if (!confirmed)
        {
            return;
        }

        await RunAsync(async () =>
        {
            switch (await _rebase.RebaseAsync(repository, onto, autoStash))
            {
                case RebaseOutcome.Done:
                    NoticeRaised?.Invoke(new Notice("Rebased", $"{branch} onto {ontoLabel}"));
                    break;
                case RebaseOutcome.UpToDate:
                    NoticeRaised?.Invoke(new Notice("Nothing to rebase", $"{branch} already contains {ontoLabel}"));
                    break;
                case RebaseOutcome.Conflict:
                    MessageRaised?.Invoke("The rebase stopped on a conflict. Resolve the files under Conflicts in the Changes tab, then press Continue.");
                    break;
            }
        }, $"Rebasing {branch} onto {ontoLabel}", await _rebase.GetCommitsToRebaseAsync(repository, onto));
    }

    /// <summary>Interactive rebase of the current branch onto another branch (its commits that aren't on it).</summary>
    public Task StartInteractiveRebaseAsync(string branch, string onto) => InteractiveRebaseAsync(branch, onto, $"{branch} onto {onto}");

    /// <summary>Interactive rebase of the current branch from <paramref name="commit"/> (that commit and the ones after it).</summary>
    public async Task StartInteractiveRebaseFromAsync(string branch, string commit, string commitLabel)
    {
        if (_repositoryPath is not { } repository || IsActive)
        {
            return;
        }

        string? upstream;
        try
        {
            upstream = await _rebase.GetUpstreamForAsync(repository, commit);
        }
        catch (InvalidOperationException exception)
        {
            MessageRaised?.Invoke(exception.Message);
            return;
        }

        await InteractiveRebaseAsync(branch, upstream, $"{branch} from {commitLabel}");
    }

    private async Task InteractiveRebaseAsync(string branch, string? upstream, string description)
    {
        if (_repositoryPath is not { } repository || IsActive)
        {
            return;
        }

        IReadOnlyList<RebaseCommit> commits;
        bool flattensMerges;
        try
        {
            commits = await _rebase.GetCommitsToRebaseAsync(repository, upstream);
            flattensMerges = await _rebase.HasMergesToFlattenAsync(repository, upstream);
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke($"Couldn't start the rebase: {exception.Result.StandardError.Trim()}");
            return;
        }

        if (commits.Count == 0)
        {
            NoticeRaised?.Invoke(new Notice("Nothing to rebase", $"{branch} has no commits of its own there"));
            return;
        }

        var window = new InteractiveRebaseViewModel(description, commits, flattensMerges) { AutoStash = AutoStashByDefault() };
        if (!await PlanAsync(window))
        {
            return;
        }

        // Without an edit step it runs aside: the project folder (and Unity, with its locked files) is left alone, and
        // uncommitted changes stay where they are. An edit step stops in the project folder, where you change the commit.
        // Keeping every commit still means something when the base moves (onto a branch that went ahead, like a
        // normal rebase); only when your branch already sits on it ("from here" in History) is there nothing to do.
        var plan = window.Plan;
        if (ChangesNothing(plan, commits) && (upstream is null || await _rebase.ContainsAsync(repository, upstream)))
        {
            NoticeRaised?.Invoke(new Notice("Nothing to change", "Every commit is kept as it is, in the same order"));
            return;
        }

        // The card lists the commits that are replayed (dropped ones aren't), in the new order.
        var replayed = plan.Where(step => step.Action != RebaseAction.Drop).Select(step => step.Commit).ToList();
        if (!plan.Any(step => step.Action == RebaseAction.Edit) && await _side.GetCurrentBranchAsync(repository) is { } current)
        {
            await RunAsync(async () => ReportSide(await _side.RebaseAsync(repository, current, upstream, plan), current), $"Rebasing {description}", replayed);
            return;
        }

        await RunAsync(async () => Report(await _rebase.RebaseInteractiveAsync(repository, upstream, plan, window.AutoStash), branch), $"Rebasing {description}", replayed);
    }

    /// <summary>Raised after a commit was cherry-picked onto another branch: (branch, commit subject). The window offers "Switch to it".</summary>
    public event Action<string, string>? CherryPickedOnto;

    /// <summary>
    /// "Cherry-pick onto another branch…": pick one of your local branches, then copy the commit onto it in the side
    /// folder (you stay where you are, files untouched). A conflict stops there, like a rebase running aside.
    /// </summary>
    public async Task StartCherryPickOntoAsync(string commit, string subject, IReadOnlyList<MyGit.Core.Branches.LocalBranch> branches)
    {
        if (_repositoryPath is not { } repository || IsActive)
        {
            return;
        }

        var containing = await _side.GetBranchesContainingAsync(repository, commit);
        var elsewhere = await _side.GetBranchesInOtherFoldersAsync(repository);
        var choices = branches
            .Where(branch => !branch.IsCurrent)
            .Select(branch => containing.Contains(branch.Name) ? new BranchChoice(branch.Name, "already has this commit", false)
                : elsewhere.Contains(branch.Name) ? new BranchChoice(branch.Name, "open in another folder", false)
                : new BranchChoice(branch.Name, string.Join(" · ", new[] { branch.LastCommit, branch.LastCommitWhen }.Where(part => part.Length > 0)), true))
            .OrderBy(choice => !choice.CanPick)
            .ToList();

        if (choices.Count == 0)
        {
            MessageRaised?.Invoke($"You have no other local branch to cherry-pick onto. Check out a branch first ({Hotkeys.Show("Ctrl+B")}).");
            return;
        }

        var picker = new PickBranchViewModel(
            $"Cherry-pick “{subject}”",
            "Onto one of your branches. You stay where you are and your files aren't touched.",
            "Cherry-pick",
            choices);
        if (await _dialogs.PickBranchAsync(picker) is not { } target)
        {
            return;
        }

        await RunAsync(async () =>
        {
            switch (await _side.CherryPickAsync(repository, commit, target))
            {
                case SideCherryPickOutcome.Done:
                    CherryPickedOnto?.Invoke(target, subject);
                    break;
                case SideCherryPickOutcome.AlreadyThere:
                    NoticeRaised?.Invoke(new Notice("Nothing to cherry-pick", $"{target} already has those changes"));
                    break;
                case SideCherryPickOutcome.Conflict:
                    MessageRaised?.Invoke($"The cherry-pick onto {target} stopped on a conflict. Resolve the files under Conflicts in the Changes tab, then press Continue.");
                    break;
            }
        }, $"Cherry-picking onto {target}");
    }

    private void ReportSide(SideRebaseOutcome outcome, string branch, Notice? done = null)
    {
        switch (outcome)
        {
            case SideRebaseOutcome.Done:
                NoticeRaised?.Invoke(done ?? new Notice("Rebased", branch));
                break;
            case SideRebaseOutcome.Conflict:
                MessageRaised?.Invoke("The rebase stopped on a conflict. Resolve the files under Conflicts in the Changes tab, then press Continue.");
                break;
            case SideRebaseOutcome.LocalChangesClash:
                MessageRaised?.Invoke(
                    $"Rebased, but your uncommitted changes touch files the new commits change, so {branch} hasn't moved yet. " +
                    $"Stash or discard those changes, then press Continue (or Abort to keep {branch} as it was).");
                break;
            case SideRebaseOutcome.BranchMoved:
                Ended?.Invoke(true);
                MessageRaised?.Invoke($"{branch} got new commits while the rebase ran, so it was left as it was. Nothing changed.");
                break;
        }
    }

    // A plain rebase rewrites files in the project folder; an interactive one (without edit steps) doesn't.
    private const string RebaseLockedFileHint =
        "A program (Unity, an IDE) may be holding one of the files: close it and try again. " +
        "Interactive rebase works with Unity open (it runs aside).";

    // Every commit kept, in its order, with its message: running it would change nothing.
    private static bool ChangesNothing(IReadOnlyList<RebaseStep> plan, IReadOnlyList<RebaseCommit> commits) =>
        plan.All(step => step.Action == RebaseAction.Pick) && plan.Select(step => step.Commit.Sha).SequenceEqual(commits.Select(commit => commit.Sha));

    private void Report(RebaseOutcome outcome, string branch)
    {
        switch (outcome)
        {
            case RebaseOutcome.Done:
            case RebaseOutcome.UpToDate:
                NoticeRaised?.Invoke(new Notice("Rebased", branch));
                break;
            case RebaseOutcome.Stopped:
                break; // the status bar says it stopped to change the commit, and what to do
            case RebaseOutcome.Conflict:
                MessageRaised?.Invoke("The rebase stopped on a conflict. Resolve the files under Conflicts in the Changes tab, then press Continue.");
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task ContinueAsync() => StepAsync((path, kind) => _operations.ContinueAsync(path, kind));

    [RelayCommand(CanExecute = nameof(CanSkipNow))]
    private async Task SkipAsync()
    {
        var commit = State.CurrentCommit is { } subject ? $"“{subject}”" : "this commit";
        if (await _dialogs.ConfirmAsync($"Skip {commit}?", "Its changes are dropped from the result. The rest carries on.", "Skip commit"))
        {
            await StepAsync((path, kind) => _operations.SkipAsync(path, kind));
        }
    }

    [RelayCommand(CanExecute = nameof(CanAbortNow))]
    private async Task AbortAsync()
    {
        if (_repositoryPath is not { } repository ||
            !await _dialogs.ConfirmAsync($"Abort {Title.ToLowerInvariant()}?", "Everything goes back to how it was before it started.", "Abort"))
        {
            return;
        }

        var kind = State.Kind;
        var side = Side;
        await RunAsync(async () =>
        {
            if (side is not null)
            {
                // The project folder and the branch were never touched: removing the side folder is the whole abort.
                await _side.AbortAsync(repository);
                Ended?.Invoke(true);
                NoticeRaised?.Invoke(new Notice("Aborted", $"{side.Branch} is as it was"));
                return;
            }

            await _operations.AbortAsync(repository, kind);
            await RestoreStashAsync(repository);
            Ended?.Invoke(true);
            NoticeRaised?.Invoke(new Notice("Aborted", "Everything is back to how it was"));
        }, "Aborting: putting everything back");
    }

    private bool CanSkipNow() => State.IsActive && CanSkip && !IsBusy;

    private bool CanAbortNow() => IsActive && !IsBusy;

    private async Task StepAsync(Func<string, OperationKind, Task<ContinueOutcome>> step)
    {
        if (_repositoryPath is not { } repository || OperationPath is not { } path)
        {
            return;
        }

        var kind = State.Kind;
        var side = Side;
        var running = State.IsActive;
        var title = Title; // e.g. "Rebasing feature onto main": the card says what goes on
        await RunAsync(async () =>
        {
            if (running && await step(path, kind) == ContinueOutcome.StoppedAgain)
            {
                // An edit stop is explained by the status bar itself; a conflict needs a pointer to the files.
                if (!(await _operations.GetStateAsync(path)).IsEditStop)
                {
                    MessageRaised?.Invoke("Stopped on another conflict. Resolve the files under Conflicts, then press Continue.");
                }

                return;
            }

            if (side is not null)
            {
                // Done aside: now move the branch and update the changed files in the project folder.
                var outcome = await _side.FinishAsync(repository);
                if (outcome != SideRebaseOutcome.Done)
                {
                    ReportSide(outcome, side.Branch);
                    return;
                }

                Ended?.Invoke(false);
                if (side.IsCherryPick)
                {
                    CherryPickedOnto?.Invoke(side.Branch, State.CurrentCommit ?? "the commit");
                }
                else
                {
                    NoticeRaised?.Invoke(new Notice("Rebased", side.Branch));
                }

                return;
            }

            await RestoreStashAsync(repository);
            Ended?.Invoke(false);
            NoticeRaised?.Invoke(kind == OperationKind.Rebase
                ? new Notice("Rebase finished", "Every commit is in place")
                : new Notice("Done", "The operation finished"));
        }, title);
    }

    // A clash leaves the clashing files as conflicts, and the window says so (with "Show conflicts").
    private Task RestoreStashAsync(string repository) => _rebase.RestorePendingStashAsync(repository);

    private async Task RunAsync(Func<Task> action)
    {
        IsBusy = true;

        try
        {
            await action();
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke(GitErrorText.Describe(exception, RebaseLockedFileHint));
        }
        finally
        {
            IsBusy = false;
        }

        if (RepositoryChanged is { } handler)
        {
            await handler();
        }
    }
}
