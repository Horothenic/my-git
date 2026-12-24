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
    private Task CopyNameAsync() => owner.CopyNameAsync(Name);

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

    public bool HasChecks => PullRequest is { ChecksText.Length: > 0 };

    /// <summary>Its pull request was merged and GitHub got every commit it has: deleting it loses nothing.</summary>
    public bool IsSafelyMerged { get; init; }

    /// <summary>e.g. "#12 open", "#9 merged · can delete".</summary>
    public string PullRequestBadge => PullRequest is null ? string.Empty
        : IsSafelyMerged && !IsCurrent ? $"{PullRequest.Badge} · can delete"
        : PullRequest.Badge;

    public bool IsPullRequestOpen => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Open;

    public bool IsPullRequestDraft => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Draft;

    public bool IsPullRequestMerged => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Merged;

    public bool IsPullRequestClosed => PullRequest?.State == MyGit.GitHub.PullRequests.PullRequestState.Closed;

    /// <summary>Being deleted on GitHub: the row stays, faded, until it's gone there.</summary>
    public bool IsDeleting { get; init; }

    public bool IsNotDeleting => !IsDeleting;

    public double RowOpacity => IsDeleting ? 0.55 : 1;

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

    /// <summary>On the right of "Yours on GitHub" rows: "3 days ago".</summary>
    public string? When { get; init; }

    public bool HasWhen => When is not null;

    /// <summary>Being deleted on GitHub (by an agent): the row stays, faded, until it's gone.</summary>
    public bool IsDeleting { get; init; }

    public bool IsNotDeleting => !IsDeleting;

    public double RowOpacity => IsDeleting ? 0.55 : 1;

    public bool ShowsWhen => HasWhen && !IsDeleting;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => owner.Select(this);

    // Without origin/: the name you'd type to check it out.
    [RelayCommand]
    private Task CopyNameAsync() => owner.CopyNameAsync(Branch.LocalName);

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

    /// <summary>Puts text on the clipboard (set by the main window).</summary>
    public Func<string, Task>? CopyText { get; set; }

    internal Task CopyNameAsync(string name) => CopyText?.Invoke(name) ?? Task.CompletedTask;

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
        await FindMergedAsync();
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

        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            "New branch",
            startPoint == "HEAD"
                ? $"Starts from {label}. Your uncommitted changes come along."
                : $"Starts from {label}. Your uncommitted changes come along if you switch to it.",
            "feature/my-change",
            "Create branch",
            name => _history.ValidateBranchNameAsync(repository, name),
            SpacesToDashes: true,
            CheckBoxText: "Switch to the new branch",
            CheckBoxDefault: true));

        if (answer is not null && !_running)
        {
            // The row shows at once (and is the current one, when switching); the reload after the action has git's.
            ShowLocally(local => [.. local.Select(branch => answer.IsChecked ? branch with { IsCurrent = false } : branch),
                new LocalBranch(answer.Name, null, 0, 0, answer.IsChecked, false)]);
            if (answer.IsChecked)
            {
                IsSwitching = true;
                SwitchShowing?.Invoke(answer.Name);
            }

            await RunAsync(async () =>
            {
                await _history.CreateBranchAsync(repository, answer.Name, startPoint, answer.IsChecked);
                NoticeRaised?.Invoke(new Notice("Branch created", answer.IsChecked ? $"{answer.Name}, and you're on it now" : answer.Name));
            });

            // Switched to it: done here. Otherwise the picker stays, with the new branch selected.
            if (answer.IsChecked)
            {
                ClosePicker();
            }
            else
            {
                await ReloadKeepingAsync(repository, answer.Name);
            }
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

        // The picker stays open: fast-forwarding a few branches in a row is common, and the row shows the result.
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

        await ReloadKeepingAsync(repository, item.Name);
    }

    // Reloads the list in place (the search text stays) and selects the branch again, e.g. after a fast-forward.
    private async Task ReloadKeepingAsync(string repository, string? selected)
    {
        try
        {
            var loaded = await _branches.ListAsync(repository);
            if (repository != _repositoryPath)
            {
                return;
            }

            _all = loaded;
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke(exception.Message);
            return;
        }

        ApplyFilter();
        if (Local.FirstOrDefault(row => row.Name == selected) is { } row)
        {
            Select(row);
        }

        await FindMergedAsync();
    }

    public async Task RenameAsync(LocalBranchItemViewModel item)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var note = item.Branch.Upstream is { } upstream
            ? $"Renames it here only. It stays linked to {upstream} on GitHub."
            : "Renames it here only.";

        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            $"Rename {item.Name}",
            note,
            item.Name,
            "Rename",
            name => _history.ValidateBranchNameAsync(repository, name),
            SpacesToDashes: true));

        if (answer is not null)
        {
            ShowLocally(local => local.Select(branch => branch.Name == item.Name ? branch with { Name = answer.Name } : branch));
            await RunAsync(async () =>
            {
                await _branches.RenameAsync(repository, item.Name, answer.Name);
                NoticeRaised?.Invoke(new Notice("Branch renamed", $"{item.Name} is now {answer.Name}"));
            });
            await ReloadKeepingAsync(repository, answer.Name);
        }
    }

    public async Task DeleteAsync(LocalBranchItemViewModel item)
    {
        if (_repositoryPath is not { } repository || item.IsCurrent)
        {
            return;
        }

        // The picker stays open: cleaning up a few branches in a row is common.
        if (_safelyMerged.Contains(item.Name) && item.PullRequest is { } merged)
        {
            await DeleteMergedAsync(repository, item.Branch, merged);
            await ReloadKeepingAsync(repository, null);
            return;
        }

        var onGitHub = OnGitHub(item.Branch);
        var (confirmed, alsoOnGitHub) = onGitHub is not null
            ? await _dialogs.ConfirmWithOptionAsync(
                $"Delete branch {item.Name}?",
                "This deletes it here. Tick the box to delete it on GitHub too.",
                "Delete",
                $"Also delete it on GitHub ({onGitHub})",
                optionDefault: false,
                dangerous: true)
            : (await _dialogs.ConfirmAsync($"Delete branch {item.Name}?", "This deletes it here. It isn't on GitHub.", "Delete"), false);
        if (!confirmed)
        {
            return;
        }

        if (alsoOnGitHub)
        {
            alsoOnGitHub = await ConfirmDeleteOnGitHubAsync([item.Branch]);
        }

        ShowDeleting([item.Name], alsoOnGitHub);
        await RunAsync(async () =>
        {
            try
            {
                if (await _branches.DeleteAsync(repository, item.Name) == DeleteOutcome.NotMerged)
                {
                    if (!await _dialogs.ConfirmAsync(
                            $"{item.Name} has commits that aren't anywhere else",
                            "They're not merged into another branch or pushed. Deleting the branch loses them " +
                            "(they can still be recovered for a while with git reflog).",
                            "Delete anyway"))
                    {
                        return;
                    }

                    await _branches.DeleteAsync(repository, item.Name, force: true);
                }

                if (alsoOnGitHub)
                {
                    await _branches.DeleteOnRemoteAsync(repository, onGitHub!);
                }

                NoticeRaised?.Invoke(new Notice("Branch deleted", alsoOnGitHub ? $"{item.Name}, here and on GitHub" : item.Name));
            }
            finally
            {
                _deletingOnGitHub.Remove(item.Name);
            }
        });
        await ReloadKeepingAsync(repository, null);
    }

    // Its GitHub branch ("origin/x"), when it's still there.
    private static string? OnGitHub(LocalBranch branch) => branch.Upstream is { } upstream && !branch.UpstreamGone ? upstream : null;

    // Deleting on GitHub goes for everyone (and closes an open pull request), so it's asked a second time.
    // "Keep it on GitHub" still deletes the local branches.
    private async Task<bool> ConfirmDeleteOnGitHubAsync(IReadOnlyList<LocalBranch> branches)
    {
        var upstreams = branches.Select(OnGitHub).OfType<string>().ToList();
        if (upstreams.Count == 0)
        {
            return false;
        }

        var open = branches.Select(branch => _pullRequests.GetValueOrDefault(branch.Name)).OfType<MyGit.GitHub.PullRequests.PullRequestInfo>()
            .Where(pullRequest => pullRequest.IsActive).Select(pullRequest => $"#{pullRequest.Number}").ToList();
        var closes = open.Count switch
        {
            0 => string.Empty,
            1 => $" {open[0]} is still open: GitHub closes it.",
            _ => $" {string.Join(", ", open)} are still open: GitHub closes them.",
        };

        var choice = await _dialogs.ChooseAsync(
            upstreams.Count == 1 ? $"Delete {upstreams[0]} on GitHub?" : $"Delete {upstreams.Count} branches on GitHub?",
            $"{(upstreams.Count == 1 ? "It goes" : "They go")} for everyone, not just here.{closes}",
            ["Delete on GitHub", "Keep it on GitHub"],
            dangerIndex: 0);
        return choice == 0;
    }

    // Its pull request was merged (GitHub squashes, so git can't tell): say so, instead of "commits that aren't anywhere else".
    private async Task DeleteMergedAsync(string repository, LocalBranch branch, MyGit.GitHub.PullRequests.PullRequestInfo pullRequest)
    {
        var onGitHub = OnGitHub(branch) is not null;
        var title = $"Delete {branch.Name}?";
        var message = $"#{pullRequest.Number} was merged into {pullRequest.BaseBranch} on GitHub, so nothing is lost.";
        var (confirmed, alsoOnGitHub) = onGitHub
            ? await _dialogs.ConfirmWithOptionAsync(title, message, "Delete", "Also delete it on GitHub", optionDefault: false, dangerous: true)
            : (await _dialogs.ConfirmAsync(title, message, "Delete"), false);
        if (!confirmed)
        {
            return;
        }

        if (alsoOnGitHub)
        {
            alsoOnGitHub = await ConfirmDeleteOnGitHubAsync([branch]);
        }

        ShowDeleting([branch.Name], alsoOnGitHub);
        await RunAsync(async () =>
        {
            try
            {
                await _branches.DeleteAsync(repository, branch.Name, force: true);
                if (alsoOnGitHub)
                {
                    await _branches.DeleteOnRemoteAsync(repository, branch.Upstream!);
                }

                NoticeRaised?.Invoke(new Notice("Branch deleted", alsoOnGitHub ? $"{branch.Name}, here and on GitHub" : branch.Name));
            }
            finally
            {
                _deletingOnGitHub.Remove(branch.Name);
            }
        });
    }

    /// <summary>The bar's "Clean up…": every merged branch in one card, ticked; Delete removes the ticked ones.</summary>
    [RelayCommand]
    private async Task CleanUpMergedAsync()
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var branches = _all.Local
            .Where(branch => _safelyMerged.Contains(branch.Name) && _pullRequests.ContainsKey(branch.Name))
            .Select(branch => (Branch: branch, PullRequest: _pullRequests[branch.Name]))
            .ToList();
        if (branches.Count == 0)
        {
            return;
        }

        var card = new CleanUpMergedViewModel(branches.Select(item => (item.Branch.Name, item.PullRequest.Number, item.PullRequest.BaseBranch,
            item.Branch.Upstream is not null && !item.Branch.UpstreamGone ? item.Branch.Upstream : null)));
        if (!await _dialogs.ShowCleanUpMergedAsync(card) || card.Result is not { Count: > 0 } chosen)
        {
            return;
        }

        var alsoOnGitHub = card.AlsoOnGitHub && await ConfirmDeleteOnGitHubAsync(
            chosen.Select(row => branches.First(item => item.Branch.Name == row.Name).Branch).ToList());

        // Only here: gone at once. Also on GitHub: faded with "Deleting on GitHub…" until it's gone there.
        ShowLocally(local => local.Where(branch => !chosen.Any(row => row.Name == branch.Name && (!alsoOnGitHub || row.Upstream is null))));
        ShowDeleting(alsoOnGitHub ? chosen.Where(row => row.Upstream is not null).Select(row => row.Name) : [], true);
        await RunAsync(async () =>
        {
            foreach (var row in chosen)
            {
                try
                {
                    await _branches.DeleteAsync(repository, row.Name, force: true);
                    if (alsoOnGitHub && row.Upstream is { } upstream)
                    {
                        await _branches.DeleteOnRemoteAsync(repository, upstream);
                    }
                }
                finally
                {
                    _deletingOnGitHub.Remove(row.Name);
                }

                ShowLocally(local => local.Where(branch => branch.Name != row.Name)); // gone here and there: off the list
            }

            var where = alsoOnGitHub && chosen.Any(row => row.Upstream is not null) ? ", here and on GitHub" : string.Empty;
            NoticeRaised?.Invoke(chosen.Count == 1
                ? new Notice("Merged branch deleted", $"{chosen[0].Name}{where}")
                : new Notice($"{chosen.Count} merged branches deleted", $"{string.Join(", ", chosen.Select(row => row.Name))}{where}"));
        });
        await ReloadKeepingAsync(repository, null);
    }

    // Local branches whose pull request was merged and that have nothing GitHub didn't get (their tip is in what was
    // merged). Not the one you're on, and not one another branch is still stacked on (Sync stack handles those).
    private HashSet<string> _safelyMerged = new(StringComparer.Ordinal);
    private int _mergedGeneration;

    private async Task FindMergedAsync()
    {
        var generation = ++_mergedGeneration;
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var candidates = _all.Local
                .Where(branch => !branch.IsCurrent && _pullRequests.GetValueOrDefault(branch.Name) is { State: MyGit.GitHub.PullRequests.PullRequestState.Merged, HeadSha: not null })
                .ToList();
            if (candidates.Count > 0)
            {
                var parents = await _branches.GetStackParentsAsync(repository);
                foreach (var branch in candidates)
                {
                    if (await _branches.IsContainedInAsync(repository, branch.Name, _pullRequests[branch.Name].HeadSha!))
                    {
                        found.Add(branch.Name);
                    }
                }

                // A branch something else is still stacked on stays (unless that one goes too).
                found.RemoveWhere(name => parents.Any(pair => pair.Value == name && !found.Contains(pair.Key)));
            }
        }
        catch (GitCommandException)
        {
            found.Clear();
        }

        if (generation != _mergedGeneration || repository != _repositoryPath)
        {
            return;
        }

        if (!found.SetEquals(_safelyMerged))
        {
            _safelyMerged = found;
            ApplyFilter();
        }

        MergedCount = found.Count;
    }

    /// <summary>How many of your branches were merged on GitHub and can go (the bar at the top of the picker).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMerged), nameof(MergedText))]
    public partial int MergedCount { get; set; }

    public bool HasMerged => MergedCount > 0;

    public string MergedText => MergedCount == 1 ? "1 branch was merged on GitHub" : $"{MergedCount} branches were merged on GitHub";

    /// <summary>
    /// A switch is showing (the branch it goes to), or showing what's true again (null) because git refused it or
    /// asks first. The window moves its branch name, the Stacks card and the PR button with it, before git is done.
    /// </summary>
    public event Action<string?>? SwitchShowing;

    /// <summary>A switch is running: a refresh now would read git halfway and put the old branch back for a moment.</summary>
    public bool IsSwitching { get; private set; }

    /// <summary>The picker's check mark on <paramref name="branch"/> (the switch shown before git is done).</summary>
    public void ShowCurrent(string? branch)
    {
        _all = _all with { Local = [.. _all.Local.Select(local => local with { IsCurrent = local.Name == branch })] };
        ApplyFilter();
    }

    // Branches (local names, or "origin/x") being deleted on GitHub: their rows stay, faded, until it's done.
    private readonly HashSet<string> _deletingOnGitHub = new(StringComparer.Ordinal);

    // The branch an agent is deleting on GitHub ("origin/x", or "x"), shown like one of yours.
    private string? _agentDeleting;

    private bool IsDeletingOnGitHub(string name) =>
        _deletingOnGitHub.Contains(name) || _agentDeleting is { } agent && (agent == name || agent == $"origin/{name}");

    /// <summary>An agent deletes <paramref name="branch"/> on GitHub (null: done): its row fades with "Deleting on GitHub…".</summary>
    public void ShowAgentDeleting(string? branch)
    {
        if (branch != _agentDeleting)
        {
            _agentDeleting = branch;
            ApplyFilter();
        }
    }

    // Deleting: only here, the rows go at once; also on GitHub, they stay faded with "Deleting on GitHub…" (the reload
    // after it puts back what's true, so one GitHub refused comes back as it was).
    private void ShowDeleting(IEnumerable<string> names, bool alsoOnGitHub)
    {
        var going = names.ToHashSet(StringComparer.Ordinal);
        if (alsoOnGitHub)
        {
            _deletingOnGitHub.UnionWith(going);
            ApplyFilter();
        }
        else
        {
            ShowLocally(local => local.Where(branch => !going.Contains(branch.Name)));
        }
    }

    // A branch action shows in the list at once, before git; the reload after it (ReloadKeepingAsync, or the
    // refresh) puts back what's true, so a refused one comes back.
    private void ShowLocally(Func<IReadOnlyList<LocalBranch>, IEnumerable<LocalBranch>> change)
    {
        _all = _all with { Local = [.. change(_all.Local)] };
        ApplyFilter();
    }

    private async Task SwitchWithAsync(string target, Func<bool, Task<SwitchOutcome>> switchTo)
    {
        if (_repositoryPath is null || _running)
        {
            return;
        }

        ClosePicker();
        IsSwitching = true;
        SwitchShowing?.Invoke(target); // before the picker's fade and git: it reacts at once
        await Task.Delay(Controls.PopupFade.Duration);
        if (_running)
        {
            // Another branch action started during the fade: this switch doesn't run, so nothing stays "switching".
            IsSwitching = false;
            SwitchShowing?.Invoke(null);
            return;
        }

        await RunAsync(async () =>
        {
            var outcome = await switchTo(false);

            if (outcome == SwitchOutcome.NeedsStash)
            {
                SwitchShowing?.Invoke(null); // not switched (yet): the question is asked from where you are
                var choice = await _dialogs.ChooseAsync(
                    $"Your uncommitted changes would be lost by switching to {target}",
                    "Stash them, switch, and bring them back on the new branch. If they clash with that branch, they stay safe in the stash.",
                    ["Stash and switch", "Cancel"]);

                if (choice != 0)
                {
                    return;
                }

                SwitchShowing?.Invoke(target);
                outcome = await switchTo(true);
            }

            if (outcome == SwitchOutcome.Done)
            {
                NoticeRaised?.Invoke(new Notice("Switched branch", $"You're on {target} now"));
            }

            if (outcome == SwitchOutcome.StashConflict)
            {
                MessageRaised?.Invoke($"Switched to {target}. Your uncommitted changes clash with it, so they stayed safe in the stash. " +
                                      "Switch back and bring them back from Stashes in the Changes tab.");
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
        _ = FindMergedAsync();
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
                IsSafelyMerged = _safelyMerged.Contains(branch.Name),
                IsDeleting = IsDeletingOnGitHub(branch.Name) || branch.Upstream is { } upstream && IsDeletingOnGitHub(upstream),
            });
        }

        // All GitHub branches only while searching (some repositories have 9,000+), and at most 50 rows of them:
        // a row each would eat memory every time the dropdown opens. Before searching: up to 8 of yours that
        // aren't on this computer, newest first.
        var searching = FilterText.Trim().Length > 0;
        var matching = searching ? _all.Remote.Where(b => Matches(b.Name)).ToList() : [];
        foreach (var branch in matching.Take(MaxRemoteShown))
        {
            Remote.Add(new RemoteBranchItemViewModel(branch, this) { IsDeleting = IsDeletingOnGitHub(branch.Name) || IsDeletingOnGitHub(branch.LocalName) });
        }

        if (!searching)
        {
            foreach (var branch in _all.Yours.Take(MaxYoursShown))
            {
                Remote.Add(new RemoteBranchItemViewModel(branch, this) { When = branch.LastCommitWhen, IsDeleting = IsDeletingOnGitHub(branch.Name) || IsDeletingOnGitHub(branch.LocalName) });
            }
        }

        var moreOfYours = _all.Yours.Count - MaxYoursShown;
        RemoteCaption = !searching ? (_all.Yours.Count > 0 ? "Yours on GitHub · not on this computer" : string.Empty)
            : matching.Count == 0 ? "On GitHub · no match"
            : matching.Count > MaxRemoteShown ? $"On GitHub · {matching.Count:N0} match, showing {MaxRemoteShown}. Type more to narrow."
            : $"On GitHub · {matching.Count:N0} of {_all.Remote.Count:N0}";
        RemoteHint = searching || _all.Remote.Count == 0 ? string.Empty
            : moreOfYours > 0 ? $"{moreOfYours:N0} more of yours · type to search all {_all.Remote.Count:N0} on GitHub."
            : $"Type to search the {_all.Remote.Count:N0} branches on GitHub.";

        OnPropertyChanged(nameof(HasRemote));
        OnPropertyChanged(nameof(HasRemoteCaption));
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(HasRemoteHint));
        OnPropertyChanged(nameof(HasNoLocalMatch));
    }

    /// <summary>How many GitHub branches the dropdown lists at most (the filter searches them all).</summary>
    private const int MaxRemoteShown = 50;

    /// <summary>How many of your GitHub branches show before searching.</summary>
    internal const int MaxYoursShown = 8;

    public bool HasRemoteCaption => RemoteCaption.Length > 0;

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
            SwitchShowing?.Invoke(null); // it didn't happen: what's true until the refresh below says it all again
            MessageRaised?.Invoke(exception is GitCommandException git ? GitErrorText.Describe(git) : exception.Message);
            if (_repositoryPath is { } repository)
            {
                await ReloadKeepingAsync(repository, null); // rows shown before git (ShowLocally) come back as git has them
            }
        }
        finally
        {
            _running = false;
            IsSwitching = false;
        }

        if (RepositoryChanged is { } handler)
        {
            await handler();
        }
    }
}
