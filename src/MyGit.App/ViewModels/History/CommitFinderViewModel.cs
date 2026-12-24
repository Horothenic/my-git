using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.ViewModels.Changes;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;

namespace MyGit.App.ViewModels.History;

/// <summary>A commit in the finder's list.</summary>
public sealed class FoundCommitViewModel(CommitSummary commit)
{
    public string Sha => commit.Sha;

    public string ShortSha => commit.ShortSha;

    public string Subject => commit.Subject;

    public string Author => commit.Author;

    public string DateText { get; } = CommitRowViewModel.Describe(commit.AuthoredAt);
}

/// <summary>
/// "Find a commit" (by its message or id), and "History of a file" (the commits that changed it, also under its earlier
/// names, with what each changed in it). Both look from where you are back, and can show the commit in the History tab.
/// </summary>
public sealed partial class CommitFinderViewModel : ObservableObject
{
    /// <summary>More than this many rows doesn't help anyone find a commit; typing more does.</summary>
    public const int MaxShown = 300;

    // Waits for a pause in the typing before asking git.
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(250);

    private readonly HistoryService _history;
    private readonly string _repositoryPath;
    private readonly string? _path;
    private CancellationTokenSource? _searching;
    private IReadOnlyDictionary<string, string>? _names;

    /// <param name="path">The file, relative to the repository; null to look through every commit.</param>
    public CommitFinderViewModel(HistoryService history, DiffService diffs, string repositoryPath, string? path)
    {
        _history = history;
        _repositoryPath = repositoryPath;
        _path = path;
        Diff = new DiffViewModel(diffs) { EmptyText = "Select a commit to see what it changed in the file." };
    }

    /// <summary>Raised when the card should close.</summary>
    public event Action? Finished;

    public bool IsForFile => _path is not null;

    public string Title => _path is null ? "Find a commit" : $"History of {_path[(_path.LastIndexOf('/') + 1)..]}";

    public string Subtitle => _path is null
        ? "In the branch you're on, by words in its message or by its id."
        : $"{_path}: the commits that changed it, also under its earlier names.";

    public string Placeholder => _path is null ? "Search messages, or paste a commit id" : "Search their messages";

    public DiffViewModel Diff { get; }

    public ObservableCollection<FoundCommitViewModel> Commits { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowInHistoryCommand))]
    public partial FoundCommitViewModel? Selected { get; set; }

    /// <summary>"No commit matches.", "The newest 300. Type more to narrow it down." or nothing.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; } = string.Empty;

    /// <summary>The commit to show in the History tab, or null when the card was just closed.</summary>
    public string? Chosen { get; private set; }

    /// <summary>Fills the list (when the card opens).</summary>
    public Task LoadAsync() => SearchAsync(TimeSpan.Zero);

    partial void OnQueryChanged(string value) => _ = SearchAsync(TypingPause);

    partial void OnSelectedChanged(FoundCommitViewModel? value) => _ = ShowDiffAsync(value);

    /// <summary>↑ ↓ in the search box.</summary>
    public void Move(int step)
    {
        if (Commits.Count > 0)
        {
            var index = Selected is { } current ? Commits.IndexOf(current) : -1;
            Selected = Commits[Math.Clamp(index + step, 0, Commits.Count - 1)];
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void ShowInHistory()
    {
        Chosen = Selected?.Sha;
        Finished?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Finished?.Invoke();

    private bool HasSelected() => Selected is not null;

    private async Task SearchAsync(TimeSpan pause)
    {
        _searching?.Cancel();
        var searching = _searching = new CancellationTokenSource();
        var token = searching.Token;
        try
        {
            await Task.Delay(pause, token);
            var query = Query.Trim();
            var found = (await _history.SearchAsync(_repositoryPath, new CommitSearch(Path: _path, Text: query), 0, MaxShown, token)).ToList();
            if (_path is null && LooksLikeId(query)
                && await _history.ResolveCommitAsync(_repositoryPath, query, token) is { } sha && found.All(commit => commit.Sha != sha))
            {
                found.InsertRange(0, await _history.SearchAsync(_repositoryPath, new CommitSearch(From: sha), 0, 1, token));
            }

            if (token.IsCancellationRequested)
            {
                return; // typed more meanwhile: that search fills the list
            }

            Commits.Clear();
            foreach (var commit in found)
            {
                Commits.Add(new FoundCommitViewModel(commit));
            }

            Selected = Commits.FirstOrDefault();
            Note = found.Count == 0 ? "No commit matches."
                : found.Count >= MaxShown ? $"The newest {MaxShown}. Type more to narrow it down."
                : string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Typed more: a newer search took over.
        }
    }

    private async Task ShowDiffAsync(FoundCommitViewModel? commit)
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            CommitDetails? details = null;
            if (commit is not null)
            {
                _names ??= await _history.GetFileNamesAsync(_repositoryPath, _path);
                details = await _history.GetDetailsAsync(_repositoryPath, commit.Sha);
            }

            if (!ReferenceEquals(Selected, commit))
            {
                return; // another commit was selected meanwhile
            }

            var name = commit is null ? _path : _names?.GetValueOrDefault(commit.Sha) ?? _path;
            var file = details?.Files.FirstOrDefault(change => change.Path == name);
            await Diff.ShowCommitFileAsync(_repositoryPath, file, token => _history.GetFileDiffAsync(_repositoryPath, details!, file!, token));
        }
        catch (GitCommandException exception)
        {
            Note = exception.Message;
        }
    }

    // git's shortest ids have 4 characters; a word like "face" can be one too, and then both kinds are listed.
    private static bool LooksLikeId(string text) => text.Length is >= 4 and <= 40 && text.All(char.IsAsciiHexDigit);
}
