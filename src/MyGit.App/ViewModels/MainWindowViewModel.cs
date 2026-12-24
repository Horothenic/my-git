using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.App.ViewModels.Changes;
using MyGit.Core.Git;
using MyGit.Core.Repositories;
using MyGit.Core.Settings;

namespace MyGit.App.ViewModels;

/// <summary>
/// The main window: toolbar state, the open repository and messages for the user.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly RepositoryService _repositoryService;
    private readonly AppSettingsStore _settingsStore;
    private readonly ThemeService _themeService;
    private readonly IDialogService _dialogs;

    // The branch the Branch dropdown's list was loaded on (reloaded ahead after a switch).
    private string? _branchesLoadedFor;

    // When a refresh last asked GitHub about pull requests. A refresh (F5, coming back to the window, files changing)
    // asks again once this is old, so a PR merged in the browser shows as merged without a Fetch.
    private DateTime _askedGitHubAt = DateTime.MinValue;
    private static readonly TimeSpan AskGitHubEvery = TimeSpan.FromSeconds(20);

    // Switch to the Changes tab once per stop, so you can still look elsewhere while resolving.
    private bool _conflictsShown;

    public MainWindowViewModel(
        RepositoryStore repositoryStore,
        RepositoryService repositoryService,
        AppSettingsStore settingsStore,
        ThemeService themeService,
        IFolderPicker folderPicker,
        IDialogService dialogs,
        AccountViewModel account,
        ChangesViewModel changes,
        SyncViewModel sync,
        History.HistoryViewModel history,
        BranchesViewModel branches,
        UndoViewModel undo,
        OperationViewModel operation,
        PullRequests.PullRequestsViewModel pullRequests,
        Func<PullRequests.PullRequestsViewModel, BranchesViewModel, Stacks.StacksViewModel> createStacks)
    {
        _repositoryService = repositoryService;
        _settingsStore = settingsStore;
        _themeService = themeService;
        _dialogs = dialogs;
        Account = account;
        Changes = changes;
        Sync = sync;
        History = history;
        Branches = branches;
        Undo = undo;
        Operation = operation;
        Changes.StoppedOperation = operation; // the Changes tab shows a stop, with Abort, Skip, Continue
        PullRequests = pullRequests;
        PullRequests.EnsurePushed = Sync.EnsurePushedAsync;
        Notifications = new NotificationsViewModel(text => CopyText?.Invoke(text) ?? Task.CompletedTask);
        Branches.CopyText = text => CopyText?.Invoke(text) ?? Task.CompletedTask;
        Sync.NoticeRaised += ShowNotice;
        PullRequests.PullRequestsChanged += Branches.ApplyPullRequests;
        Branches.SwitchShowing += ShowBranch;
        PullRequests.NoticeRaised += Sync.ShowNotice;
        PullRequests.MessageRaised += ShowMessage;
        Stacks = createStacks(pullRequests, branches);
        Stacks.BranchShowing += ShowBranch;
        // GitHub answered (in the background): the Stacks cards show the new PR badges.
        PullRequests.PullRequestsChanged += changed =>
        {
            if (CurrentRepository is { } repository)
            {
                _ = Stacks.RefreshAsync(repository.Path, Changes.BranchName.Length > 0 ? Changes.BranchName : null, Operation.IsActive);
            }
        };
        WatchActivity(); // after Stacks exists: it follows Stacks' busy flag too
        Stacks.MessageRaised += ShowMessage;
        Stacks.NoticeRaised += Sync.ShowNotice;
        Stacks.PullRequestsCreated += (toast, open) => Notifications.ShowPullRequests(toast, [open]);
        Stacks.RepositoryChanged += RefreshAsync;
        Stacks.Pushed += () => PullRequests.RefreshAsync(CurrentRepository?.Path, PullRequests.Branch, askGitHub: true);
        Branches.StackOnTopRequested += () => Stacks.StackOnTopAsync();
        Operation.Ended += Stacks.OnOperationEnded;
        // "Stopped on a conflict…" no longer applies once it's over.
        Operation.Ended += _ => Notifications.CloseWhere(toast => toast.Title.Contains("conflict", StringComparison.OrdinalIgnoreCase));
        Sync.RemoteUpdated += () => CurrentRepository is { } open
            ? RefreshPullRequestsAsync(open.Path, Changes.BranchName.Length > 0 ? Changes.BranchName : null, askGitHub: true)
            : Task.CompletedTask;
        Operation.MessageRaised += ShowMessage;
        Operation.NoticeRaised += Sync.ShowNotice;
        Operation.RepositoryChanged += RefreshAsync;
        WatchBusy();
        Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Operation.IsActive))
            {
                OnPropertyChanged(nameof(IsStoppedPillVisible));
                OnPropertyChanged(nameof(StoppedPillText));
            }

            // A rebase (from anywhere: Stacks, History, a branch) stopped on conflicts: show where to resolve them.
            if (e.PropertyName == nameof(Operation.ConflictCount) && Operation.IsActive && Operation.ConflictCount > 0 && !_conflictsShown)
            {
                _conflictsShown = true;
                SelectedTabIndex = 0;
                Changes.SelectedConflict ??= Changes.ConflictFiles.FirstOrDefault();
            }

            if (e.PropertyName == nameof(Operation.IsActive) && !Operation.IsActive)
            {
                _conflictsShown = false;
            }
        };
        Branches.RebaseRequested += (onto, label) => Operation.StartRebaseAsync(BranchName, onto, label);
        History.RebaseRequested += (onto, label) => Operation.StartRebaseAsync(BranchName, onto, label);
        Branches.InteractiveRebaseRequested += onto => Operation.StartInteractiveRebaseAsync(BranchName, onto);
        History.InteractiveRebaseRequested += (commit, label) => Operation.StartInteractiveRebaseFromAsync(BranchName, commit, label);
        History.CherryPickOntoRequested += (commit, subject) => Operation.StartCherryPickOntoAsync(commit, subject, Branches.LocalBranches);
        Operation.CherryPickedOnto += (branch, subject) => Notifications.ShowNotice(
            new Notice("Cherry-picked", $"“{subject}” onto {branch}"),
            [new ToastAction("Switch to it", () => _ = Branches.SwitchToAsync(branch))]);
        // A commit: its toast (green) has Undo, which takes it back (files to Staged, message to the box).
        Changes.CommitDone += commit => Notifications.ShowCommit(
            commit,
            [new ToastAction("Undo", () => Changes.UndoCommit.Execute(null))]);
        Changes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Changes.ConflictCount))
            {
                Operation.ConflictCount = Changes.ConflictCount;
                SayWhenChangesClash();
            }
        };
        Undo.MessageRaised += ShowMessage;
        Undo.NoticeRaised += Sync.ShowNotice;
        Undo.RepositoryChanged += RefreshAsync;
        Branches.MessageRaised += ShowMessage;
        Branches.NoticeRaised += Sync.ShowNotice;
        Branches.RepositoryChanged += RefreshAsync;
        History.MessageRaised += ShowMessage;
        History.ShowRequested += () => SelectedTabIndex = 1;
        Changes.FileHistoryRequested += path => _ = History.ShowFileHistoryAsync(path);
        Changes.BlameRequested += path => _ = History.ShowBlameAsync(path, sha: null);
        History.RepositoryChanged += RefreshAsync;
        Sync.MessageRaised += ShowMessage;
        Sync.RepositoryChanged += RefreshAsync;
        Changes.MessageRaised += ShowMessage;
        Changes.Committed += () => _ = RefreshAsync();
        Changes.ChangedOnDisk += RefreshAsync;
        Changes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChangesViewModel.IsOpening))
            {
                OnPropertyChanged(nameof(CanPickRepository));
                OnPropertyChanged(nameof(CanPickBranch));
            }
        };

        RepositoryPicker = new RepositoryPickerViewModel(repositoryStore, repositoryService, folderPicker);
        RepositoryPicker.RepositoryOpened += item =>
        {
            Branches.ClosePickerCommand.Execute(null); // another repository: its branches aren't the ones shown
            _ = OpenRepositoryAsync(item);
        };
        RepositoryPicker.CurrentRepositoryRemoved += CloseRepository;
        RepositoryPicker.MessageRaised += ShowMessage;
    }

    public RepositoryPickerViewModel RepositoryPicker { get; }

    public AccountViewModel Account { get; }

    public ChangesViewModel Changes { get; }

    public SyncViewModel Sync { get; }

    public History.HistoryViewModel History { get; }

    public BranchesViewModel Branches { get; }

    public UndoViewModel Undo { get; }

    public OperationViewModel Operation { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepository), nameof(CanPickBranch), nameof(RepositoryName))]
    public partial RepositoryItemViewModel? CurrentRepository { get; set; }

    public bool HasRepository => CurrentRepository is not null;

    /// <summary>Another repository can be picked: not while the one just picked is still opening.</summary>
    public bool CanPickRepository => !Changes.IsOpening;

    public bool CanPickBranch => HasRepository && !Changes.IsOpening;

    public string RepositoryName => CurrentRepository?.Name ?? "Choose a repository";

    /// <summary>Branch name, or a short description when HEAD is detached.</summary>
    [ObservableProperty]
    public partial string BranchName { get; set; } = "—";

    /// <summary>The pull request button in the toolbar.</summary>
    public PullRequests.PullRequestsViewModel PullRequests { get; }

    /// <summary>The Stacks tab.</summary>
    public Stacks.StacksViewModel Stacks { get; }

    /// <summary>Every message and note in the app: toasts in the top right, and the bell's list.</summary>
    public NotificationsViewModel Notifications { get; }

    /// <summary>The account popup (click your name).</summary>
    [ObservableProperty]
    public partial bool IsAccountMenuOpen { get; set; }

    [RelayCommand]
    private void ToggleAccountMenu() => IsAccountMenuOpen = !IsAccountMenuOpen;

    /// <summary>The "N running" pill: what's working in the background.</summary>
    public ActivityViewModel Activity { get; } = new();

    /// <summary>The agent button by the bell and its list of what agents changed (set at startup).</summary>
    public AgentActivityViewModel? AgentActivity { get; private set; }

    /// <summary>The cards that ask before an agent's critical change on GitHub.</summary>
    public AgentApprovalsViewModel AgentApprovals { get; } = new();

    public void UseAgents(Services.AgentHost host)
    {
        AgentActivity = new AgentActivityViewModel(host, Notifications, RefreshAsync);
        host.Approver = AgentApprovals;
        host.Pairer = AgentApprovals;
        WatchAgentWork(host);
        OnPropertyChanged(nameof(AgentActivity));
    }

    // Follows the busy flags of everything that works in the background.
    private void WatchActivity()
    {
        Sync.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Sync.Running))
            {
                Activity.Track("sync", Sync.Running switch
                {
                    SyncOperation.Fetch => "Fetching",
                    SyncOperation.Pull => "Pulling",
                    SyncOperation.Push => "Pushing",
                    _ => string.Empty,
                }, Sync.Running != SyncOperation.None);
            }
        };
        Changes.BackgroundWork += (description, done) => Activity.Track($"discard:{description}", description, !done);
        Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Operation.IsBusy))
            {
                Activity.Track("operation", "Rebasing", Operation.IsBusy);
            }
        };
        PullRequests.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PullRequests.IsBusy))
            {
                Activity.Track("pull-requests", "Talking to GitHub (pull requests)", PullRequests.IsBusy);
            }
        };
        Stacks.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Stacks.IsBusy))
            {
                Activity.Track("stacks", "Updating the stack", Stacks.IsBusy);
            }
        };
    }

    /// <summary>For a toast's Copy button (set by the app: the clipboard needs the window).</summary>
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>
    /// A stopped rebase, merge, cherry-pick or revert shows in the Changes tab (with Abort, Skip, Continue). From the
    /// other tabs, a pill in the toolbar says so and goes there.
    /// </summary>
    public bool IsStoppedPillVisible => Operation.IsActive && SelectedTabIndex != 0;

    public string StoppedPillText => Operation.State.Kind switch
    {
        Core.Operations.OperationKind.Merge => "Merge stopped",
        Core.Operations.OperationKind.CherryPick => "Cherry-pick stopped",
        Core.Operations.OperationKind.Revert => "Revert stopped",
        _ => Operation.Side?.IsCherryPick == true ? "Cherry-pick stopped" : "Rebase stopped",
    };

    /// <summary>0 Changes, 1 History, 2 Stacks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStoppedPillVisible))]
    public partial int SelectedTabIndex { get; set; }

    /// <summary>Reopens the repository that was open last time.</summary>
    public async Task InitializeAsync()
    {
        // Load the account in the background; the repository shouldn't wait for GitHub.
        _ = Account.InitializeAsync();

        var lastPath = _settingsStore.Settings.LastRepositoryPath;

        if (lastPath is null)
        {
            return;
        }

        var item = RepositoryPicker.Find(lastPath);

        if (item is not null && !item.IsMissing)
        {
            await OpenRepositoryAsync(item);
        }
    }

    /// <summary>Re-reads repository state, e.g. when the window regains focus.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (CurrentRepository is null)
        {
            return;
        }

        if (Branches.IsSwitching || Stacks.IsSwitching || _agentSwitching > 0)
        {
            return; // git is halfway through a switch (the watcher saw it start): the refresh after it reads it all
        }

        if (CurrentRepository.IsMissing)
        {
            ShowMessage($"\"{CurrentRepository.Path}\" no longer exists.");
            CloseRepository();
            return;
        }

        try
        {
            var branch = await _repositoryService.GetCurrentBranchAsync(CurrentRepository.Path);
            _branchOnDisk = branch;
            BranchName = branch ?? "Detached HEAD";
            Changes.BranchName = branch ?? string.Empty;
            await Operation.RefreshAsync(CurrentRepository.Path);
            // A cherry-pick running aside: "ours" is the branch it goes onto (the side folder has it checked out).
            Changes.Operation = Operation.Side is { IsCherryPick: true } picking ? Operation.State with { Branch = picking.Branch } : Operation.State;
            Changes.ConflictsPath = Operation.Side?.SidePath; // a rebase running aside has its conflicts there

            // What a branch switch changes first (the files, the Stacks tab), then the rest. GitHub (the pull
            // requests) is asked in the background at the end: nothing here waits for the network.
            await Changes.RefreshAsync();
            await Stacks.RefreshAsync(CurrentRepository.Path, branch, Operation.IsActive);
            await Sync.RefreshAsync(CurrentRepository.Path);
            await Undo.RefreshAsync(CurrentRepository.Path);
            await History.RefreshAsync(CurrentRepository.Path);

            // git detaches HEAD while it rebases; say what's really going on.
            if (branch is null && Operation.State is { Kind: Core.Operations.OperationKind.Rebase, Branch: { } rebasing })
            {
                BranchName = $"{rebasing} (rebasing)";
            }
            Operation.ConflictCount = Changes.ConflictCount;
            History.CurrentBranch = branch;

            // Load the branch list ahead (in the background), so the Branch dropdown opens full.
            if (Branches.LoadedRepository != CurrentRepository.Path || branch != _branchesLoadedFor)
            {
                _branchesLoadedFor = branch;
                _ = Branches.LoadAsync(CurrentRepository.Path);
            }
            var askGitHub = branch != PullRequests.Branch || DateTime.UtcNow - _askedGitHubAt >= AskGitHubEvery;
            if (askGitHub)
            {
                _askedGitHubAt = DateTime.UtcNow;
            }

            _ = RefreshPullRequestsAsync(CurrentRepository.Path, branch, askGitHub);
        }
        catch (GitCommandException exception)
        {
            ShowMessage(exception.Message);
        }
    }

    // The branch git said last (what a refused switch goes back to).
    private string? _branchOnDisk;

    // A branch switch, shown before git is done (or, with null, put back when git refused it): the branch name,
    // the picker's check mark, the Stacks card, History's current branch and the PR button.
    private void ShowBranch(string? switchingTo)
    {
        var shown = switchingTo ?? _branchOnDisk;
        BranchName = shown ?? "Detached HEAD";
        History.CurrentBranch = shown;
        Branches.ShowCurrent(shown);
        Stacks.ShowCurrent(shown);
        PullRequests.ShowBranch(shown);
    }

    // The pull request button, and GitHub's answer for every branch, in the background. When GitHub's list changes,
    // the Stacks cards (their PR badges) are drawn again.
    private async Task RefreshPullRequestsAsync(string repositoryPath, string? branch, bool askGitHub)
    {
        try
        {
            await PullRequests.RefreshAsync(repositoryPath, branch, askGitHub);
        }
        catch (GitCommandException exception)
        {
            ShowMessage(exception.Message);
        }
    }

    [RelayCommand]
    private void ToggleTheme() => _themeService.Toggle();

    /// <summary>Raised so the view can close the repository dropdown before a dialog opens.</summary>
    public event Action? DialogOpening;

    [RelayCommand]
    private async Task CloneAsync()
    {
        DialogOpening?.Invoke();

        var clonedPath = await _dialogs.ShowCloneAsync();

        if (clonedPath is not null)
        {
            RepositoryPicker.AddAndOpen(clonedPath);
        }
    }

    private async Task OpenRepositoryAsync(RepositoryItemViewModel item)
    {
        if (Changes.IsOpening)
        {
            return; // one at a time: the last pick is still opening (Ctrl+1…9 and the palette land here too)
        }

        CurrentRepository = item;
        RepositoryPicker.MarkCurrent(item);
        Notifications.CloseWhere(_ => true); // the last repository's messages don't apply here (the bell keeps them)

        _settingsStore.Settings.LastRepositoryPath = item.Path;
        _settingsStore.Save();

        await Changes.OpenAsync(item.Path);
        await RefreshAsync();
    }

    private void CloseRepository()
    {
        CurrentRepository = null;
        BranchName = "—";
        _ = Changes.OpenAsync(null);
        _ = Sync.RefreshAsync(null);
        _ = History.RefreshAsync(null);
        _ = Undo.RefreshAsync(null);
        _ = Operation.RefreshAsync(null);
        _ = PullRequests.RefreshAsync(null, null);
        _ = Stacks.RefreshAsync(null, null, operationActive: false);
        RepositoryPicker.MarkCurrent(null);

        _settingsStore.Settings.LastRepositoryPath = null;
        _settingsStore.Save();
    }

    // A warning or error: the first line says what happened; git's own output (the other lines) goes behind "Show details".
    private void ShowMessage(string message)
    {
        var lines = message.Trim().Split('\n', 2);
        var details = lines.Length > 1 && lines[1].Trim().Length > 0 ? lines[1].Trim() : null;
        Notifications.Show(details is null ? ToastKind.Warning : ToastKind.Error, lines[0].Trim(), details, ActionsFor(message));
    }

    // Conflicts without a rebase, merge or cherry-pick: stashed changes came back after an operation (a rebase, a
    // switch, applying a stash) and some clash with the new commits. Said once, until they're resolved.
    private bool _clashShown;

    private void SayWhenChangesClash()
    {
        if (Changes.ConflictCount == 0)
        {
            _clashShown = false;
            return;
        }

        if (_clashShown || Operation.IsActive)
        {
            return;
        }

        _clashShown = true;
        Notifications.Show(
            ToastKind.Warning,
            $"Your uncommitted changes clash with the new commits in {(Changes.ConflictCount == 1 ? "1 file" : $"{Changes.ConflictCount} files")}. " +
            "Resolve them under Conflicts in the Changes tab; the rest of your changes are back as they were, and a copy stays in the stash.",
            actions: [new ToastAction("Show conflicts", () =>
            {
                SelectedTabIndex = 0;
                Changes.SelectedConflict ??= Changes.ConflictFiles.FirstOrDefault();
            })]);
    }

    private void ShowNotice(Notice notice) => Notifications.ShowNotice(notice, ActionsFor(notice.Text));

    // The next step a message points at, as a button in its toast.
    private List<ToastAction> ActionsFor(string message)
    {
        var actions = new List<ToastAction>();
        bool Says(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (Says("Sign in again") || Says("Sign in to GitHub") || Says("asked for a login"))
        {
            actions.Add(new ToastAction("Sign in", () => Account.SignInCommand.Execute(null)));
        }

        if (Says("Created pull request #") || Says("the pull request button shows it") || Says("the pull request button opens it"))
        {
            actions.Add(new ToastAction("Open on GitHub", () => PullRequests.OpenCommand.Execute(null)));
        }

        if (Says("haven't fetched") || Says("fetch first"))
        {
            actions.Add(new ToastAction("Fetch", () => Sync.FetchCommand.Execute(null)));
        }

        if (Says("in the stash") || Says("stayed in the stash"))
        {
            actions.Add(new ToastAction("Show stashes", () => SelectedTabIndex = 0));
        }

        if (Says("Resolve the files under Conflicts"))
        {
            actions.Add(new ToastAction("Show conflicts", () =>
            {
                SelectedTabIndex = 0;
                Changes.SelectedConflict ??= Changes.ConflictFiles.FirstOrDefault();
            }));
        }

        return actions;
    }
}
