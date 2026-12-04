using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.Core.Branches;
using MyGit.Core.Git;
using MyGit.Core.History;

namespace MyGit.App.ViewModels;

/// <summary>A local branch row in the Branch dropdown. Its commands call back into <see cref="BranchesViewModel"/>.</summary>
public sealed partial class LocalBranchItemViewModel(LocalBranch branch, BranchesViewModel owner) : ObservableObject
{
    public LocalBranch Branch { get; } = branch;

    /// <summary>Clicked: its actions (Switch, New branch from it, …) show under it.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => owner.Select(this);

    [RelayCommand]
    private Task NewBranchFromAsync() => owner.NewBranchFromAsync(Name, Name);

    [RelayCommand]
    private Task SwitchAsync() => owner.SwitchAsync(this);

    [RelayCommand]
    private Task FastForwardAsync() => owner.FastForwardAsync(this);

    [RelayCommand]
    private Task RenameAsync() => owner.RenameAsync(this);

    [RelayCommand]
    private Task DeleteAsync() => owner.DeleteAsync(this);

    [RelayCommand]
    private void RebaseOnto() => owner.RequestRebase(this);

    [RelayCommand]
    private void RebaseInteractivelyOnto() => owner.RequestInteractiveRebase(this);

    [RelayCommand]
    private void StackOnTop() => owner.RequestStackOnTop();

    /// <summary>e.g. "Interactively rebase feature/inventory onto main…" (set when the list loads).</summary>
    public string InteractiveRebaseText { get; init; } = string.Empty;

    /// <summary>e.g. "Rebase feature/inventory onto main…" (set when the list loads).</summary>
    public string RebaseText { get; init; } = string.Empty;

    public string Name => Branch.Name;

    public bool IsCurrent => Branch.IsCurrent;

    public bool IsNotCurrent => !IsCurrent;

    public bool CanFastForward => Branch.CanFastForward;

    public string FastForwardText => $"Fast-forward {Name} (↓{Branch.Behind})";

    /// <summary>The branch's pull request on GitHub, if any (set when the list loads).</summary>
    public MyGit.GitHub.PullRequests.PullRequestInfo? PullRequest { get; init; }

    public bool HasPullRequest => PullRequest is not null;

    /// <summary>e.g. "#12 open", "#9 merged · can delete".</summary>
    public string PullRequestBadge => PullRequest is null ? string.Empty
        : PullRequest.State == MyGit.GitHub.PullRequests.PullRequestState.Merged && !IsCurrent ? $"{PullRequest.Badge} · can delete"
        : PullRequest.Badge;

    public bool IsPullRequestOpen => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Open;

    public bool IsPullRequestDraft => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Draft;

    public bool IsPullRequestMerged => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Merged;

    public bool IsPullRequestClosed => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Closed;

    /// <summary>"↑1 ↓4", "not published", "deleted on GitHub", or "" when in sync.</summary>
    public string TrackingText =>
        Branch.Upstream is null ? "not published" :
        Branch.UpstreamGone ? "deleted on GitHub" :
        string.Join(" ", new[] { Branch.Ahead > 0 ? $"↑{Branch.Ahead}" : null, Branch.Behind > 0 ? $"↓{Branch.Behind}" : null }.Where(part => part is not null));

    /// <summary>Under the name: "Fake medium shader: second pass · Ivan · 2 hours ago".</summary>
    public string LastCommitText => string.Join(" · ", new[] { Branch.LastCommit, Branch.LastAuthor, Branch.LastCommitWhen }.Where(part => part.Length > 0));
}

/// <summary>A remote branch nobody tracks here yet.</summary>
public sealed partial class RemoteBranchItemViewModel(RemoteBranch branch, BranchesViewModel owner) : ObservableObject
{
    public RemoteBranch Branch { get; } = branch;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => owner.Select(this);

    [RelayCommand]
    private Task CheckoutAsync() => owner.CheckoutRemoteAsync(this);

    /// <summary>A new local branch starting where this GitHub branch is (without checking this one out).</summary>
    [RelayCommand]
    private Task NewBranchFromAsync() => owner.NewBranchFromAsync(Branch.Name, Branch.Name);

    public string Name => Branch.Name;
}

/// <summary>
/// The Branch dropdown in the toolbar: filter, local and remote branches, and their actions.
/// </summary>
public sealed partial class BranchesViewModel : ObservableObject
{
    private readonly BranchService _branches;
    private readonly HistoryService _history;
    private readonly IDialogService _dialogs;
    private BranchList _all = new([], []);

    /// <summary>Your local branches, as last loaded (for pickers elsewhere, e.g. "Cherry-pick onto another branch").</summary>
    public IReadOnlyList<LocalBranch> LocalBranches => _all.Local;
    private string? _repositoryPath;

    public BranchesViewModel(BranchService branches, HistoryService history, IDialogService dialogs)
    {
        _branches = branches;
        _history = history;
        _dialogs = dialogs;
    }

    /// <summary>Raised with an error for the message bar.</summary>
    public event Action<string>? MessageRaised;

    /// <summary>Raised with a short success note (the green bar at the bottom), e.g. "Fast-forwarded main by 3 commits".</summary>
    public event Action<Notice>? NoticeRaised;

    /// <summary>Raised after the branch changed or branches were edited, so the window refreshes.</summary>
    public event Func<Task>? RepositoryChanged;

    /// <summary>Raised to rebase the current branch onto a branch: (what to rebase onto, its name).</summary>
    public event Func<string, string, Task>? RebaseRequested;

    public void RequestRebase(LocalBranchItemViewModel item)
    {
        ClosePicker();
        _ = RebaseRequested?.Invoke(item.Name, item.Name);
    }

    /// <summary>Raised to rebase the current branch interactively onto a branch (its name).</summary>
    public event Func<string, Task>? InteractiveRebaseRequested;

    public void RequestInteractiveRebase(LocalBranchItemViewModel item)
    {
        ClosePicker();
        _ = InteractiveRebaseRequested?.Invoke(item.Name);
    }

    /// <summary>Raised when the picker closes (before a dialog, or after switching).</summary>
    public event Action? CloseRequested;

    /// <summary>The branch picker: a large panel over the app (the Branch button, Ctrl+B).</summary>
    [ObservableProperty]
    public partial bool IsPickerOpen { get; set; }

    /// <summary>Opens the picker: what's loaded shows right away, a fresh list a moment later.</summary>
    [RelayCommand]
    private void OpenPicker()
    {
        if (_repositoryPath is null)
        {
            return;
        }

        IsPickerOpen = true;
        _ = LoadAsync(_repositoryPath);
    }

    [RelayCommand]
    private void ClosePicker()
    {
        IsPickerOpen = false;
        CloseRequested?.Invoke();
    }

    /// <summary>The selected local branch, for the actions at the bottom of the picker.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLocal), nameof(HasNoSelection))]
    public partial LocalBranchItemViewModel? SelectedLocal { get; set; }

    /// <summary>The selected GitHub branch, for the actions at the bottom of the picker.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRemote), nameof(HasNoSelection))]
    public partial RemoteBranchItemViewModel? SelectedRemote { get; set; }

    public bool HasSelectedLocal => SelectedLocal is not null;

    public bool HasSelectedRemote => SelectedRemote is not null;

    public bool HasNoSelection => SelectedLocal is null && SelectedRemote is null;

    /// <summary>↑ / ↓: moves the selection through your branches, then the GitHub ones.</summary>
    public object? MoveSelection(int by)
    {
        List<object> rows = [.. Local, .. Remote];
        if (rows.Count == 0)
        {
            return null;
        }

        var index = SelectedRow is { } selected ? rows.IndexOf(selected) : -1;
        var next = rows[Math.Clamp(index < 0 && by < 0 ? rows.Count - 1 : index + by, 0, rows.Count - 1)];
        Select(next);
        return next;
    }

    public ObservableCollection<LocalBranchItemViewModel> Local { get; } = [];

    public ObservableCollection<RemoteBranchItemViewModel> Remote { get; } = [];

    public bool HasRemote => Remote.Count > 0;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    /// <summary>Call when the dropdown opens.</summary>
    /// <summary>
    /// Reloads the branches. What's already loaded for this repository shows right away (the dropdown opens full);
    /// the fresh list replaces it a moment later. Also called when a repository opens, so the first open isn't empty.
    /// </summary>
    public async Task LoadAsync(string? repositoryPath)
    {
        var sameRepository = repositoryPath == _repositoryPath;
        _repositoryPath = repositoryPath;
        FilterText = string.Empty;

        if (!sameRepository || repositoryPath is null)
        {
            _all = new BranchList([], []);
        }

        ApplyFilter();
        if (repositoryPath is null)
        {
            return;
        }

        try
        {
            var loaded = await _branches.ListAsync(repositoryPath);
            if (repositoryPath != _repositoryPath)
            {
                return; // another repository was opened meanwhile
            }

            _all = loaded;
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke(exception.Message);
            _all = new BranchList([], []);
        }

        ApplyFilter();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    /// <summary>The repository whose branches are loaded (to load them ahead when another one opens).</summary>
    public string? LoadedRepository => _repositoryPath;

    public Task SwitchAsync(LocalBranchItemViewModel item) =>
        item.IsCurrent ? Task.CompletedTask : SwitchWithAsync(item.Name, stash => _branches.SwitchAsync(_repositoryPath!, item.Name, stash));

    /// <summary>Switches to a local branch by name (asks to stash when needed, like the dropdown).</summary>
    public Task SwitchToAsync(string branch) =>
        SwitchWithAsync(branch, stash => _branches.SwitchAsync(_repositoryPath!, branch, stash));

    /// <summary>Raised to stack a new branch on top of the checked-out one (the Stacks tab does it).</summary>
    public event Func<Task>? StackOnTopRequested;

    public void RequestStackOnTop()
    {
        ClosePicker();
        _ = StackOnTopRequested?.Invoke();
    }

    public Task CheckoutRemoteAsync(RemoteBranchItemViewModel item) =>
        SwitchWithAsync(item.Branch.LocalName, stash => _branches.CheckoutRemoteAsync(_repositoryPath!, item.Branch, stash));

    [RelayCommand]
    private Task NewBranchAsync() =>
        NewBranchFromAsync("HEAD", _all.Local.FirstOrDefault(b => b.IsCurrent)?.Name ?? "the current commit");

    /// <summary>"New branch from it": a new branch starting at <paramref name="startPoint"/> (a branch, or HEAD).</summary>
    public async Task NewBranchFromAsync(string startPoint, string label)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        ClosePicker();

        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            "New branch",
            startPoint == "HEAD"
                ? $"Starts from {label}. Your uncommitted changes come along."
                : $"Starts from {label}. Your uncommitted changes come along if you switch to it.",
            "feature/my-change",
            "Create branch",
            name => _history.ValidateBranchNameAsync(repository, name),
            CheckBoxText: "Switch to the new branch",
            CheckBoxDefault: true));

        if (answer is not null)
        {
            await RunAsync(async () =>
            {
                await _history.CreateBranchAsync(repository, answer.Name, startPoint, answer.IsChecked);
                NoticeRaised?.Invoke(new Notice("Branch created", answer.IsChecked ? $"{answer.Name}, and you're on it now" : answer.Name));
            });
        }
    }

    /// <summary>Selects a row (one at a time); its actions show at the bottom of the picker.</summary>
    public void Select(object row)
    {
        foreach (var item in Local)
        {
            item.IsSelected = ReferenceEquals(item, row);
        }

        foreach (var item in Remote)
        {
            item.IsSelected = ReferenceEquals(item, row);
        }

        SelectedLocal = row as LocalBranchItemViewModel;
        SelectedRemote = row as RemoteBranchItemViewModel;
    }

    /// <summary>Double-click or Enter: switch to a local branch, check out a GitHub one.</summary>
    public Task RunPrimaryAsync(object row) => row switch
    {
        LocalBranchItemViewModel { IsCurrent: false } local => SwitchAsync(local),
        RemoteBranchItemViewModel remote => CheckoutRemoteAsync(remote),
        _ => Task.CompletedTask,
    };

    /// <summary>The selected row, for Enter.</summary>
    public object? SelectedRow =>
        (object?)Local.FirstOrDefault(item => item.IsSelected) ?? Remote.FirstOrDefault(item => item.IsSelected);

    public async Task FastForwardAsync(LocalBranchItemViewModel item)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        ClosePicker();
        await RunAsync(async () =>
        {
            var before = await _branches.GetTipAsync(repository, item.Name);
            if (await _branches.FastForwardAsync(repository, item.Branch) == FastForwardOutcome.Diverged)
            {
                MessageRaised?.Invoke($"{item.Name} has commits of its own, so it can't just move forward. Switch to it and pull instead.");
                return;
            }

            var moved = before is null ? 0 : await _branches.CountCommitsAsync(repository, before, $"refs/heads/{item.Name}");
            NoticeRaised?.Invoke(moved switch
            {
                0 => new Notice("Already up to date", $"{item.Name} has nothing new to take"),
                1 => new Notice("Fast-forwarded", $"{item.Name} moved ahead 1 commit"),
                _ => new Notice("Fast-forwarded", $"{item.Name} moved ahead {moved} commits"),
            });
        });
    }

    public async Task RenameAsync(LocalBranchItemViewModel item)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        ClosePicker();
        var note = item.Branch.Upstream is { } upstream
            ? $"Renames it here only. It stays linked to {upstream} on GitHub."
            : "Renames it here only.";

        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            $"Rename {item.Name}",
            note,
            item.Name,
            "Rename",
            name => _history.ValidateBranchNameAsync(repository, name)));

        if (answer is not null)
        {
            await RunAsync(async () =>
            {
                await _branches.RenameAsync(repository, item.Name, answer.Name);
                NoticeRaised?.Invoke(new Notice("Branch renamed", $"{item.Name} is now {answer.Name}"));
            });
        }
    }

    public async Task DeleteAsync(LocalBranchItemViewModel item)
    {
        if (_repositoryPath is not { } repository || item.IsCurrent)
        {
            return;
        }

        ClosePicker();
        if (!await _dialogs.ConfirmAsync(
                $"Delete branch {item.Name}?",
                "This deletes it here only, not on GitHub.",
                "Delete"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            if (await _branches.DeleteAsync(repository, item.Name) != DeleteOutcome.NotMerged)
            {
                NoticeRaised?.Invoke(new Notice("Branch deleted", item.Name));
                return;
            }

            if (await _dialogs.ConfirmAsync(
                    $"{item.Name} has commits that aren't anywhere else",
                    "They're not merged into another branch or pushed. Deleting the branch loses them " +
                    "(they can still be recovered for a while with git reflog).",
                    "Delete anyway"))
            {
                await _branches.DeleteAsync(repository, item.Name, force: true);
                NoticeRaised?.Invoke(new Notice("Branch deleted", item.Name));
            }
        });
    }

    private async Task SwitchWithAsync(string target, Func<bool, Task<SwitchOutcome>> switchTo)
    {
        if (_repositoryPath is null)
        {
            return;
        }

        ClosePicker();
        await Task.Delay(Controls.PopupFade.Duration);

        await RunAsync(async () =>
        {
            var outcome = await switchTo(false);

            if (outcome == SwitchOutcome.NeedsStash)
            {
                var choice = await _dialogs.ChooseAsync(
                    $"Your uncommitted changes would be lost by switching to {target}",
                    "Stash them, switch, and bring them back on the new branch. If they clash with that branch, they stay safe in the stash.",
                    ["Stash and switch", "Cancel"]);

                if (choice != 0)
                {
                    return;
                }

                outcome = await switchTo(true);
            }

            if (outcome == SwitchOutcome.Done)
            {
                NoticeRaised?.Invoke(new Notice("Switched branch", $"You're on {target} now"));
            }

            if (outcome == SwitchOutcome.StashConflict)
            {
                MessageRaised?.Invoke($"Switched to {target}. Your uncommitted changes clash with it, so they stayed safe in the stash " +
                                      "(git stash list). Switch back to get them with \"git stash pop\".");
            }
        });
    }

    private IReadOnlyDictionary<string, MyGit.GitHub.PullRequests.PullRequestInfo> _pullRequests =
        new Dictionary<string, MyGit.GitHub.PullRequests.PullRequestInfo>();

    /// <summary>Shows each branch's pull request (after GitHub was asked).</summary>
    public void ApplyPullRequests(IReadOnlyDictionary<string, MyGit.GitHub.PullRequests.PullRequestInfo> pullRequests)
    {
        _pullRequests = pullRequests;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Local.Clear();
        Remote.Clear();
        SelectedLocal = null;
        SelectedRemote = null;

        foreach (var branch in _all.Local.Where(b => Matches(b.Name)))
        {
            var current = _all.Local.FirstOrDefault(b => b.IsCurrent)?.Name;
            Local.Add(new LocalBranchItemViewModel(branch, this) 
            {
                RebaseText = current is null ? "Rebase onto this…" : $"Rebase {current} onto {branch.Name}…",
                InteractiveRebaseText = current is null ? "Interactively rebase onto this…" : $"Interactively rebase {current} onto {branch.Name}…",
                PullRequest = _pullRequests.GetValueOrDefault(branch.Name),
            });
        }

        // GitHub branches only while searching (some repositories have 9,000+), and at most 50 rows of them:
        // a row each would eat memory every time the dropdown opens.
        var searching = FilterText.Trim().Length > 0;
        var matching = searching ? _all.Remote.Where(b => Matches(b.Name)).ToList() : [];
        foreach (var branch in matching.Take(MaxRemoteShown))
        {
            Remote.Add(new RemoteBranchItemViewModel(branch, this));
        }

        RemoteCaption = !searching ? string.Empty
            : matching.Count == 0 ? "On GitHub · no match"
            : matching.Count > MaxRemoteShown ? $"On GitHub · {matching.Count:N0} match, showing {MaxRemoteShown}. Type more to narrow."
            : $"On GitHub · {matching.Count:N0} of {_all.Remote.Count:N0}";
        RemoteHint = searching || _all.Remote.Count == 0 ? string.Empty
            : $"Type to search the {_all.Remote.Count:N0} branches on GitHub.";

        OnPropertyChanged(nameof(HasRemote));
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(HasRemoteHint));
        OnPropertyChanged(nameof(HasNoLocalMatch));
    }

    /// <summary>How many GitHub branches the dropdown lists at most (the filter searches them all).</summary>
    private const int MaxRemoteShown = 50;

    /// <summary>Above the GitHub results, e.g. "On GitHub · 12 of 9,394".</summary>
    [ObservableProperty]
    public partial string RemoteCaption { get; set; } = string.Empty;

    /// <summary>Before searching: "Type to search the 9,394 branches on GitHub."</summary>
    [ObservableProperty]
    public partial string RemoteHint { get; set; } = string.Empty;

    public bool IsSearching => FilterText.Trim().Length > 0;

    public bool HasRemoteHint => RemoteHint.Length > 0;

    public bool HasNoLocalMatch => IsSearching && Local.Count == 0;

    /// <summary>Every GitHub branch not checked out here, for the command palette (which shows only the matches).</summary>
    public IEnumerable<RemoteBranchItemViewModel> AllRemote => _all.Remote.Select(branch => new RemoteBranchItemViewModel(branch, this));

    private bool Matches(string name) => FilterText.Length == 0 || name.Contains(FilterText, StringComparison.OrdinalIgnoreCase);

    // One branch action at a time: clicking again while a switch runs would start a second git on the same files.
    private bool _running;

    private async Task RunAsync(Func<Task> action)
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is GitCommandException or InvalidOperationException)
        {
            MessageRaised?.Invoke(exception is GitCommandException git ? GitErrorText.Describe(git) : exception.Message);
        }
        finally
        {
            _running = false;
        }

        if (RepositoryChanged is { } handler)
        {
            await handler();
        }
    }
}
