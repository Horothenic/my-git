using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.GitHub.PullRequests;

namespace MyGit.App.ViewModels.PullRequests;

/// <summary>A result in the reviewer search: who, and a hint ("Luis M.", "team", "picked before").</summary>
public sealed record ReviewerRow(ReviewerCandidate Candidate, string Detail)
{
    public string Login => Candidate.IsTeam ? $"@{Candidate.Login}" : Candidate.Login;

    public bool IsTeam => Candidate.IsTeam;
}

/// <summary>
/// The Reviewers field of the Create pull request dialog: chips for who's picked, and a search over the people (and
/// teams) GitHub lets you ask, with the ones you picked before in this repository first.
/// </summary>
public sealed partial class ReviewerPickerViewModel : ObservableObject
{
    // Results shown at once; type more to narrow it down.
    private const int MaxRows = 8;

    private IReadOnlyList<ReviewerCandidate> _candidates = [];
    private IReadOnlyList<string> _recent = [];

    /// <summary>Who's picked (the chips).</summary>
    public ObservableCollection<ReviewerCandidate> Selected { get; } = [];

    public ObservableCollection<ReviewerRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ReviewerRow? SelectedRow { get; set; }

    /// <summary>The results show while the search box has focus.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListShown))]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListShown))]
    public partial string Hint { get; set; } = "Loading people from GitHub…";

    public bool IsListShown => IsSearching && (Rows.Count > 0 || Hint.Length > 0);

    /// <summary>A stable key for "picked before": "login", or "team:slug".</summary>
    public static string KeyFor(ReviewerCandidate candidate) => candidate.IsTeam ? $"team:{candidate.Login}" : candidate.Login;

    /// <summary>Fills in who can be asked (loaded in the background while the dialog is open).</summary>
    public async Task LoadAsync(Task<IReadOnlyList<ReviewerCandidate>> candidates, IReadOnlyList<string> recent)
    {
        _recent = recent;
        try
        {
            _candidates = await candidates;
            Hint = _candidates.Count == 0 ? "GitHub lists no one else who can review here" : string.Empty;
        }
        catch (Exception exception) when (exception is Octokit.ApiException or HttpRequestException or InvalidOperationException)
        {
            _candidates = [];
            Hint = "Couldn't load people from GitHub";
        }

        // Pre-picked logins (from the previous PR of a stack) become real entries once the list is in.
        UpdateRows();
    }

    /// <summary>Picks people before the list is loaded (the next PR of a stack keeps the reviewers of the last).</summary>
    public void Preselect(IEnumerable<ReviewerCandidate> reviewers)
    {
        foreach (var reviewer in reviewers)
        {
            if (!Selected.Contains(reviewer))
            {
                Selected.Add(reviewer);
            }
        }
    }

    partial void OnQueryChanged(string value) => UpdateRows();

    partial void OnIsSearchingChanged(bool value) => UpdateRows();

    /// <summary>A click on a result, or Enter (the highlighted one, else the first).</summary>
    public void Add(ReviewerRow? row)
    {
        row ??= SelectedRow ?? Rows.FirstOrDefault();
        if (row is null)
        {
            return;
        }

        if (!Selected.Contains(row.Candidate))
        {
            Selected.Add(row.Candidate);
        }

        Query = string.Empty;
        UpdateRows();
    }

    [RelayCommand]
    private void Remove(ReviewerCandidate candidate)
    {
        Selected.Remove(candidate);
        UpdateRows();
    }

    /// <summary>Backspace in an empty search box takes off the last chip, like most tag fields.</summary>
    public void RemoveLast()
    {
        if (Selected.Count > 0)
        {
            Selected.RemoveAt(Selected.Count - 1);
            UpdateRows();
        }
    }

    public void Move(int step)
    {
        if (Rows.Count == 0)
        {
            return;
        }

        var index = SelectedRow is { } current ? Rows.IndexOf(current) : -1;
        SelectedRow = Rows[Math.Clamp(index + step, 0, Rows.Count - 1)];
    }

    private void UpdateRows()
    {
        var query = Query.Trim();
        var available = _candidates.Where(candidate => !Selected.Contains(candidate));
        var rank = _recent.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index);

        var matches = (query.Length == 0
                ? available.Where(candidate => rank.ContainsKey(KeyFor(candidate)))
                : available.Where(candidate =>
                    candidate.Login.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (candidate.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)))
            .OrderBy(candidate => rank.TryGetValue(KeyFor(candidate), out var index) ? index : int.MaxValue)
            .ThenBy(candidate => candidate.IsTeam)
            .ThenBy(candidate => candidate.Login, StringComparer.OrdinalIgnoreCase)
            .Take(MaxRows)
            .ToList();

        Rows.Clear();
        foreach (var candidate in matches)
        {
            var detail = candidate.IsTeam ? "team"
                : rank.ContainsKey(KeyFor(candidate)) ? string.Join(" · ", new[] { candidate.Name, "picked before" }.Where(part => !string.IsNullOrEmpty(part)))
                : candidate.Name ?? string.Empty;
            Rows.Add(new ReviewerRow(candidate, detail));
        }

        SelectedRow = Rows.FirstOrDefault();
        if (_candidates.Count > 0)
        {
            Hint = Rows.Count > 0 ? string.Empty
                : query.Length > 0 ? $"No one matches “{query}”"
                : "Type a name or login";
        }

        OnPropertyChanged(nameof(IsListShown));
    }
}
