using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Core.PullRequests;
using MyGit.GitHub.PullRequests;

namespace MyGit.App.ViewModels.PullRequests;

/// <summary>A choice in the Template picker; <see cref="Content"/> is null for "None (commit list)".</summary>
public sealed record TemplateOption(string Name, string? Content)
{
    public override string ToString() => Name;
}

/// <summary>A row in the "Into" finder: a branch, and why it's suggested / how many commits the PR would have.</summary>
public sealed record BaseBranchRow(string Name, string Detail, bool IsSelected);

/// <summary>
/// The Create pull request dialog: base branch, title, description (from the repo's PR template
/// or the commit list), draft. Title and description follow the base until you edit them.
/// </summary>
public sealed partial class CreatePullRequestViewModel : ObservableObject
{
    private static readonly TemplateOption NoTemplate = new("None (commit list)", null);

    private readonly Func<string, Task<(IReadOnlyList<string> Subjects, IReadOnlyList<PullRequestTemplate> Templates)>> _loadDraft;
    private readonly Func<string, string, string, bool, Task<PullRequestInfo>> _create;

    private IReadOnlyList<string> _subjects = [];
    private string _generatedTitle = string.Empty;
    private string _generatedBody = string.Empty;
    private bool _quiet;

    /// <param name="loadDraft">For a base branch: the commits it doesn't have, and its PR templates.</param>
    /// <param name="create">Creates the PR on GitHub: (base, title, body, draft).</param>
    /// <param name="suggestions">The best bases first (the first is chosen); see <see cref="BaseBranchFinder"/>.</param>
    /// <param name="bases">Every branch the PR could go into, for the finder's search.</param>
    public CreatePullRequestViewModel(
        string head,
        IReadOnlyList<BaseSuggestion> suggestions,
        IReadOnlyList<string> bases,
        Func<string, Task<(IReadOnlyList<string> Subjects, IReadOnlyList<PullRequestTemplate> Templates)>> loadDraft,
        Func<string, string, string, bool, Task<PullRequestInfo>> create)
    {
        Head = head;
        _loadDraft = loadDraft;
        _create = create;
        _suggestions = suggestions;
        _bases = bases.Where(name => name != head).ToList();

        _quiet = true;
        SelectedBase = suggestions.FirstOrDefault()?.Branch ?? _bases.FirstOrDefault();
        _quiet = false;
        UpdateBaseRows();
    }

    // ---- The "Into" finder ----

    // Rows shown while searching (GitHub can have thousands of branches).
    private const int MaxBaseRows = 50;

    private readonly IReadOnlyList<BaseSuggestion> _suggestions;
    private readonly IReadOnlyList<string> _bases;

    /// <summary>Why the selected base is suggested, e.g. "you branched from it", or empty.</summary>
    public string SelectedBaseReason => _suggestions.FirstOrDefault(suggestion => suggestion.Branch == SelectedBase)?.Reason ?? string.Empty;

    /// <summary>Next to the base: "you branched from it · 3 commits".</summary>
    public string SelectedBaseDetail => string.Join(" · ", new[] { SelectedBaseReason, CommitSummary }.Where(part => part.Length > 0));

    [ObservableProperty]
    public partial bool IsBaseFinderOpen { get; set; }

    [ObservableProperty]
    public partial string BaseQuery { get; set; } = string.Empty;

    public ObservableCollection<BaseBranchRow> BaseRows { get; } = [];

    [ObservableProperty]
    public partial BaseBranchRow? SelectedBaseRow { get; set; }

    /// <summary>Under the rows: "Type to search all 9,394 branches", "Showing 50 of 312. Keep typing to narrow it down."</summary>
    [ObservableProperty]
    public partial string BaseFinderHint { get; set; } = string.Empty;

    /// <summary>The suggestions get a heading; search results don't.</summary>
    public bool IsShowingSuggestions => BaseQuery.Trim().Length == 0;

    partial void OnBaseQueryChanged(string value)
    {
        OnPropertyChanged(nameof(IsShowingSuggestions));
        UpdateBaseRows();
    }

    [RelayCommand]
    private void ToggleBaseFinder()
    {
        if (!CanChooseBase)
        {
            return;
        }

        IsBaseFinderOpen = !IsBaseFinderOpen;
        if (IsBaseFinderOpen)
        {
            BaseQuery = string.Empty;
            UpdateBaseRows();
        }
    }

    /// <summary>A click on a row, or Enter in the search box (the highlighted row, else the first).</summary>
    public void ChooseBase(BaseBranchRow? row)
    {
        row ??= SelectedBaseRow ?? BaseRows.FirstOrDefault();
        if (row is null)
        {
            return;
        }

        IsBaseFinderOpen = false;
        SelectedBase = row.Name;
    }

    /// <summary>↑ ↓ in the search box.</summary>
    public void MoveBaseSelection(int step)
    {
        if (BaseRows.Count == 0)
        {
            return;
        }

        var index = SelectedBaseRow is { } current ? BaseRows.IndexOf(current) : -1;
        SelectedBaseRow = BaseRows[Math.Clamp(index + step, 0, BaseRows.Count - 1)];
    }

    private void UpdateBaseRows()
    {
        var query = BaseQuery.Trim();
        IEnumerable<string> names;
        if (query.Length == 0)
        {
            names = _suggestions.Select(suggestion => suggestion.Branch);
            BaseFinderHint = $"Type to search all {_bases.Count:N0} branches";
        }
        else
        {
            var matches = _bases.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(name => name.Length)
                .ToList();
            names = matches.Take(MaxBaseRows);
            BaseFinderHint = matches.Count switch
            {
                0 => $"No branch matches “{query}”",
                > MaxBaseRows => $"Showing {MaxBaseRows} of {matches.Count:N0}. Keep typing to narrow it down.",
                _ => string.Empty,
            };
        }

        BaseRows.Clear();
        foreach (var name in names)
        {
            BaseRows.Add(new BaseBranchRow(name, DetailFor(name), name == SelectedBase));
        }

        SelectedBaseRow = BaseRows.FirstOrDefault(row => row.IsSelected) ?? BaseRows.FirstOrDefault();
    }

    private string DetailFor(string name) =>
        _suggestions.FirstOrDefault(suggestion => suggestion.Branch == name) is { } suggestion
            ? suggestion.Commits is { } commits ? $"{suggestion.Reason} · {(commits == 1 ? "1 commit" : $"{commits:N0} commits")}" : suggestion.Reason
            : string.Empty;

    /// <summary>Raised when the window should close.</summary>
    public event Action? Finished;

    /// <summary>Asks before a template replaces a description you typed. Set by the window.</summary>
    public Func<Task<bool>>? ConfirmReplaceDescription { get; set; }

    public string Head { get; }

    /// <summary>The dialog's heading, e.g. "Pull request 1 of 3: inventory-model" when creating a stack's PRs.</summary>
    public string Heading { get; init; } = "Create pull request";

    /// <summary>Creating a stack's PRs one by one: Skip goes on to the next one.</summary>
    public bool CanSkip { get; init; }

    /// <summary>
    /// Opens GitHub's own pull request page with this filled in: (base, title, description). Adding images and creating
    /// the PR happen there (GitHub has no API to upload images). Null hides the button (a stack's PRs).
    /// </summary>
    public Func<string, string, string, Task>? FinishOnGitHub { get; init; }

    public bool CanFinishOnGitHub => FinishOnGitHub is not null;

    /// <summary>Set when "Finish on GitHub" handed the PR over to GitHub's page.</summary>
    public bool FinishedOnGitHub { get; private set; }

    /// <summary>Assigns the new PR to you (starts as last time).</summary>
    [ObservableProperty]
    public partial bool AssignToMe { get; set; } = true;

    /// <summary>Who's asked for a review once the PR is created.</summary>
    public ReviewerPickerViewModel Reviewers { get; } = new();

    /// <summary>Set when Skip was pressed.</summary>
    public bool Skipped { get; private set; }

    /// <summary>A stack's PR goes into the branch below; the base is only a choice for a single PR.</summary>
    public bool CanChooseBase => _bases.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedBaseReason), nameof(SelectedBaseDetail))]
    public partial string? SelectedBase { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(FinishOnGitHubCommand))]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Body { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsDraft { get; set; }

    public ObservableCollection<TemplateOption> Templates { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemplateSelected))]
    public partial TemplateOption? SelectedTemplate { get; set; }

    /// <summary>The picker shows only when there's more than one template to choose from.</summary>
    [ObservableProperty]
    public partial bool HasTemplateChoice { get; set; }

    /// <summary>A template fills the description; "Insert commit list" adds the commits into it.</summary>
    public bool IsTemplateSelected => SelectedTemplate?.Content is not null;

    /// <summary>e.g. "3 commits".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedBaseDetail))]
    public partial string CommitSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; set; } = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(FinishOnGitHubCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>Set once GitHub created the pull request.</summary>
    public PullRequestInfo? Created { get; private set; }

    /// <summary>The commits as a list, for "Insert commit list".</summary>
    public string CommitList => PullRequestDraftService.CommitList(_subjects);

    /// <summary>Loads the commits and templates for the selected base. Call before showing the dialog.</summary>
    public async Task LoadAsync()
    {
        if (SelectedBase is not { } @base)
        {
            return;
        }

        var (subjects, templates) = await _loadDraft(@base);
        _subjects = subjects;
        CommitSummary = subjects.Count == 1 ? "1 commit" : $"{subjects.Count:N0} commits";

        if (Title == _generatedTitle)
        {
            Title = _generatedTitle = PullRequestDraftService.TitleFor(Head, subjects);
        }

        var keepBody = Body != _generatedBody;
        _quiet = true;
        Templates.Clear();
        Templates.Add(NoTemplate);
        foreach (var template in templates)
        {
            Templates.Add(new TemplateOption(template.Name, template.Content));
        }

        HasTemplateChoice = templates.Count > 1;
        SelectedTemplate = templates.Count > 0 ? Templates[1] : NoTemplate;
        _quiet = false;

        if (!keepBody)
        {
            Body = _generatedBody = BodyFor(SelectedTemplate);
        }
    }

    /// <summary>Inserts the commit list at <paramref name="caret"/>; returns where the caret goes after it.</summary>
    public int InsertCommitList(int caret)
    {
        caret = Math.Clamp(caret, 0, Body.Length);
        var before = caret > 0 && Body[caret - 1] != '\n' ? "\n" : string.Empty;
        var insert = before + CommitList + "\n";
        Body = Body.Insert(caret, insert);
        return caret + insert.Length;
    }

    partial void OnSelectedBaseChanged(string? value)
    {
        if (!_quiet)
        {
            _ = LoadAsync();
        }
    }

    partial void OnSelectedTemplateChanged(TemplateOption? oldValue, TemplateOption? newValue)
    {
        if (!_quiet && newValue is not null)
        {
            _ = SwitchTemplateAsync(oldValue, newValue);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        if (SelectedBase is not { } @base)
        {
            return;
        }

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            Created = await _create(@base, Title.Trim(), Body, IsDraft);
            Finished?.Invoke();
        }
        catch (Exception exception) when (exception is PullRequestException or Octokit.ApiException or HttpRequestException or InvalidOperationException)
        {
            ErrorText = MyGit.GitHub.Accounts.AccountManager.IsRejection(exception)
                ? MyGit.GitHub.Accounts.AccountManager.RejectedMessage
                : $"GitHub didn't create it: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task FinishOnGitHubAsync()
    {
        if (SelectedBase is not { } @base || FinishOnGitHub is not { } finish)
        {
            return;
        }

        await finish(@base, Title.Trim(), Body);
        FinishedOnGitHub = true;
        Finished?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Finished?.Invoke();

    [RelayCommand]
    private void Skip()
    {
        Skipped = true;
        Finished?.Invoke();
    }

    private bool CanCreate() => !IsBusy && Title.Trim().Length > 0;

    private async Task SwitchTemplateAsync(TemplateOption? previous, TemplateOption next)
    {
        var edited = Body != _generatedBody && Body.Trim().Length > 0;
        if (edited && ConfirmReplaceDescription is { } confirm && !await confirm())
        {
            _quiet = true;
            SelectedTemplate = previous;
            _quiet = false;
            return;
        }

        Body = _generatedBody = BodyFor(next);
    }

    private string BodyFor(TemplateOption? template) => template?.Content ?? CommitList;
}
