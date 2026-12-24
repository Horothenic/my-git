using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.App.ViewModels.PullRequests;
using MyGit.Core.Branches;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Operations;
using MyGit.Core.PullRequests;
using MyGit.Core.Stacks;
using MyGit.GitHub.PullRequests;

namespace MyGit.App.ViewModels.Stacks;

/// <summary>What the Stacks tab is doing: its button and the cards it touches say so while it runs.</summary>
public enum StackWork
{
    None,

    /// <summary>A quick change (new stack, stack on top, take out): the buttons just wait.</summary>
    Changing,
    Pushing,
    Restacking,
    Syncing,
    UpdatingPullRequests,
    Merging,
}

/// <summary>A stack in the list on the left. Kept across refreshes (only <see cref="Stack"/> changes), so the selection stays.</summary>
public sealed partial class StackItemViewModel(Stack stack) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Summary), nameof(AddOnTopTip))]
    public partial Stack Stack { get; set; } = stack;

    /// <summary>The + on the row.</summary>
    public string AddOnTopTip => $"New branch on top of {Stack.Top.Name}";

    public string Name => Stack.Name;

    public string Summary => $"{Stack.Branches.Count} branches · {(Stack.NeedsRestack ? "needs restack" : "up to date")}";

    /// <summary>"pushing…" under the name while this stack is being worked on (even when another one is selected).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking), nameof(IsNotWorking))]
    public partial string? WorkText { get; set; }

    public bool IsWorking => WorkText is not null;

    public bool IsNotWorking => !IsWorking;
}

/// <summary>One branch card in the selected stack (shown top first).</summary>
public sealed partial class StackBranchViewModel(StackEntry entry, LocalBranch? branch, PullRequestInfo? pullRequest, bool isCurrent, StacksViewModel owner) : ObservableObject
{
    public StackEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    /// <summary>Moves at once when you switch (before git is done); the refresh after confirms it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotCurrent))]
    public partial bool IsCurrent { get; set; } = isCurrent;

    public bool IsNotCurrent => !IsCurrent;

    public PullRequestInfo? PullRequest { get; } = pullRequest;

    public bool HasPullRequest => PullRequest is not null;

    public bool HasChecks => PullRequest is { ChecksText.Length: > 0 };

    public bool HasNoPullRequest => PullRequest is null;

    public string PullRequestBadge => PullRequest?.Badge ?? string.Empty;

    public bool IsPullRequestOpen => PullRequest?.State == PullRequestState.Open;

    public bool IsPullRequestDraft => PullRequest?.State == PullRequestState.Draft;

    public bool IsPullRequestMerged => PullRequest?.State == PullRequestState.Merged;

    public bool IsPullRequestClosed => PullRequest?.State == PullRequestState.Closed;

    public bool NeedsRestack => Entry.NeedsRestack;

    public string RestackText => $"needs restack: {Entry.Parent} changed";

    /// <summary>Merged on GitHub: Sync stack takes it out (restack hints don't apply to it anymore).</summary>
    public bool IsMerged => IsPullRequestMerged;

    public bool ShowsRestack => NeedsRestack && !IsMerged && !IsWorking;

    /// <summary>"pushing", "restacking", ... while the stack's action runs on this branch.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking), nameof(ShowsRestack))]
    public partial string? WorkText { get; set; }

    public bool IsWorking => WorkText is not null;

    // Pushed just now: says so at once, before the refresh reads git again.
    private bool _pushedNow;

    public void ShowPushed()
    {
        _pushedNow = true;
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(NeedsPush));
    }

    /// <summary>e.g. "2 commits · ↑1 to push", "1 commit · not pushed".</summary>
    public string Details
    {
        get
        {
            if (IsMerged)
            {
                return $"merged into {PullRequest!.BaseBranch}: Sync stack removes it";
            }

            var commits = Entry.CommitCount == 1 ? "1 commit" : $"{Entry.CommitCount} commits";
            var push = _pushedNow ? "pushed"
                : branch?.Upstream is null ? "not pushed"
                : branch.UpstreamGone ? "deleted on GitHub"
                : branch.Ahead > 0 && branch.Behind > 0 ? $"↑{branch.Ahead} ↓{branch.Behind}: rewritten, push stack to update GitHub"
                : branch.Ahead > 0 ? $"↑{branch.Ahead} to push"
                : branch.Behind > 0 ? $"↓{branch.Behind} on GitHub"
                : "pushed";
            return $"{commits} · {push}";
        }
    }

    /// <summary>The branch needs pushing (new, or different from GitHub).</summary>
    public bool NeedsPush => !_pushedNow && (branch?.Upstream is null || branch.UpstreamGone || branch.Ahead > 0 || branch.Behind > 0);

    [RelayCommand]
    private Task SwitchAsync() => owner.SwitchToAsync(this);

    [RelayCommand]
    private Task RemoveAsync() => owner.RemoveFromStackAsync(this);

    [RelayCommand]
    private void OpenPullRequest() => owner.OpenPullRequest(this);

    [RelayCommand]
    private Task CopyNameAsync() => owner.CopyBranchNameAsync(Name);
}

/// <summary>
/// The Stacks tab: chains of branches, each built on the one before it. Stack a branch on top,
/// restack after changing a lower one, push the whole stack, and create the PRs (each into the branch below).
/// </summary>
public sealed partial class StacksViewModel : ObservableObject
{
    private readonly StackService _stacks;
    private readonly BranchService _branches;
    private readonly HistoryService _history;
    private readonly PullRequestService _pullRequestService;
    private readonly GitHubStackService _gitHubStacks;

    // GitHub's stack number per bottom pull request (0: in none), so the subtitle doesn't ask GitHub on every refresh.
    private readonly Dictionary<int, int> _gitHubStackOf = [];
    private readonly PullRequestDraftService _drafts;
    private readonly PullRequestsViewModel _pullRequests;
    private readonly BranchesViewModel _branchList;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;

    private string? _repositoryPath;
    private string? _currentBranch;
    private string _trunk = "main";

    // What a restack, push or sync that stopped on a conflict still has to do once the rebase is finished.
    private Func<Task>? _resume;
    private bool _refreshing;
    private bool _resuming;
    private int _showVersion;

    public StacksViewModel(
        StackService stacks,
        BranchService branches,
        HistoryService history,
        PullRequestService pullRequestService,
        GitHubStackService gitHubStacks,
        PullRequestDraftService drafts,
        PullRequestsViewModel pullRequests,
        BranchesViewModel branchList,
        IDialogService dialogs,
        IShellService shell)
    {
        _stacks = stacks;
        _branches = branches;
        _history = history;
        _pullRequestService = pullRequestService;
        _gitHubStacks = gitHubStacks;
        _drafts = drafts;
        _pullRequests = pullRequests;
        _branchList = branchList;
        _dialogs = dialogs;
        _shell = shell;
    }

    public event Action<string>? MessageRaised;

    public event Action<Notice>? NoticeRaised;

    /// <summary>Create PRs made some: their toast, with Open on GitHub.</summary>
    public event Action<PullRequestToast, ToastAction>? PullRequestsCreated;

    /// <summary>Raised after branches moved, so the window refreshes.</summary>
    public event Func<Task>? RepositoryChanged;

    /// <summary>Raised after pushing, so pull requests are asked for again.</summary>
    public event Func<Task>? Pushed;

    public ObservableCollection<StackItemViewModel> Stacks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedTitle), nameof(SelectedSubtitle), nameof(SelectedNeedsRestack),
        nameof(MergedCount), nameof(HasMerged), nameof(MergedText))]
    [NotifyCanExecuteChangedFor(nameof(RestackCommand), nameof(PushStackCommand), nameof(CreatePullRequestsCommand), nameof(SyncStackCommand))]
    public partial StackItemViewModel? SelectedStack { get; set; }

    /// <summary>The selected stack's branches, top first (like they're drawn).</summary>
    public ObservableCollection<StackBranchViewModel> Branches { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestackCommand), nameof(PushStackCommand), nameof(CreatePullRequestsCommand), nameof(StackOnTopCommand), nameof(SyncStackCommand), nameof(NewStackCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>A rebase (or merge, ...) is stopped: stack actions wait for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestackCommand), nameof(PushStackCommand), nameof(CreatePullRequestsCommand), nameof(StackOnTopCommand), nameof(SyncStackCommand), nameof(NewStackCommand))]
    public partial bool IsOperationActive { get; set; }

    /// <summary>What's running (yours, or an agent's), on <see cref="WorkingStack"/>.</summary>
    public StackWork Working { get; private set; }

    /// <summary>The stack <see cref="Working"/> is about.</summary>
    public string? WorkingStack { get; private set; }

    /// <summary>The agent doing it, or null when it's you.</summary>
    public string? WorkingAgent { get; private set; }

    private bool IsWorkOnSelected => WorkingStack is not null && WorkingStack == SelectedStack?.Name;

    // The buttons of the selected stack: "Pushing…", "Restacking…", ...
    public bool IsPushing => Working == StackWork.Pushing && IsWorkOnSelected;

    public bool IsRestacking => Working == StackWork.Restacking && IsWorkOnSelected;

    public bool IsSyncing => Working == StackWork.Syncing && IsWorkOnSelected;

    public bool IsUpdatingPullRequests => Working == StackWork.UpdatingPullRequests && IsWorkOnSelected;

    /// <summary>A restack or sync rewrites the files: the window takes no clicks until it's done. Pushes don't.</summary>
    public bool BlocksWindow => Working is StackWork.Restacking or StackWork.Syncing;

    /// <summary>The working card's title while <see cref="BlocksWindow"/>.</summary>
    public string BlockedTitle
    {
        get
        {
            var what = Working == StackWork.Syncing ? "syncing" : "restacking";
            var stack = WorkingStack ?? "the stack";
            return WorkingAgent is { } agent ? $"{agent} is {what} {stack}…" : $"{char.ToUpperInvariant(what[0])}{what[1..]} {stack}…";
        }
    }

    /// <summary>Next to the title when an agent works on the selected stack: "Claude Code is pushing this stack".</summary>
    public string WorkingCaption => WorkingAgent is { } agent && IsWorkOnSelected && Verb(Working) is { } verb ? $"{agent} is {verb}" : string.Empty;

    public bool HasWorkingCaption => WorkingCaption.Length > 0;

    private static string? Verb(StackWork work) => work switch
    {
        StackWork.Pushing => "pushing this stack",
        StackWork.Restacking => "restacking this stack",
        StackWork.Syncing => "syncing this stack",
        StackWork.UpdatingPullRequests => "updating this stack's pull requests",
        StackWork.Merging => "merging this stack",
        _ => null,
    };

    private static string? ListText(StackWork work) => work switch
    {
        StackWork.Pushing => "pushing…",
        StackWork.Restacking => "restacking…",
        StackWork.Syncing => "syncing…",
        StackWork.UpdatingPullRequests => "updating PRs…",
        StackWork.Merging => "merging…",
        _ => null,
    };

    // Set while what's shown is an agent's (not one of yours).
    private bool _agentWorking;

    /// <summary>
    /// An agent's stack action on the stack holding <paramref name="branch"/> (the current branch when null), or None
    /// when it's done: its button and cards show it, as if you'd pressed it. Yours, if one runs, stays shown.
    /// </summary>
    public void ShowAgentWork(StackWork work, string? branch, string? agent)
    {
        if (work != StackWork.None && (Working == StackWork.None || _agentWorking))
        {
            var on = branch ?? _currentBranch;
            var stack = Stacks.FirstOrDefault(item => on is not null && item.Stack.Contains(on))?.Name;
            if (Working != work || WorkingStack != stack || WorkingAgent != agent)
            {
                _agentWorking = true;
                SetWork(work, stack, agent);
            }
        }
        else if (work == StackWork.None && _agentWorking)
        {
            _agentWorking = false;
            SetWork(StackWork.None, null);
        }
    }

    private void SetWork(StackWork work, string? stack, string? agent = null)
    {
        Working = work;
        WorkingStack = work == StackWork.None ? null : stack;
        WorkingAgent = work == StackWork.None ? null : agent;
        OnPropertyChanged(nameof(Working));
        OnPropertyChanged(nameof(BlocksWindow));
        OnPropertyChanged(nameof(BlockedTitle));
        NotifyWorkShown();
        RestackCommand.NotifyCanExecuteChanged();
        PushStackCommand.NotifyCanExecuteChanged();
        CreatePullRequestsCommand.NotifyCanExecuteChanged();
        StackOnTopCommand.NotifyCanExecuteChanged();
        SyncStackCommand.NotifyCanExecuteChanged();
        NewStackCommand.NotifyCanExecuteChanged();
        AddOnTopCommand.NotifyCanExecuteChanged();
    }

    // The selected stack's buttons and cards, and the list's rows, show what's running.
    private void NotifyWorkShown()
    {
        OnPropertyChanged(nameof(IsPushing));
        OnPropertyChanged(nameof(IsRestacking));
        OnPropertyChanged(nameof(IsSyncing));
        OnPropertyChanged(nameof(IsUpdatingPullRequests));
        OnPropertyChanged(nameof(WorkingCaption));
        OnPropertyChanged(nameof(HasWorkingCaption));

        foreach (var item in Stacks)
        {
            item.WorkText = item.Name == WorkingStack ? ListText(Working) : null;
        }

        var stack = IsWorkOnSelected ? SelectedStack?.Stack : null;
        var order = stack?.Branches.Select(branch => branch.Name).ToList() ?? [];
        var firstToRestack = stack?.Branches.ToList().FindIndex(branch => branch.NeedsRestack) ?? -1;
        var merged = stack is null ? 0 : MergedCount;
        foreach (var card in Branches)
        {
            var index = order.IndexOf(card.Name);
            card.WorkText = stack is null ? null : Working switch
            {
                StackWork.Pushing => card.NeedsPush ? "pushing" : null,
                StackWork.Restacking => firstToRestack >= 0 && index >= firstToRestack ? "restacking" : null,
                StackWork.Syncing => index >= 0 && index < merged ? "removing" : "rebasing",
                StackWork.UpdatingPullRequests => "updating PR",
                StackWork.Merging => card.HasPullRequest ? "merging" : null,
                _ => null,
            };
        }
    }

    /// <summary>How many branches at the bottom of the selected stack are merged on GitHub.</summary>
    public int MergedCount => SelectedStack?.Stack is { } stack
        ? stack.Branches.TakeWhile(branch => _pullRequests.ByBranch.GetValueOrDefault(branch.Name)?.State == PullRequestState.Merged).Count()
        : 0;

    public bool HasMerged => MergedCount > 0;

    /// <summary>e.g. "inventory-model (#14) was merged. Sync stack moves the rest onto main." The confirm card has the details.</summary>
    public string MergedText
    {
        get
        {
            if (SelectedStack?.Stack is not { } stack || MergedCount == 0)
            {
                return string.Empty;
            }

            var merged = stack.Branches.Take(MergedCount).Select(DescribeBranch).ToList();
            return MergedCount == stack.Branches.Count
                ? "Everything was merged. Sync stack deletes the branches."
                : $"{string.Join(" and ", merged)} {(merged.Count == 1 ? "was" : "were")} merged. Sync stack moves the rest onto {stack.Trunk}.";
        }
    }

    public bool HasSelection => SelectedStack is not null;

    /// <summary>The branch stacks start from (GitHub's default branch, else main or master).</summary>
    public string Trunk => _trunk;

    /// <summary>Create PRs only makes sense on GitHub.</summary>
    public bool IsGitHubRepository => _pullRequests.IsGitHubRepository;

    public bool HasStacks => Stacks.Count > 0;

    public bool HasNoStacks => !HasStacks;

    public string SelectedTitle => SelectedStack?.Name ?? string.Empty;

    public string SelectedSubtitle => SelectedStack is null ? string.Empty
        : GitHubStackNumber is { } number ? $"onto {SelectedStack.Stack.Trunk} · stack #{number} on GitHub"
        : $"onto {SelectedStack.Stack.Trunk}";

    /// <summary>The selected stack's number on GitHub, when its pull requests are linked as a GitHub stack.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSubtitle), nameof(CanMergeOnGitHub), nameof(MergeOnGitHubTip))]
    [NotifyCanExecuteChangedFor(nameof(MergeOnGitHubCommand))]
    public partial int? GitHubStackNumber { get; set; }

    // The top branch's open pull request: merging it on GitHub merges the whole (GitHub) stack.
    private PullRequestInfo? TopPullRequest =>
        SelectedStack?.Stack is { } stack && _pullRequests.ByBranch.GetValueOrDefault(stack.Top.Name) is { IsActive: true } pullRequest ? pullRequest : null;

    /// <summary>Merge on GitHub shows when the stack is a GitHub stack and its top branch has an open PR.</summary>
    public bool CanMergeOnGitHub => GitHubStackNumber is not null && TopPullRequest is not null;

    public string MergeOnGitHubTip => TopPullRequest is { } top
        ? $"Opens #{top.Number}, the top of the stack, on GitHub. Merging it there merges the whole stack into {SelectedStack?.Stack.Trunk}, bottom first."
        : string.Empty;

    /// <summary>Opens the top pull request on GitHub, where merging it merges every PR below it too.</summary>
    [RelayCommand(CanExecute = nameof(CanMergeOnGitHub))]
    private void MergeOnGitHub()
    {
        if (TopPullRequest is { } top)
        {
            _shell.OpenUrl(top.Url);
        }
    }

    public bool SelectedNeedsRestack => SelectedStack?.Stack.NeedsRestack == true;

    /// <summary>Under the stack: what Restack would do, or that all is in place.</summary>
    public string Hint => SelectedStack?.Stack is not { } stack ? string.Empty
        : stack.NeedsRestack
            ? $"Restack replays the branches above {stack.Branches.First(branch => branch.NeedsRestack).Parent} onto its new version. A conflict stops it in the usual status bar; after Continue it picks up the rest."
            : "Every branch sits on the one below it. Push stack sends them all to GitHub.";

    /// <summary>Re-reads the stacks. Call on every window refresh (local git only, no network).</summary>
    private int _refreshGeneration;

    public async Task RefreshAsync(string? repositoryPath, string? currentBranch, bool operationActive)
    {
        var repositoryChanged = repositoryPath != _repositoryPath;
        _repositoryPath = repositoryPath;
        _currentBranch = currentBranch;
        IsOperationActive = operationActive;

        if (repositoryChanged)
        {
            _resume = null;
        }

        if (repositoryPath is null)
        {
            Stacks.Clear();
            Branches.Clear();
            SelectedStack = null;
            NotifyListChanged();
            return;
        }

        // Refreshes can overlap (a push's own one, and one the file watcher started while git was still writing):
        // only the newest one's view of the stacks is shown, so an older read can't land last and look stale.
        var generation = ++_refreshGeneration;
        try
        {
            var trunk = await _stacks.GetTrunkAsync(repositoryPath);
            var stacks = await _stacks.GetStacksAsync(repositoryPath);
            if (generation != _refreshGeneration)
            {
                return;
            }

            _trunk = trunk;
            var selectedName = SelectedStack?.Name;

            _refreshing = true;
            if (Stacks.Select(item => item.Name).SequenceEqual(stacks.Select(stack => stack.Name)))
            {
                // Same stacks: update them in place, so the list (and its selection) doesn't flicker.
                for (var index = 0; index < stacks.Count; index++)
                {
                    Stacks[index].Stack = stacks[index];
                }
            }
            else
            {
                Stacks.Clear();
                foreach (var stack in stacks)
                {
                    Stacks.Add(new StackItemViewModel(stack));
                }
            }

            // Keep the selection; else pick the stack you're on, else the first.
            SelectedStack = Stacks.FirstOrDefault(item => item.Name == selectedName)
                            ?? Stacks.FirstOrDefault(item => currentBranch is not null && item.Stack.Contains(currentBranch))
                            ?? Stacks.FirstOrDefault();
            _refreshing = false;
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(SelectedSubtitle));
            await ShowBranchesAsync();
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke(exception.Result.StandardError.Trim());
        }

        NotifyListChanged();
        OnPropertyChanged(nameof(IsGitHubRepository));

        // The rebase that stopped a restack (or push, or sync) is finished: carry on with the rest.
        if (!operationActive && _resume is { } resume)
        {
            _resume = null;
            _resuming = true;
            try
            {
                await resume();
            }
            finally
            {
                _resuming = false;
            }
        }
    }

    /// <summary>
    /// Called when a stopped rebase ends. After Abort the restack must not start again by itself;
    /// after Continue the next refresh carries on with the rest of the stack.
    /// </summary>
    public void OnOperationEnded(bool aborted)
    {
        if (aborted)
        {
            _resume = null;
        }
    }

    partial void OnSelectedStackChanged(StackItemViewModel? value)
    {
        NotifyWorkShown();
        if (!_refreshing)
        {
            _ = ShowBranchesAsync();
        }
    }

    /// <summary>A new branch on top of the checked-out one (starts a stack on the trunk or a plain branch).</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    public async Task StackOnTopAsync()
    {
        if (_repositoryPath is not { } repository || _currentBranch is not { } current)
        {
            MessageRaised?.Invoke("Switch to a branch first: you're not on one.");
            return;
        }

        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            $"Stack a branch on {current}",
            current == _trunk
                ? $"Starts a new stack on {_trunk}. Your uncommitted changes come along."
                : $"Builds on {current}: its pull request will go into {current}. Your uncommitted changes come along.",
            "feature/next-step",
            "Create and switch",
            name => _history.ValidateBranchNameAsync(repository, name),
            SpacesToDashes: true));

        if (answer is not null)
        {
            ShowNewOnTop(answer.Name, current);
            await RunAsync(async () =>
            {
                await _stacks.CreateOnTopAsync(repository, answer.Name, _trunk);
                NoticeRaised?.Invoke(new Notice("Branch created", $"{answer.Name}, on top of {current}"));
            });
        }
    }

    /// <summary>The + on a stack in the list: a new branch on that stack's top branch (switches to it).</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task AddOnTopAsync(StackItemViewModel? item)
    {
        if (_repositoryPath is not { } repository || item?.Stack is not { } stack)
        {
            return;
        }

        var top = stack.Top.Name;
        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            $"New branch on {top}",
            $"Goes on top of {stack.Name}: its pull request will go into {top}. Your uncommitted changes come along.",
            "feature/next-step",
            "Create and switch",
            name => _history.ValidateBranchNameAsync(repository, name),
            SpacesToDashes: true));

        if (answer is not null)
        {
            ShowNewOnTop(answer.Name, top);
            await RunAsync(async () =>
            {
                await _stacks.CreateOnTopAsync(repository, answer.Name, _trunk, onto: top);
                NoticeRaised?.Invoke(new Notice("Branch created", $"{answer.Name}, on top of {top}"));
            });
        }
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private Task RestackAsync() => RestackSelectedAsync(then: null);

    /// <summary>Restacks if needed, then pushes every branch (new ones published, the rest force-pushed with lease).</summary>
    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private Task PushStackAsync() =>
        SelectedStack?.Stack.NeedsRestack == true ? RestackSelectedAsync(then: () => PushSelectedAsync()) : PushSelectedAsync();

    /// <summary>
    /// After the bottom pull request(s) were merged on GitHub: rebases the rest onto the trunk without their commits,
    /// removes the merged branches, then pushes, points the new bottom's PR at the trunk and updates the stack lists.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private async Task SyncStackAsync()
    {
        if (SelectedStack?.Stack is not { } stack || _repositoryPath is not { } repository || MergedCount is var count && count == 0)
        {
            return;
        }

        var merged = stack.Branches.Take(count).ToList();
        var rest = stack.Branches.Skip(count).ToList();
        var steps = rest.Count == 0
            ? $"• Deletes {Join(merged)}, here and on GitHub (their changes are in {stack.Trunk})\n• Moves you to {stack.Trunk} if you're on one of them"
            : $"• Rebases {Join(rest)} onto {stack.Trunk}, leaving out {Join(merged)}'s commits (they're in {stack.Trunk} now)\n" +
              $"• Deletes {Join(merged)}, here and on GitHub\n" +
              $"• Pushes the rewritten branches (force with lease), points {DescribeBranch(rest[0])} at {stack.Trunk}, and updates the stack list in each pull request\n\n" +
              "A conflict stops it in the usual way; after Continue it carries on.";

        if (!await _dialogs.ConfirmAsync($"Sync {stack.Name} after the merge?", steps, "Sync stack"))
        {
            return;
        }

        // Every PR of the stack, bottom first, for the stack lists; the merged ones get struck through.
        var numbers = stack.Branches.Select(branch => _pullRequests.ByBranch.GetValueOrDefault(branch.Name)?.Number).OfType<int>().ToList();
        var mergedNumbers = merged.Select(branch => _pullRequests.ByBranch.GetValueOrDefault(branch.Name)?.Number).OfType<int>().ToHashSet();
        var bottom = rest.FirstOrDefault()?.Name;

        var outcome = RebaseOutcome.UpToDate;
        await RunAsync(async () => outcome = await _stacks.SyncMergedAsync(repository, stack, count, _currentBranch, autoStash: true), StackWork.Syncing);

        switch (outcome)
        {
            case RebaseOutcome.Conflict or RebaseOutcome.Stopped when bottom is not null:
                _resume = async () =>
                {
                    if (SelectStackWith(bottom))
                    {
                        await RestackSelectedAsync(then: () => FinishSyncAsync(bottom, stack.Trunk, numbers, mergedNumbers));
                    }
                };
                MessageRaised?.Invoke("Syncing stopped on a conflict. Resolve it under Conflicts and press Continue: the rest of the stack follows, then it's pushed.");
                break;
            case RebaseOutcome.Done when bottom is not null:
                await FinishSyncAsync(bottom, stack.Trunk, numbers, mergedNumbers);
                break;
            case RebaseOutcome.UpToDate when bottom is null:
                NoticeRaised?.Invoke(new Notice("Stack cleaned up", $"Everything in {stack.Name} was merged into {stack.Trunk}"));
                break;
        }
    }

    /// <summary>
    /// Creates the missing pull requests one by one, bottom first, each in the usual dialog (into the branch below,
    /// with the repo's template), then adds the stack list to every PR's description. Pushes the stack first when
    /// GitHub doesn't have all of it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnSelection))]
    private async Task CreatePullRequestsAsync()
    {
        if (SelectedStack?.Stack is not { } stack || _repositoryPath is not { } repository)
        {
            return;
        }

        if (_pullRequests.Repository is not { } gitHub)
        {
            MessageRaised?.Invoke("This repository isn't on GitHub.");
            return;
        }

        if (!_pullRequests.IsSignedIn && !await _dialogs.ShowSignInAsync())
        {
            return;
        }

        var missing = stack.Branches.Where(branch => _pullRequests.ByBranch.GetValueOrDefault(branch.Name)?.IsActive != true).ToList();
        if (missing.Count == 0 && !await _dialogs.ConfirmAsync(
                "Update the stack on GitHub?",
                "Every branch already has a pull request. This links them as a stack on GitHub (adding any that aren't in it yet) and refreshes the stack list at the end of their descriptions.",
                "Update"))
        {
            return;
        }

        // GitHub needs every branch before a PR can be opened from it.
        if (Branches.Any(branch => branch.NeedsPush) || stack.NeedsRestack)
        {
            await PushStackAsync(); // stopped on a conflict? It pushes after Continue; press Create PRs again then.
            if (SelectedStack?.Stack is not { } pushedStack || pushedStack.NeedsRestack || Branches.Any(branch => branch.NeedsPush))
            {
                return; // the push said what went wrong
            }

            stack = pushedStack;
        }

        var created = new Dictionary<string, PullRequestInfo>(StringComparer.Ordinal);
        var commitCounts = new Dictionary<string, string>(StringComparer.Ordinal); // "1 commit", for the toast
        var templates = await _drafts.FindTemplatesAsync(repository, $"origin/{_trunk}");
        var position = 0;
        IReadOnlyList<MyGit.GitHub.PullRequests.ReviewerCandidate> keepReviewers = []; // the next PR starts with the last one's reviewers

        foreach (var branch in missing)
        {
            position++;
            var head = branch.Name;
            var dialog = new CreatePullRequestViewModel(
                head,
                [new BaseSuggestion(branch.Parent, "the branch below in the stack", null)],
                [branch.Parent],
                loadDraft: async _ => (
                    // this branch's own commits, not the checked-out branch's (that's usually the top of the stack)
                    await _drafts.GetCommitSubjectsAsync(repository, branch.Parent == _trunk ? $"origin/{_trunk}" : branch.Parent, head),
                    templates),
                create: (@base, title, body, draft) => _pullRequestService.CreateAsync(gitHub, head, @base, title, body, draft))
            {
                Heading = missing.Count == 1 ? $"Pull request for {head}" : $"Pull request {position} of {missing.Count}: {head}",
                CanSkip = missing.Count > 1,
            };

            _pullRequests.PrepareAssignment(dialog, gitHub, keepReviewers);
            await dialog.LoadAsync();
            var made = await _dialogs.ShowCreatePullRequestAsync(dialog);
            if (made && dialog.Created is { } pullRequest)
            {
                created[head] = pullRequest;
                commitCounts[head] = dialog.CommitSummary;
                keepReviewers = dialog.Reviewers.Selected.ToList();
                _pullRequests.ReportAssignmentProblems(pullRequest, await _pullRequests.ApplyAssignmentAsync(dialog, gitHub, pullRequest));
            }
            else if (!dialog.Skipped)
            {
                break; // Cancel stops here; the PRs made so far still get their stack list
            }
        }

        await RunAsync(async () =>
        {
            // The stack list in every description, with this PR in bold.
            var numbers = stack.Branches
                .Select(branch => created.GetValueOrDefault(branch.Name) ?? _pullRequests.ByBranch.GetValueOrDefault(branch.Name))
                .Where(pullRequest => pullRequest?.IsActive == true)
                .Select(pullRequest => pullRequest!.Number)
                .ToList();

            for (var index = 0; index < numbers.Count; index++)
            {
                var body = await _pullRequestService.GetBodyAsync(gitHub, numbers[index]);
                var updated = StackDescription.Apply(body, StackDescription.Section(stack.Trunk, numbers, index));
                if (updated != (body ?? string.Empty).ReplaceLineEndings("\n"))
                {
                    await _pullRequestService.UpdateBodyAsync(gitHub, numbers[index], updated);
                }
            }

            var linked = await LinkOnGitHubAsync(gitHub, stack, created);
            if (created.Count == 0)
            {
                NoticeRaised?.Invoke(new Notice("Stack list updated", $"In {numbers.Count} pull requests{linked}"));
            }
            else
            {
                ShowCreated(stack, created, commitCounts);
            }

            AskGitHubAgain(); // so the badges show the new PRs
        }, StackWork.UpdatingPullRequests);
    }

    // The "Pull request created" toast: bottom first, like the stack; its button opens the top one.
    private void ShowCreated(Stack stack, Dictionary<string, PullRequestInfo> created, Dictionary<string, string> commitCounts)
    {
        var made = stack.Branches.Where(branch => created.ContainsKey(branch.Name)).Select(branch => (Branch: branch, PullRequest: created[branch.Name])).ToList();
        var rows = made.Select(item => new PullRequestToastRow(item.PullRequest.Number, item.PullRequest.Title,
            new ToastAction("Open", () => _shell.OpenUrl(item.PullRequest.Url)))).ToList();
        var top = made[^1];
        var stackNumber = GitHubStackNumber;

        var toast = made.Count == 1
            ? new PullRequestToast(
                "Pull request created",
                string.Join(" · ", new[] { $"#{top.PullRequest.Number}", commitCounts.GetValueOrDefault(top.Branch.Name) ?? string.Empty }.Where(part => part.Length > 0)),
                rows,
                $"into {top.Branch.Parent}",
                stackNumber is { } number ? $"stack #{number}" : null)
            : new PullRequestToast(
                $"{made.Count} pull requests created",
                stackNumber is { } linkedNumber ? $"linked as stack #{linkedNumber}" : string.Empty,
                rows,
                null,
                stack.Name);

        PullRequestsCreated?.Invoke(toast, new ToastAction("Open on GitHub", () => _shell.OpenUrl(top.PullRequest.Url)));
    }

    // Makes the stack's pull requests a stack on GitHub too: creates it, or adds the new ones on top of the one GitHub has.
    // Only the run from the bottom up without a gap counts (GitHub chains each PR onto the one below). Returns what it
    // did, for the end of the notice ("" when nothing); a refusal from GitHub is its own message, the PRs stay made.
    private async Task<string> LinkOnGitHubAsync(GitHubRepositoryId gitHub, Stack stack, IReadOnlyDictionary<string, PullRequestInfo> created)
    {
        var wanted = stack.Branches
            .Select(branch => created.GetValueOrDefault(branch.Name) ?? _pullRequests.ByBranch.GetValueOrDefault(branch.Name))
            .TakeWhile(pullRequest => pullRequest?.IsActive == true)
            .Select(pullRequest => pullRequest!.Number)
            .ToList();
        if (wanted.Count == 0)
        {
            return string.Empty;
        }

        try
        {
            GitHubStack? existing = null;
            foreach (var number in wanted)
            {
                if ((existing = await _gitHubStacks.FindAsync(gitHub, number)) is not null)
                {
                    break;
                }
            }

            GitHubStack? result;
            var said = string.Empty;
            switch (StackLink.Plan(wanted, existing))
            {
                case StackLink.Create create:
                    result = await _gitHubStacks.CreateAsync(gitHub, create.PullRequests);
                    said = $", linked as stack #{result.Number} on GitHub";
                    break;
                case StackLink.Add add:
                    result = await _gitHubStacks.AddAsync(gitHub, add.Stack, add.PullRequests);
                    said = $", added {string.Join(", ", add.PullRequests.Select(number => $"#{number}"))} to stack #{add.Stack} on GitHub";
                    break;
                case StackLink.Mismatch mismatch:
                    MessageRaised?.Invoke($"#{wanted[0]} is in stack #{mismatch.Stack} on GitHub, which holds other pull requests than this stack, so it was left as it is.");
                    result = existing;
                    break;
                default:
                    result = existing;
                    break;
            }

            _gitHubStackOf[wanted[0]] = result?.Number ?? 0;
            GitHubStackNumber = result?.Number;
            return said;
        }
        catch (PullRequestException exception)
        {
            MessageRaised?.Invoke(exception.Message);
            return string.Empty;
        }
    }

    // The subtitle's "stack #N on GitHub": asks GitHub once per bottom PR, quietly (no sign-in, no network: no number).
    private async Task ShowGitHubStackAsync(Stack stack)
    {
        var bottom = stack.Branches.Select(branch => _pullRequests.ByBranch.GetValueOrDefault(branch.Name)).FirstOrDefault(pullRequest => pullRequest?.IsActive == true);
        if (bottom is null || _pullRequests.Repository is not { } gitHub || !_pullRequests.IsSignedIn)
        {
            GitHubStackNumber = null;
            return;
        }

        if (!_gitHubStackOf.TryGetValue(bottom.Number, out var number))
        {
            try
            {
                number = (await _gitHubStacks.FindAsync(gitHub, bottom.Number))?.Number ?? 0;
                _gitHubStackOf[bottom.Number] = number;
            }
            catch (Exception exception) when (exception is PullRequestException or HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
            {
                number = 0;
            }
        }

        if (SelectedStack?.Stack.Name == stack.Name)
        {
            GitHubStackNumber = number == 0 ? null : number;
        }
    }

    /// <summary>"New stack from existing branches": pick the top, confirm the branches below it.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task NewStackAsync()
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var stacked = Stacks.SelectMany(item => item.Stack.Branches.Select(branch => branch.Name)).ToHashSet(StringComparer.Ordinal);
        var branches = (await _branches.ListAsync(repository)).Local
            .Select(branch => branch.Name)
            .Where(name => name != _trunk && !stacked.Contains(name))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (branches.Count == 0)
        {
            MessageRaised?.Invoke("Every branch is already in a stack (or there's only the trunk).");
            return;
        }

        var dialog = new NewStackViewModel(_trunk, branches, _currentBranch, top => _stacks.FindCandidatesAsync(repository, top, _trunk));
        if (!await _dialogs.ShowNewStackAsync(dialog) || dialog.Result is not { Count: > 0 } chain)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _stacks.CreateStackAsync(repository, _trunk, chain);
            NoticeRaised?.Invoke(new Notice($"Stack of {chain.Count} branches created", $"{_trunk} → {string.Join(" → ", chain)}"));
        });
        SelectStackWith(chain[0]);
    }

    /// <summary>A branch is being created and switched to from here: the window shows it before git is done.</summary>
    public event Action<string?>? BranchShowing;

    /// <summary>Creating and switching to a branch: a refresh now would read git halfway.</summary>
    public bool IsSwitching { get; private set; }

    // "Stack on top" / "+": the new card shows on top of the stack shown (when it's that stack), as the current one.
    private void ShowNewOnTop(string name, string onto)
    {
        if (Branches.FirstOrDefault()?.Name == onto)
        {
            Branches.Insert(0, new StackBranchViewModel(new StackEntry(name, onto, null, 0, false), null, null, false, this));
        }

        IsSwitching = true;
        BranchShowing?.Invoke(name); // marks the card, the toolbar and the PR button (Stacks.ShowCurrent among them)
    }

    public Task SwitchToAsync(StackBranchViewModel branch) => _branchList.SwitchToAsync(branch.Name);

    public async Task RemoveFromStackAsync(StackBranchViewModel branch)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        if (await _dialogs.ConfirmAsync(
                $"Take {branch.Name} out of its stack?",
                "The branch and its commits stay. My Git just stops treating it as part of the stack; the branch above it (if any) then builds on the one below.",
                "Take out"))
        {
            Branches.Remove(branch); // at once; the refresh after it has git's view (it comes back if that failed)
            await RunAsync(() => _stacks.RemoveAsync(repository, branch.Name));
        }
    }

    internal Task CopyBranchNameAsync(string name) => _shell.CopyTextAsync(name);

    public void OpenPullRequest(StackBranchViewModel branch)
    {
        if (branch.PullRequest is { } pullRequest)
        {
            _shell.OpenUrl(pullRequest.Url);
        }
    }

    private bool CanAct() => !IsBusy && !IsOperationActive && Working == StackWork.None;

    private bool CanActOnSelection() => CanAct() && SelectedStack is not null;

    /// <summary>
    /// Restacks the selected stack; once it's in place, runs <paramref name="then"/> (push, finish a sync).
    /// On a conflict both pick up after Continue.
    /// </summary>
    private async Task RestackSelectedAsync(Func<Task>? then)
    {
        if (SelectedStack?.Stack is not { } stack || _repositoryPath is not { } repository)
        {
            return;
        }

        var outcome = RebaseOutcome.UpToDate;
        await RunAsync(async () =>
        {
            outcome = await _stacks.RestackAsync(repository, stack, _currentBranch, autoStash: true);
            switch (outcome)
            {
                case RebaseOutcome.Done when then is null:
                    NoticeRaised?.Invoke(new Notice("Restacked", stack.Name));
                    break;
                case RebaseOutcome.UpToDate when then is null && !_resuming: // after Continue, "Rebase finished" already says it
                    NoticeRaised?.Invoke(new Notice("Already in place", $"{stack.Name} needs no restack"));
                    break;
                case RebaseOutcome.Conflict:
                case RebaseOutcome.Stopped:
                    var member = stack.Branches[^1].Name;
                    _resume = async () =>
                    {
                        if (SelectStackWith(member))
                        {
                            await RestackSelectedAsync(then);
                        }
                    };
                    MessageRaised?.Invoke(then is not null
                        ? "Restacking stopped on a conflict. Resolve it under Conflicts and press Continue: the rest of the stack follows, then it's pushed."
                        : "Restacking stopped on a conflict. Resolve it under Conflicts and press Continue: the rest of the stack follows.");
                    break;
            }
        }, StackWork.Restacking);

        if (outcome is RebaseOutcome.Done or RebaseOutcome.UpToDate && then is not null)
        {
            await then();
        }
    }

    // Pushes every branch of the selected stack. Returns true when it went up.
    private async Task<bool> PushSelectedAsync()
    {
        if (SelectedStack?.Stack is not { } stack || _repositoryPath is not { } repository)
        {
            return false;
        }

        // Every branch already matches GitHub: say so, instead of "Pushed 3 branches" for a push that sent nothing.
        if (Branches.Count == stack.Branches.Count && Branches.All(branch => !branch.NeedsPush))
        {
            NoticeRaised?.Invoke(new Notice("Already up to date", $"{stack.Name} is the same on GitHub"));
            return true;
        }

        var pushed = false;
        await RunAsync(async () =>
        {
            var result = await _stacks.PushAsync(repository, stack);
            if (!result.Succeeded)
            {
                var error = result.StandardError.Trim().Split('\n').LastOrDefault(line => line.Trim().Length > 0) ?? "the push failed";
                MessageRaised?.Invoke(error.Contains("stale info", StringComparison.OrdinalIgnoreCase) || error.Contains("rejected", StringComparison.OrdinalIgnoreCase)
                    ? "GitHub has commits on one of these branches that you haven't fetched, so nothing was pushed. Fetch, check them, then push again."
                    : $"Nothing was pushed: {error}");
                return;
            }

            pushed = true;
            foreach (var card in Branches)
            {
                card.ShowPushed(); // at once: the refresh after it reads git, GitHub's pull requests come in the background
            }

            NoticeRaised?.Invoke(new Notice("Stack pushed", $"{stack.Branches.Count} branches of {stack.Name}"));
            AskGitHubAgain();
        }, StackWork.Pushing);

        return pushed;
    }

    // The GitHub side of a sync, once the rest of the stack is rebased: push, retarget the new bottom's PR, update the stack lists.
    private async Task FinishSyncAsync(string bottom, string trunk, List<int> numbers, IReadOnlySet<int> mergedNumbers)
    {
        if (!SelectStackWith(bottom) || !await PushSelectedAsync())
        {
            return;
        }

        if (_pullRequests.Repository is not { } gitHub || SelectedStack?.Stack is not { } stack)
        {
            return;
        }

        await RunAsync(async () =>
        {
            if (_pullRequests.ByBranch.GetValueOrDefault(bottom) is { IsActive: true } bottomPullRequest && bottomPullRequest.BaseBranch != trunk)
            {
                await _pullRequestService.UpdateBaseAsync(gitHub, bottomPullRequest.Number, trunk);
            }

            foreach (var branch in stack.Branches)
            {
                if (_pullRequests.ByBranch.GetValueOrDefault(branch.Name) is not { IsActive: true } pullRequest || numbers.IndexOf(pullRequest.Number) is var index && index < 0)
                {
                    continue;
                }

                var body = await _pullRequestService.GetBodyAsync(gitHub, pullRequest.Number);
                var updated = StackDescription.Apply(body, StackDescription.Section(trunk, numbers, index, mergedNumbers));
                if (updated != (body ?? string.Empty).ReplaceLineEndings("\n"))
                {
                    await _pullRequestService.UpdateBodyAsync(gitHub, pullRequest.Number, updated);
                }
            }

            NoticeRaised?.Invoke(new Notice("Stack synced", $"{stack.Name} is on {trunk}, pushed, and its pull requests updated"));
            AskGitHubAgain();
        }, StackWork.UpdatingPullRequests);
    }

    private bool SelectStackWith(string branch)
    {
        if (Stacks.FirstOrDefault(item => item.Stack.Contains(branch)) is not { } item)
        {
            return false;
        }

        SelectedStack = item;
        return true;
    }

    private string DescribeBranch(StackEntry branch) =>
        _pullRequests.ByBranch.GetValueOrDefault(branch.Name) is { } pullRequest ? $"{branch.Name} (#{pullRequest.Number})" : branch.Name;

    private static string Join(IEnumerable<StackEntry> branches) => string.Join(", ", branches.Select(branch => branch.Name));

    /// <summary>A switch to <paramref name="branch"/> started: its card is the current one now, without asking git.</summary>
    public void ShowCurrent(string? branch)
    {
        _currentBranch = branch;
        foreach (var card in Branches)
        {
            card.IsCurrent = card.Name == branch;
        }
    }

    // Refreshes can overlap; only the latest one fills in the cards.
    private async Task ShowBranchesAsync()
    {
        var version = ++_showVersion;
        var cards = new List<StackBranchViewModel>();

        if (SelectedStack?.Stack is { } stack && _repositoryPath is { } repository)
        {
            var local = (await _branches.ListAsync(repository)).Local.ToDictionary(branch => branch.Name);
            cards.AddRange(stack.Branches.Reverse().Select(entry => new StackBranchViewModel(
                entry, local.GetValueOrDefault(entry.Name), _pullRequests.ByBranch.GetValueOrDefault(entry.Name), entry.Name == _currentBranch, this)));
        }

        if (version != _showVersion)
        {
            return;
        }

        Branches.Clear();
        foreach (var card in cards)
        {
            Branches.Add(card);
        }

        NotifyWorkShown();

        if (SelectedStack?.Stack is { } shown)
        {
            _ = ShowGitHubStackAsync(shown);
        }
        else
        {
            GitHubStackNumber = null;
        }

        // The top's PR may be new (or merged) even when the GitHub stack's number didn't change.
        OnPropertyChanged(nameof(CanMergeOnGitHub));
        OnPropertyChanged(nameof(MergeOnGitHubTip));
        MergeOnGitHubCommand.NotifyCanExecuteChanged();

        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(SelectedNeedsRestack));
        OnPropertyChanged(nameof(MergedCount));
        OnPropertyChanged(nameof(HasMerged));
        OnPropertyChanged(nameof(MergedText));
    }

    // The pull requests are asked for again in the background: the stack's buttons don't wait for GitHub's answer.
    private void AskGitHubAgain()
    {
        if (Pushed is { } pushed)
        {
            _ = AskAsync(pushed);
        }

        async Task AskAsync(Func<Task> ask)
        {
            try
            {
                await ask();
            }
            catch (Exception exception) when (exception is GitCommandException or PullRequestException or Octokit.ApiException or HttpRequestException or InvalidOperationException)
            {
                // The badges stay as they were until the next refresh asks again.
            }
        }
    }

    private void NotifyListChanged()
    {
        OnPropertyChanged(nameof(HasStacks));
        OnPropertyChanged(nameof(HasNoStacks));
        OnPropertyChanged(nameof(Hint));
    }

    private async Task RunAsync(Func<Task> action, StackWork work = StackWork.Changing)
    {
        IsBusy = true;
        SetWork(work, SelectedStack?.Name);
        try
        {
            await action();
        }
        catch (Exception exception) when (_pullRequestService.HandleRejected(exception))
        {
            MessageRaised?.Invoke(MyGit.GitHub.Accounts.AccountManager.RejectedMessage);
        }
        catch (Exception exception) when (exception is GitCommandException or InvalidOperationException or PullRequestException or Octokit.ApiException or HttpRequestException)
        {
            MessageRaised?.Invoke(exception is GitCommandException git ? GitErrorText.Describe(git) : exception.Message);
        }
        finally
        {
            IsBusy = false;
            IsSwitching = false;
            SetWork(StackWork.None, null);
        }

        if (RepositoryChanged is { } handler)
        {
            await handler();
        }
    }
}
