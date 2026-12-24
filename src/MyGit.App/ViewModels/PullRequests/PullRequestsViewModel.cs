using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.Core.PullRequests;
using MyGit.Core.Repositories;
using MyGit.GitHub.PullRequests;

namespace MyGit.App.ViewModels.PullRequests;

/// <summary>
/// The pull request button in the toolbar: creates a pull request (pushes first, then opens the dialog),
/// or opens the branch's pull request on GitHub (the icon is then colored by its state).
/// GitHub is asked on open, branch switch, fetch, push and after creating; in the background only after a background fetch (a setting).
/// </summary>
public sealed partial class PullRequestsViewModel : ObservableObject
{
    private readonly PullRequestService _pullRequests;
    private readonly PullRequestDetailsService _details;
    private readonly PullRequestDraftService _drafts;
    private readonly BaseBranchFinder _baseFinder;
    private readonly RepositoryService _repositories;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly MyGit.Core.Settings.AppSettingsStore _settings;

    // Who can review, per repository: asked once per run (it only changes when people join or leave).
    private readonly Dictionary<GitHubRepositoryId, Task<IReadOnlyList<ReviewerCandidate>>> _reviewerCandidates = [];

    private string? _repositoryPath;
    private GitHubRepositoryId? _repository;
    private RepositoryBranches? _branches;
    private IReadOnlyDictionary<string, PullRequestInfo> _byBranch = new Dictionary<string, PullRequestInfo>();

    // A PR handed over to GitHub's page ("Finish on GitHub"): GitHub is asked again on each refresh until it shows up.
    private string? _finishingOnGitHub;

    // What the dialog said to do once that PR exists: GitHub's page can't take reviewers, so they're asked after.
    private (IReadOnlyList<ReviewerCandidate> Reviewers, bool AssignToMe)? _finishingAssignment;

    public PullRequestsViewModel(
        PullRequestService pullRequests,
        PullRequestDetailsService details,
        PullRequestDraftService drafts,
        BaseBranchFinder baseFinder,
        RepositoryService repositories,
        IDialogService dialogs,
        IShellService shell,
        MyGit.Core.Settings.AppSettingsStore settings)
    {
        _settings = settings;
        _pullRequests = pullRequests;
        _details = details;
        _drafts = drafts;
        _baseFinder = baseFinder;
        _repositories = repositories;
        _dialogs = dialogs;
        _shell = shell;
    }

    /// <summary>Pushes (or publishes) the current branch if needed; true when GitHub has all of it. Set by the window (the Push button's logic).</summary>
    public Func<Task<bool>>? EnsurePushed { get; set; }

    /// <summary>Raised with every branch's pull request after GitHub was asked (for the badges in the Branch dropdown).</summary>
    public event Action<IReadOnlyDictionary<string, PullRequestInfo>>? PullRequestsChanged;

    /// <summary>Raised with a short success note.</summary>
    public event Action<Notice>? NoticeRaised;

    /// <summary>Raised with an error for the status bar.</summary>
    public event Action<string>? MessageRaised;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    public partial string? Branch { get; set; }

    /// <summary>The open repository on GitHub (null for other hosts).</summary>
    public GitHubRepositoryId? Repository => _repository;

    /// <summary>Each branch's pull request, as of the last time GitHub was asked.</summary>
    public IReadOnlyDictionary<string, PullRequestInfo> ByBranch => _byBranch;

    public bool IsSignedIn => _pullRequests.IsSignedIn;

    /// <summary>The current branch's pull request, if it has one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPullRequest), nameof(ToolTip), nameof(IsOpen), nameof(IsDraft), nameof(IsMerged), nameof(IsClosed))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(CreateCommand))]
    public partial PullRequestInfo? Current { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable))]
    public partial bool IsGitHubRepository { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MainCommand), nameof(OpenCommand), nameof(CreateCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>Shown for a GitHub repository on a branch other than the default one.</summary>
    public bool IsAvailable => IsGitHubRepository && Branch is not null && Branch != _branches?.DefaultBranch;

    public bool HasPullRequest => Current is not null;

    public bool IsOpen => Current?.State == PullRequestState.Open;

    public bool IsDraft => Current?.State == PullRequestState.Draft;

    public bool IsMerged => Current?.State == PullRequestState.Merged;

    public bool IsClosed => Current?.State == PullRequestState.Closed;

    public string ToolTip => Current is { } pullRequest
        ? $"Pull request #{pullRequest.Number} ({pullRequest.State.ToString().ToLowerInvariant()}{(pullRequest.ChecksText.Length > 0 ? $", {pullRequest.ChecksText}" : string.Empty)}): {pullRequest.Title}. Click to open it on GitHub."
        : !_pullRequests.IsSignedIn
            ? "Sign in to GitHub to create pull requests"
            : $"Create a pull request for {Branch} (pushes it first if needed)";

    /// <summary>
    /// Call on every window refresh: cheap unless <paramref name="askGitHub"/> is set or the repository changed,
    /// since only then GitHub is asked again.
    /// </summary>
    public async Task RefreshAsync(string? repositoryPath, string? branch, bool askGitHub = false)
    {
        askGitHub |= branch is not null && branch == _finishingOnGitHub;

        if (repositoryPath != _repositoryPath)
        {
            _repositoryPath = repositoryPath;
            _repository = null;
            _branches = null;
            _byBranch = new Dictionary<string, PullRequestInfo>();
            askGitHub = true;

            if (repositoryPath is not null)
            {
                var remote = await _repositories.GetRemoteUrlAsync(repositoryPath);
                _repository = GitHubRepositoryId.FromNormalizedRemote(remote is null ? null : RepositoryService.NormalizeRemoteUrl(remote));
            }

            IsGitHubRepository = _repository is not null;
        }

        Branch = branch;
        ShowCurrent(); // from what GitHub said last: right away, before asking it again

        if (askGitHub && _repository is { } repository && _pullRequests.IsSignedIn)
        {
            try
            {
                var branches = await _pullRequests.GetBranchesAsync(repository);
                var byBranch = PullRequestService.ByBranch(await WithChecksAsync(repository, await _pullRequests.ListAsync(repository)));
                if (_repositoryPath != repositoryPath)
                {
                    return; // another repository was opened while GitHub answered
                }

                _branches = branches;
                _byBranch = byBranch;
                PullRequestsChanged?.Invoke(_byBranch);
                if (_finishingOnGitHub is { } finishing && _byBranch.TryGetValue(finishing, out var finished))
                {
                    _finishingOnGitHub = null;
                    if (_finishingAssignment is { } pending)
                    {
                        _finishingAssignment = null;
                        await AssignFinishedAsync(repository, finished, pending.Reviewers, pending.AssignToMe);
                    }
                }
            }
            catch (Exception exception) when (_pullRequests.HandleRejected(exception))
            {
                MessageRaised?.Invoke(MyGit.GitHub.Accounts.AccountManager.RejectedMessage);
            }
            catch (Exception exception) when (exception is Octokit.ApiException or HttpRequestException)
            {
                // Offline, or no access: the button just offers to create; creating will say what's wrong.
            }
        }

        ShowCurrent();
    }

    // Adds how each open pull request's checks stand. Without that answer the list is still good, so it goes on.
    private async Task<IReadOnlyList<PullRequestInfo>> WithChecksAsync(GitHubRepositoryId repository, IReadOnlyList<PullRequestInfo> pullRequests)
    {
        if (!pullRequests.Any(pullRequest => pullRequest.IsActive))
        {
            return pullRequests;
        }

        try
        {
            var checks = await _details.GetOpenChecksAsync(repository);
            return [.. pullRequests.Select(pullRequest => pullRequest with { Checks = checks.GetValueOrDefault(pullRequest.Number) })];
        }
        catch (Exception exception) when (exception is PullRequestException or TaskCanceledException
            || (exception is HttpRequestException && !MyGit.GitHub.Accounts.AccountManager.IsRejection(exception)))
        {
            return pullRequests;
        }
    }

    /// <summary>A switch to <paramref name="branch"/> started: its pull request (as GitHub said last) shows at once.</summary>
    public void ShowBranch(string? branch)
    {
        Branch = branch;
        ShowCurrent();
    }

    // The branch shown is the newest one asked for: a slower, older call finishing last doesn't put back its branch's PR.
    private void ShowCurrent()
    {
        Current = Branch is { } shown ? _byBranch.GetValueOrDefault(shown) : null;
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ToolTip));
    }

    /// <summary>Signing in or out changes what GitHub tells us.</summary>
    public Task OnAccountChangedAsync()
    {
        var path = _repositoryPath;
        _repositoryPath = null; // forces a full reload
        return RefreshAsync(path, Branch);
    }

    /// <summary>The button: open the PR if there is one, else create one.</summary>
    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task MainAsync() => Current is not null ? OpenAsync() : CreateAsync();

    [RelayCommand(CanExecute = nameof(HasPullRequestAndNotBusy))]
    private Task OpenAsync()
    {
        if (Current is { } pullRequest)
        {
            _shell.OpenUrl(pullRequest.Url);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Fills in the dialog's Assignee and Reviewers: "Assign to me" as last time, and who can review (loaded in the
    /// background, the ones picked before in this repository first). Also used for a stack's PRs.
    /// </summary>
    public void PrepareAssignment(CreatePullRequestViewModel dialog, GitHubRepositoryId repository, IEnumerable<ReviewerCandidate>? keep = null)
    {
        dialog.AssignToMe = _settings.Settings.AssignPullRequestsToMe;
        if (keep is not null)
        {
            dialog.Reviewers.Preselect(keep);
        }

        if (!_reviewerCandidates.TryGetValue(repository, out var candidates) || candidates.IsFaulted)
        {
            candidates = _reviewerCandidates[repository] = _pullRequests.GetReviewerCandidatesAsync(repository);
        }

        var recent = _settings.Settings.RecentReviewers.GetValueOrDefault(repository.ToString()) ?? [];
        _ = dialog.Reviewers.LoadAsync(candidates, recent);
    }

    /// <summary>
    /// After the PR is created: assigns you (when ticked) and asks the reviewers, and remembers both choices.
    /// Returns what GitHub refused (the PR exists either way).
    /// </summary>
    public Task<IReadOnlyList<string>> ApplyAssignmentAsync(CreatePullRequestViewModel dialog, GitHubRepositoryId repository, PullRequestInfo created)
    {
        var reviewers = RememberAssignment(dialog, repository);
        return AssignAsync(repository, created.Number, reviewers, dialog.AssignToMe);
    }

    private Task<IReadOnlyList<string>> AssignAsync(GitHubRepositoryId repository, int number, IReadOnlyList<ReviewerCandidate> reviewers, bool assignToMe)
    {
        IReadOnlyList<string> assignees = assignToMe && _pullRequests.CurrentLogin is { } me ? [me] : [];
        return assignees.Count == 0 && reviewers.Count == 0
            ? Task.FromResult<IReadOnlyList<string>>([])
            : _pullRequests.AssignAndRequestReviewsAsync(repository, number, assignees, reviewers);
    }

    // A PR finished on GitHub's page showed up: assign and ask for reviews as the dialog said, and say so.
    private async Task AssignFinishedAsync(GitHubRepositoryId repository, PullRequestInfo created, IReadOnlyList<ReviewerCandidate> reviewers, bool assignToMe)
    {
        if (created.State is not (PullRequestState.Open or PullRequestState.Draft) || (reviewers.Count == 0 && !assignToMe))
        {
            return;
        }

        var problems = await AssignAsync(repository, created.Number, reviewers, assignToMe);
        var note = AssignmentNote(assignToMe, reviewers).Trim(' ', '(', ')');
        if (problems.Count < (assignToMe ? 1 : 0) + reviewers.Count)
        {
            NoticeRaised?.Invoke(new Notice($"Pull request #{created.Number}", $"{char.ToUpperInvariant(note[0])}{note[1..]}"));
        }

        ReportAssignmentProblems(created, problems);
    }

    // Remembers "Assign to me" and the reviewers picked (first next time); returns the reviewers.
    private List<ReviewerCandidate> RememberAssignment(CreatePullRequestViewModel dialog, GitHubRepositoryId repository)
    {
        var reviewers = dialog.Reviewers.Selected.ToList();
        _settings.Settings.AssignPullRequestsToMe = dialog.AssignToMe;
        if (reviewers.Count > 0)
        {
            var key = repository.ToString();
            var picked = reviewers.Select(ReviewerPickerViewModel.KeyFor).ToList();
            var before = _settings.Settings.RecentReviewers.GetValueOrDefault(key) ?? [];
            _settings.Settings.RecentReviewers[key] = [.. picked.Concat(before.Where(old => !picked.Contains(old))).Take(20)];
        }

        _settings.Save();
        return reviewers;
    }

    /// <summary>For the note: " (assigned to you, review requested from ana-dev and luis-m)".</summary>
    public static string AssignmentNote(CreatePullRequestViewModel dialog) => AssignmentNote(dialog.AssignToMe, dialog.Reviewers.Selected);

    private static string AssignmentNote(bool assignToMe, IEnumerable<ReviewerCandidate> selected)
    {
        var parts = new List<string>();
        if (assignToMe)
        {
            parts.Add("assigned to you");
        }

        var reviewers = selected.Select(reviewer => reviewer.IsTeam ? $"@{reviewer.Login}" : reviewer.Login).ToList();
        if (reviewers.Count > 0)
        {
            parts.Add($"review requested from {(reviewers.Count == 1 ? reviewers[0] : $"{string.Join(", ", reviewers[..^1])} and {reviewers[^1]}")}");
        }

        return parts.Count == 0 ? string.Empty : $" ({string.Join(", ", parts)})";
    }

    /// <summary>Shows what GitHub refused (the PR itself was created).</summary>
    public void ReportAssignmentProblems(PullRequestInfo created, IReadOnlyList<string> problems)
    {
        if (problems.Count > 0)
        {
            MessageRaised?.Invoke($"Pull request #{created.Number} was created, but GitHub refused {string.Join("; ", problems)}");
        }
    }

    /// <summary>Also offered for a branch whose PR was merged or closed (right-click).</summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        if (_repositoryPath is not { } repositoryPath || _repository is not { } repository || Branch is not { } head)
        {
            return;
        }

        if (!_pullRequests.IsSignedIn && !await _dialogs.ShowSignInAsync())
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (EnsurePushed is { } ensurePushed && !await ensurePushed())
            {
                return; // the push explained what went wrong
            }

            _branches ??= await _pullRequests.GetBranchesAsync(repository);
            var defaultBranch = _branches.DefaultBranch;

            // Every branch GitHub has (from the last fetch: GitHub's API would give 100 at a time), and the likely base.
            var bases = (await _baseFinder.ListOnGitHubAsync(repositoryPath, defaultBranch)).Where(name => name != head).ToList();
            if (bases.Count == 0)
            {
                MessageRaised?.Invoke("GitHub has no other branch to merge this one into.");
                return;
            }

            var suggestions = await _baseFinder.SuggestAsync(repositoryPath, head, defaultBranch, bases.ToHashSet(StringComparer.Ordinal));

            // GitHub only uses the templates on the default branch, whichever branch the PR goes into.
            var templates = await _drafts.FindTemplatesAsync(repositoryPath, $"origin/{defaultBranch}");

            var bodyLeftOut = false;
            var dialog = new CreatePullRequestViewModel(
                head,
                suggestions,
                bases,
                loadDraft: async @base => (await _drafts.GetCommitSubjectsAsync(repositoryPath, $"origin/{@base}"), templates),
                create: (@base, title, body, draft) => _pullRequests.CreateAsync(repository, head, @base, title, body, draft))
            {
                FinishOnGitHub = async (@base, title, body) =>
                {
                    var link = PullRequestLinks.FinishOnGitHub(repository, @base, head, title, body);
                    if (link.BodyLeftOut)
                    {
                        await _shell.CopyTextAsync(body); // too long for a link: pasted by hand on GitHub's page
                    }

                    bodyLeftOut = link.BodyLeftOut;
                    _shell.OpenUrl(link.Url);
                },
            };

            PrepareAssignment(dialog, repository);
            await dialog.LoadAsync();
            var shown = await _dialogs.ShowCreatePullRequestAsync(dialog);
            if (dialog.FinishedOnGitHub)
            {
                _finishingOnGitHub = head;
                _finishingAssignment = (RememberAssignment(dialog, repository), dialog.AssignToMe);
                var after = dialog.AssignToMe || dialog.Reviewers.Selected.Count > 0
                    ? $"Once it's created there, My Git does the rest{AssignmentNote(dialog)}."
                    : "Once it's created there, the pull request button shows it.";
                NoticeRaised?.Invoke(new Notice("Finish it on GitHub", bodyLeftOut
                    ? $"The description was too long for the link, so it's on your clipboard: paste it there. {after}"
                    : after));
                return;
            }

            if (!shown || dialog.Created is not { } created)
            {
                return;
            }

            // The button, the branch picker and the Stacks card show it now, before assigning and asking GitHub again.
            _byBranch = new Dictionary<string, PullRequestInfo>(_byBranch) { [head] = created };
            ShowCurrent();
            PullRequestsChanged?.Invoke(_byBranch);

            var problems = await ApplyAssignmentAsync(dialog, repository, created);
            var note = AssignmentNote(dialog).Trim(' ', '(', ')');
            NoticeRaised?.Invoke(new Notice($"Pull request #{created.Number} created",
                note.Length == 0 ? "The pull request button opens it on GitHub" : $"{char.ToUpperInvariant(note[0])}{note[1..]}. The pull request button opens it on GitHub"));
            ReportAssignmentProblems(created, problems);
            await RefreshAsync(repositoryPath, head, askGitHub: true);
            Current ??= created; // GitHub's list can lag a moment behind
        }
        catch (Exception exception) when (_pullRequests.HandleRejected(exception))
        {
            MessageRaised?.Invoke(MyGit.GitHub.Accounts.AccountManager.RejectedMessage);
        }
        catch (Exception exception) when (exception is Octokit.ApiException or HttpRequestException or InvalidOperationException)
        {
            MessageRaised?.Invoke($"Couldn't reach GitHub: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool _agentBusy;

    /// <summary>An agent creates or merges a pull request: the button spins as if you'd pressed it.</summary>
    public void ShowAgentWork(bool working)
    {
        if (working && !IsBusy)
        {
            _agentBusy = true;
            IsBusy = true;
        }
        else if (!working && _agentBusy)
        {
            _agentBusy = false;
            IsBusy = false;
        }
    }

    private bool IsNotBusy() => !IsBusy;

    private bool HasPullRequestAndNotBusy() => Current is not null && !IsBusy;

    private bool CanCreate() => !IsBusy && Current?.IsActive != true;
}
