using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Core.Changes;
using MyGit.Core.Diffs;
using MyGit.Core.Git;

namespace MyGit.App.ViewModels.Changes;

public enum DiffState
{
    /// <summary>Nothing selected.</summary>
    None,
    Loading,
    Lines,
    Binary,

    /// <summary>The file is big: wait for "Load diff anyway".</summary>
    TooLarge,

    /// <summary>Only file mode or line endings changed.</summary>
    NoTextChanges,
    Error,
}

/// <summary>What the user asked to do with hunks or picked lines.</summary>
public enum DiffAction
{
    /// <summary>Stage (in an Unstaged diff) or unstage (in a Staged diff).</summary>
    ToggleStage,

    /// <summary>Throw the change away (Unstaged diffs only).</summary>
    Discard,
}

/// <summary>
/// The side-by-side diff panel. Shown by the Changes tab (editable) and the History tab (read-only).
/// </summary>
public sealed partial class DiffViewModel : ObservableObject
{
    private readonly DiffService _diffService;
    private readonly HashSet<DiffLineRef> _selection = [];
    private CancellationTokenSource? _loading;
    private string? _repositoryPath;

    // Where a Shift+click or drag range starts.
    private (DiffRowViewModel Row, DiffSide Side)? _anchor;

    public DiffViewModel(DiffService diffService)
    {
        _diffService = diffService;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNone), nameof(IsLoading), nameof(HasLines), nameof(IsBinary), nameof(IsTooLarge), nameof(IsNoTextChanges), nameof(IsError), nameof(HasFile))]
    public partial DiffState State { get; set; } = DiffState.None;

    public bool IsNone => State == DiffState.None;

    public bool IsLoading => State == DiffState.Loading;

    public bool HasLines => State == DiffState.Lines;

    public bool IsBinary => State == DiffState.Binary;

    public bool IsTooLarge => State == DiffState.TooLarge;

    public bool IsNoTextChanges => State == DiffState.NoTextChanges;

    public string NoTextChangesText => Change?.Kind switch
    {
        ChangeKind.Renamed => "Renamed. The content didn't change.",
        ChangeKind.Copied => "Copied. The content didn't change.",
        ChangeKind.Added or ChangeKind.Untracked => "Empty file.",
        _ => "Only file permissions or line endings changed.",
    };

    public bool IsError => State == DiffState.Error;

    public bool HasFile => State != DiffState.None;

    /// <summary>
    /// Raised for hunk and line actions; the owner (the Changes tab) applies them with git.
    /// Arguments: what to do, and which lines.
    /// </summary>
    public event Func<DiffAction, IReadOnlySet<DiffLineRef>, Task>? ActionRequested;

    /// <summary>Text when nothing is selected, e.g. "Select a file to see its changes."</summary>
    public string EmptyText { get; init; } = "Select a file to see its changes.";

    /// <summary>True for diffs that can't be changed (a commit in the History tab).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditLines), nameof(ShowUnstagedActions), nameof(ShowStagedActions))]
    public partial bool IsReadOnly { get; set; }

    /// <summary>Show "Discard file" / "Stage file" (an Unstaged file in the Changes tab).</summary>
    public bool ShowUnstagedActions => !IsReadOnly && IsUnstaged;

    /// <summary>Show "Unstage file" (a Staged file in the Changes tab).</summary>
    public bool ShowStagedActions => !IsReadOnly && IsStaged;

    /// <summary>The file shown, or null.</summary>
    [ObservableProperty]
    public partial FileChange? Change { get; set; }

    /// <summary>True when the file comes from the Staged list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnstaged), nameof(ShowUnstagedActions), nameof(ShowStagedActions))]
    public partial bool IsStaged { get; set; }

    public bool IsUnstaged => !IsStaged;

    public string Title => Change is null ? string.Empty : Change.OriginalPath is { } original ? $"{original} → {Change.Path}" : Change.Path;

    [ObservableProperty]
    public partial IReadOnlyList<DiffRowViewModel> Rows { get; set; } = [];

    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>The diff behind <see cref="Rows"/>; line actions build their patch from it.</summary>
    public FileDiff? CurrentDiff { get; private set; }

    /// <summary>The picked lines.</summary>
    public IReadOnlySet<DiffLineRef> Selection => _selection;

    public int SelectedCount => _selection.Count;

    public bool HasSelection => _selection.Count > 0;

    public string SelectionText => SelectedCount == 1 ? "1 line selected" : $"{SelectedCount} lines selected";

    /// <summary>Hunk and line buttons only make sense for plain text changes (not renames, conflicts...).</summary>
    public bool CanEditLines => !IsReadOnly && State == DiffState.Lines && Change is { } change && PartialChangesService.Supports(change) &&
        !(IsStaged && StagedAgainst is not null); // while amending, a staged file is unstaged whole

    /// <summary>
    /// While amending: the commit before the last one, which Staged compares against (so the last commit's files show).
    /// Null otherwise.
    /// </summary>
    public string? StagedAgainst { get; set; }

    /// <summary>Click on a changed line. Ctrl adds or removes it, Shift selects the range from the last click.</summary>
    public void Pick(DiffRowViewModel row, DiffSide side, bool ctrl, bool shift)
    {
        if (row.RefFor(side) is not { } picked || !CanEditLines)
        {
            return;
        }

        if (shift && _anchor is { } anchor && anchor.Side == side)
        {
            if (!ctrl)
            {
                ClearSelection(keepAnchor: true);
            }

            SelectRange(anchor.Row, row, side);
        }
        else if (ctrl)
        {
            SetPicked(row, side, picked, !_selection.Contains(picked));
            _anchor = (row, side);
        }
        else
        {
            ClearSelection(keepAnchor: false);
            SetPicked(row, side, picked, true);
            _anchor = (row, side);
        }

        NotifySelectionChanged();
    }

    /// <summary>Dragging over lines: select from where the drag started to <paramref name="row"/>.</summary>
    public void DragTo(DiffRowViewModel row, DiffSide side)
    {
        if (_anchor is not { } anchor || anchor.Side != side || row.RefFor(side) is null)
        {
            return;
        }

        ClearSelection(keepAnchor: true);
        SelectRange(anchor.Row, row, side);
        NotifySelectionChanged();
    }

    public void ClearSelection() => ClearSelection(keepAnchor: false);

    [RelayCommand]
    private Task ToggleStageHunkAsync(int hunkIndex) => RequestAsync(DiffAction.ToggleStage, HunkLines(hunkIndex));

    [RelayCommand]
    private Task DiscardHunkAsync(int hunkIndex) => RequestAsync(DiffAction.Discard, HunkLines(hunkIndex));

    [RelayCommand]
    private Task ToggleStageLinesAsync() => RequestAsync(DiffAction.ToggleStage, Selection.ToHashSet());

    [RelayCommand]
    private Task DiscardLinesAsync() => RequestAsync(DiffAction.Discard, Selection.ToHashSet());

    private IReadOnlySet<DiffLineRef> HunkLines(int hunkIndex) =>
        CurrentDiff is { } diff ? PatchBuilder.AllChanges(diff, hunkIndex) : new HashSet<DiffLineRef>();

    private Task RequestAsync(DiffAction action, IReadOnlySet<DiffLineRef> lines) =>
        CanEditLines && lines.Count > 0 && ActionRequested is { } handler ? handler(action, lines) : Task.CompletedTask;

    /// <summary>The bar's Clear button and Esc.</summary>
    [RelayCommand]
    private void ClearPicked() => ClearSelection(keepAnchor: false);

    private void ClearSelection(bool keepAnchor)
    {
        foreach (var row in Rows)
        {
            row.IsLeftSelected = false;
            row.IsRightSelected = false;
        }

        _selection.Clear();
        if (!keepAnchor)
        {
            _anchor = null;
        }

        NotifySelectionChanged();
    }

    private void SelectRange(DiffRowViewModel from, DiffRowViewModel to, DiffSide side)
    {
        var start = IndexOf(from);
        var end = IndexOf(to);
        if (start < 0 || end < 0)
        {
            return;
        }

        for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
        {
            if (Rows[i].RefFor(side) is { } picked)
            {
                SetPicked(Rows[i], side, picked, true);
            }
        }
    }

    private int IndexOf(DiffRowViewModel row)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    private void SetPicked(DiffRowViewModel row, DiffSide side, DiffLineRef picked, bool selected)
    {
        row.SetSelected(side, selected);

        if (selected)
        {
            _selection.Add(picked);
        }
        else
        {
            _selection.Remove(picked);
        }
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        UpdateBox();
    }

    /// <summary>Shows a file of a commit (read-only), or clears the panel when <paramref name="file"/> is null.</summary>
    public Task ShowCommitFileAsync(string repositoryPath, FileChange? file, Func<CancellationToken, Task<FileDiff>> load)
    {
        IsReadOnly = true;
        return LoadAsync(repositoryPath, file, staged: false, forceLarge: true, load);
    }

    /// <summary>Shows the diff of a file, or clears the panel when <paramref name="change"/> is null.</summary>
    public Task ShowAsync(string repositoryPath, FileChange? change, bool staged, bool forceLarge = false)
    {
        IsReadOnly = false;
        return LoadAsync(repositoryPath, change, staged, forceLarge,
            token => _diffService.GetDiffAsync(repositoryPath, change!, staged, staged ? StagedAgainst : null, token));
    }

    private Func<CancellationToken, Task<FileDiff>>? _lastLoad;

    /// <summary>Diffs with more changed lines than this wait for "Show diff anyway" (like big files).</summary>
    public const int MaxChangedLines = 5000;

    /// <summary>What the "too large" notice says, e.g. "Large change: 48,210 changed lines…".</summary>
    [ObservableProperty]
    public partial string LargeText { get; set; } = string.Empty;

    /// <summary>The notice's Open in editor / Open in default app (true = the editor). The Changes tab opens the file.</summary>
    public event Action<bool>? OpenFileRequested;

    /// <summary>Raised when the diff couldn't be loaded (the window shows it as a toast).</summary>
    public event Action<string>? MessageRaised;

    /// <summary>Only for working-copy files (not a commit's file in History).</summary>
    public bool CanOpenFile => !IsReadOnly && Change is not null && Change.Kind != ChangeKind.Deleted;

    [RelayCommand]
    private void OpenInEditor() => OpenFileRequested?.Invoke(true);

    [RelayCommand]
    private void OpenInDefaultApp() => OpenFileRequested?.Invoke(false);

    private async Task LoadAsync(string repositoryPath, FileChange? change, bool staged, bool forceLarge, Func<CancellationToken, Task<FileDiff>> load)
    {
        _lastLoad = load;
        _loading?.Cancel();
        _loading = new CancellationTokenSource();
        var token = _loading.Token;

        // A refresh of the same file: keep the rows (and the picked lines) unless the diff changed.
        var isReload = change is not null && Change is not null && State == DiffState.Lines &&
                       change.Path == Change.Path && staged == IsStaged;

        _repositoryPath = repositoryPath;
        Change = change;
        IsStaged = staged;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CanOpenFile));
        OnPropertyChanged(nameof(NoTextChangesText));

        if (change is null)
        {
            SetRows(null, []);
            State = DiffState.None;
            return;
        }

        if (!forceLarge && change.Kind != ChangeKind.Deleted && DiffService.IsLarge(repositoryPath, change.Path))
        {
            SetRows(null, []);
            var bytes = new FileInfo(Path.Combine(repositoryPath, change.Path.Replace('/', Path.DirectorySeparatorChar))).Length;
            LargeText = $"Large file: {bytes / 1048576.0:0.0} MB. Showing its diff may take a moment.";
            State = DiffState.TooLarge;
            return;
        }

        // Only show "Loading" if it takes a moment, so quick switches don't flicker.
        var indicator = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!isReload)
        {
            _ = ShowLoadingAfterDelayAsync(indicator.Token);
        }

        try
        {
            // Reading, parsing and pairing the lines happen in the background: a huge diff never freezes the window.
            var previous = CurrentDiff?.RawText;
            var (diff, rows, changedLines) = await Task.Run(async () =>
            {
                var loaded = await load(token);
                var changed = loaded.Hunks.Sum(hunk => hunk.Lines.Count(line => line.Kind != DiffLineKind.Context));
                if (loaded.IsBinary || (isReload && loaded.RawText == previous) || (!forceLarge && changed > MaxChangedLines))
                {
                    return (loaded, (List<DiffRowViewModel>)[], changed);
                }

                return (loaded, SideBySide.Build(loaded).Select(row => new DiffRowViewModel(row)).ToList(), changed);
            }, token);

            indicator.Cancel();
            if (token.IsCancellationRequested || (isReload && diff.RawText == previous))
            {
                return;
            }

            if (!forceLarge && !diff.IsBinary && changedLines > MaxChangedLines)
            {
                SetRows(null, []);
                LargeText = $"Large change: {changedLines:N0} changed lines. Showing them may take a moment.";
                State = DiffState.TooLarge;
                return;
            }

            SetRows(diff, rows);
            State = diff.IsBinary ? DiffState.Binary : rows.Count == 0 ? DiffState.NoTextChanges : DiffState.Lines;
            OnPropertyChanged(nameof(CanEditLines));
        }
        catch (OperationCanceledException)
        {
            // Another file was selected.
        }
        catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
            {
                ErrorText = exception.Message;
                State = DiffState.Error;
                MessageRaised?.Invoke($"Couldn't show the diff: {exception.Message}");
            }
        }
        finally
        {
            indicator.Cancel();
            indicator.Dispose();
        }
    }

    // ---- Search (Ctrl+F): every match on both sides, one of them current ----

    private readonly List<(int Row, DiffSide Side, int Start, int Length)> _matches = [];
    private readonly HashSet<int> _highlightedRows = [];

    [ObservableProperty]
    public partial bool IsSearchOpen { get; set; }

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    /// <summary>"Aa": only matches with the same upper and lower case.</summary>
    [ObservableProperty]
    public partial bool MatchCase { get; set; }

    /// <summary>The current match (an index into the matches), or -1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchSummary))]
    public partial int CurrentMatch { get; set; } = -1;

    /// <summary>"2 of 7", "No matches", or empty before typing.</summary>
    public string SearchSummary => SearchQuery.Length == 0 ? string.Empty
        : _matches.Count == 0 ? "No matches"
        : $"{CurrentMatch + 1} of {_matches.Count}";

    public bool HasNoMatches => SearchQuery.Length > 0 && _matches.Count == 0;

    /// <summary>Raised with the row of the current match, so the view scrolls to it.</summary>
    public event Action<DiffRowViewModel>? MatchShown;

    /// <summary>Ctrl+F: opens the bar (keeping what was searched last), or selects its text again.</summary>
    public void OpenSearch()
    {
        IsSearchOpen = true;
        Search(keepPosition: true);
    }

    [RelayCommand]
    private void CloseSearch()
    {
        IsSearchOpen = false;
        ClearHighlights();
        _matches.Clear();
        CurrentMatch = -1;
    }

    [RelayCommand]
    private void NextMatch() => MoveMatch(+1);

    [RelayCommand]
    private void PreviousMatch() => MoveMatch(-1);

    partial void OnSearchQueryChanged(string value) => Search(keepPosition: false);

    partial void OnMatchCaseChanged(bool value) => Search(keepPosition: false);

    private void MoveMatch(int step)
    {
        if (_matches.Count == 0)
        {
            return;
        }

        CurrentMatch = (CurrentMatch + step + _matches.Count) % _matches.Count;
        ApplyHighlights();
        MatchShown?.Invoke(Rows[_matches[CurrentMatch].Row]);
    }

    // Finds every match in the whole lines of both sides (old first, then new, top to bottom).
    private void Search(bool keepPosition)
    {
        (int Row, DiffSide Side, int Start, int Length)? previous = keepPosition && CurrentMatch >= 0 && CurrentMatch < _matches.Count ? _matches[CurrentMatch] : null;
        _matches.Clear();

        if (IsSearchOpen && SearchQuery.Length > 0)
        {
            var comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            for (var row = 0; row < Rows.Count; row++)
            {
                foreach (var side in new[] { DiffSide.Left, DiffSide.Right })
                {
                    if (!Rows[row].HasText(side) || Rows[row].FullLine(side) is not { } text)
                    {
                        continue;
                    }

                    for (var at = text.IndexOf(SearchQuery, comparison); at >= 0; at = text.IndexOf(SearchQuery, at + SearchQuery.Length, comparison))
                    {
                        _matches.Add((row, side, at, SearchQuery.Length));
                    }
                }
            }
        }

        CurrentMatch = _matches.Count == 0 ? -1 : previous is { } kept && _matches.IndexOf(kept) is >= 0 and var index ? index : 0;
        OnPropertyChanged(nameof(SearchSummary));
        OnPropertyChanged(nameof(HasNoMatches));
        ApplyHighlights();
        if (CurrentMatch >= 0)
        {
            MatchShown?.Invoke(Rows[_matches[CurrentMatch].Row]);
        }
    }

    private void ApplyHighlights()
    {
        ClearHighlights();
        foreach (var group in _matches.Select((match, index) => (match, index)).GroupBy(item => (item.match.Row, item.match.Side)))
        {
            var row = Rows[group.Key.Row];
            var highlights = group
                .Select(item =>
                {
                    var (start, length) = row.ShownRange(group.Key.Side, item.match.Start, item.match.Length);
                    return new Controls.TextHighlight(start, length, item.index == CurrentMatch);
                })
                .ToList();
            row.SetHighlights(group.Key.Side, highlights);
            _highlightedRows.Add(group.Key.Row);
        }
    }

    private void ClearHighlights()
    {
        foreach (var index in _highlightedRows.Where(index => index < Rows.Count))
        {
            Rows[index].SetHighlights(DiffSide.Left, []);
            Rows[index].SetHighlights(DiffSide.Right, []);
        }

        _highlightedRows.Clear();
    }

    // ---- The hovered hunk: its header shows Stage / Discard (like Fork) ----

    private int? _hoveredHunk;

    /// <summary>The pointer moved over a row of hunk <paramref name="hunk"/> (null: off the diff).</summary>
    public void HoverHunk(int? hunk)
    {
        if (hunk == _hoveredHunk)
        {
            return;
        }

        _hoveredHunk = hunk;
        UpdateBox();
    }

    // ---- The box (like Fork): around the picked or selected lines, else the hunk under the pointer, with its
    // Stage / Discard buttons at its top right ----

    private IReadOnlySet<DiffLineRef> _boxLines = new HashSet<DiffLineRef>();

    /// <summary>The first and last row the box goes around (null: no box).</summary>
    public (int First, int Last)? Box { get; private set; }

    /// <summary>The box is around chosen lines (picked, or under the text selection), not a whole hunk.</summary>
    public bool IsBoxLines { get; private set; }

    /// <summary>The side the chosen lines are on (each side is staged on its own); null for a hunk, or picks on both.</summary>
    public DiffSide? BoxSide { get; private set; }

    /// <summary>Raised when the box moves, grows or goes away.</summary>
    public event Action? BoxChanged;

    public bool HasBox => Box is not null;

    /// <summary>"Stage hunk", "Stage 3 lines", "Unstage 1 line"…</summary>
    public string BoxStageText => (IsStaged ? "Unstage " : "Stage ") +
        (!IsBoxLines ? "hunk" : _boxLines.Count == 1 ? "1 line" : $"{_boxLines.Count} lines");

    public string BoxDiscardText => "Discard…";

    /// <summary>The lines Enter and Del act on: the picked ones, else the changed lines under the text selection.</summary>
    public IReadOnlySet<DiffLineRef> ChosenLines => IsBoxLines ? _boxLines : new HashSet<DiffLineRef>();

    public bool HasChosenLines => IsBoxLines && _boxLines.Count > 0;

    [RelayCommand]
    private Task StageBoxAsync() => RequestAsync(DiffAction.ToggleStage, _boxLines.ToHashSet());

    [RelayCommand]
    private Task DiscardBoxAsync() => IsStaged ? Task.CompletedTask : RequestAsync(DiffAction.Discard, _boxLines.ToHashSet());

    private void UpdateBox()
    {
        (int First, int Last)? box = null;
        IReadOnlySet<DiffLineRef> lines = new HashSet<DiffLineRef>();
        var isLines = false;
        DiffSide? boxSide = null;

        if (CanEditLines)
        {
            if (_selection.Count > 0)
            {
                var picked = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].IsLeftSelected || Rows[i].IsRightSelected).ToList();
                if (picked.Count > 0)
                {
                    box = (picked[0], picked[^1]);
                    lines = _selection.ToHashSet();
                    isLines = true;
                    var left = picked.Any(i => Rows[i].IsLeftSelected);
                    var right = picked.Any(i => Rows[i].IsRightSelected);
                    boxSide = left && !right ? DiffSide.Left : right && !left ? DiffSide.Right : null;
                }
            }
            else if (HasTextSelection)
            {
                // The changed lines under the selection, on the side it's on (like Fork, one side at a time).
                var (start, end) = OrderedSelection();
                var chosen = new HashSet<DiffLineRef>();
                int? first = null;
                var last = 0;
                for (var i = start.Row; i <= end.Row && i < Rows.Count; i++)
                {
                    if (Rows[i].RefFor(_textSide) is { } line)
                    {
                        chosen.Add(line);
                        first ??= i;
                        last = i;
                    }
                }

                if (first is { } from)
                {
                    box = (from, last);
                    lines = chosen;
                    isLines = true;
                    boxSide = _textSide;
                }
            }

            if (box is null && _hoveredHunk is { } hunk)
            {
                var rows = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].HunkIndex == hunk).ToList();
                if (rows.Count > 0)
                {
                    box = (rows[0], rows[^1]);
                    lines = HunkLines(hunk);
                }
            }
        }

        if (box == Box && isLines == IsBoxLines && boxSide == BoxSide && lines.SetEquals(_boxLines))
        {
            return;
        }

        Box = box;
        IsBoxLines = isLines;
        BoxSide = boxSide;
        _boxLines = lines;
        OnPropertyChanged(nameof(HasBox));
        OnPropertyChanged(nameof(BoxStageText));
        OnPropertyChanged(nameof(HasChosenLines));
        BoxChanged?.Invoke();
    }

    // ---- Text selection: drag across one side like a read-only editor, then copy ----

    private DiffSide _textSide = DiffSide.Right;
    private (int Row, int Char)? _textAnchor;
    private (int Row, int Char) _textActive;
    private (int From, int To)? _highlighted;

    /// <summary>The side the text selection is on (dragging stays on it).</summary>
    public DiffSide TextSide => _textSide;

    public bool HasTextSelection => _textAnchor is { } anchor && anchor != _textActive;

    /// <summary>A click in the text: starts a selection there (or, with Shift, extends the one there is).</summary>
    public void BeginTextSelection(DiffRowViewModel row, DiffSide side, int position, bool extend)
    {
        var index = IndexOf(row);
        if (index < 0 || !row.HasText(side))
        {
            return;
        }

        if (!extend || _textAnchor is null || side != _textSide)
        {
            _textSide = side;
            _textAnchor = (index, position);
        }

        _textActive = (index, position);
        ApplyTextSelection();
    }

    /// <summary>Dragging: the selection runs from where it started to here.</summary>
    public void ExtendTextSelection(DiffRowViewModel row, int position)
    {
        var index = IndexOf(row);
        if (_textAnchor is null || index < 0)
        {
            return;
        }

        _textActive = (index, position);
        ApplyTextSelection();
    }

    /// <summary>Double-click: the word (or run of spaces, or of symbols) at <paramref name="position"/>.</summary>
    public void SelectWord(DiffRowViewModel row, DiffSide side, int position)
    {
        var index = IndexOf(row);
        if (index < 0 || !row.HasText(side))
        {
            return;
        }

        var (start, end) = WordAt(row.ShownText(side), position);
        _textSide = side;
        _textAnchor = (index, start);
        _textActive = (index, end);
        ApplyTextSelection();
    }

    /// <summary>Triple-click: the whole line, with its line break.</summary>
    public void SelectLine(DiffRowViewModel row, DiffSide side)
    {
        var index = IndexOf(row);
        if (index < 0 || !row.HasText(side))
        {
            return;
        }

        _textSide = side;
        _textAnchor = (index, 0);
        _textActive = (index, row.ShownText(side).Length + 1);
        ApplyTextSelection();
    }

    /// <summary>Ctrl+A: every line of one side (the side last selected on, else the new version).</summary>
    public void SelectAllText()
    {
        var side = Rows.Any(row => row.HasText(_textSide)) ? _textSide : _textSide == DiffSide.Left ? DiffSide.Right : DiffSide.Left;
        var first = -1;
        var last = -1;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].HasText(side))
            {
                first = first < 0 ? i : first;
                last = i;
            }
        }

        if (first < 0)
        {
            return;
        }

        _textSide = side;
        _textAnchor = (first, 0);
        _textActive = (last, Rows[last].ShownText(side).Length);
        ApplyTextSelection();
    }

    public void ClearTextSelection()
    {
        if (_highlighted is { } old)
        {
            for (var i = old.From; i <= old.To && i < Rows.Count; i++)
            {
                Rows[i].ClearTextSelection();
            }
        }

        _highlighted = null;
        _textAnchor = null;
        UpdateBox();
    }

    /// <summary>The selected text, whole (lines cut for display are copied in full), or null when nothing is selected.</summary>
    public string? GetSelectedText()
    {
        if (!HasTextSelection)
        {
            return null;
        }

        var (start, end) = OrderedSelection();
        var text = new System.Text.StringBuilder();
        for (var i = start.Row; i <= end.Row; i++)
        {
            var row = Rows[i];
            if (!row.HasText(_textSide))
            {
                continue;
            }

            var length = row.ShownText(_textSide).Length;
            var from = i == start.Row ? start.Char : 0;
            var to = i == end.Row ? end.Char : length + 1;
            text.Append(row.FullText(_textSide, from, Math.Min(to, length)));
            if (to > length)
            {
                text.Append(Environment.NewLine);
            }
        }

        return text.ToString();
    }

    private ((int Row, int Char) Start, (int Row, int Char) End) OrderedSelection()
    {
        var anchor = _textAnchor ?? _textActive;
        var active = _textActive;
        return anchor.Row < active.Row || (anchor.Row == active.Row && anchor.Char <= active.Char) ? (anchor, active) : (active, anchor);
    }

    // Highlights the selected rows, clearing rows that were highlighted and no longer are.
    private void ApplyTextSelection()
    {
        var (start, end) = OrderedSelection();
        if (_highlighted is { } old)
        {
            for (var i = old.From; i <= old.To && i < Rows.Count; i++)
            {
                if (i < start.Row || i > end.Row)
                {
                    Rows[i].ClearTextSelection();
                }
            }
        }

        for (var i = start.Row; i <= end.Row; i++)
        {
            var row = Rows[i];
            if (!row.HasText(_textSide))
            {
                row.ClearTextSelection();
                continue;
            }

            var length = row.ShownText(_textSide).Length;
            var from = Math.Clamp(i == start.Row ? start.Char : 0, 0, length + 1);
            var to = Math.Clamp(i == end.Row ? end.Char : length + 1, from, length + 1);
            row.SetTextSelection(_textSide, from, to);
        }

        _highlighted = (start.Row, end.Row);
        UpdateBox();
    }

    // Letters, digits and _ make a word; a run of spaces or of other symbols is selected together too.
    private static (int Start, int End) WordAt(string text, int position)
    {
        if (text.Length == 0)
        {
            return (0, 0);
        }

        static int Kind(char c) => char.IsLetterOrDigit(c) || c == '_' ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
        var at = Math.Clamp(position, 0, text.Length - 1);
        var kind = Kind(text[at]);
        var start = at;
        var end = at + 1;
        while (start > 0 && Kind(text[start - 1]) == kind)
        {
            start--;
        }

        while (end < text.Length && Kind(text[end]) == kind)
        {
            end++;
        }

        return (start, end);
    }

    private void SetRows(FileDiff? diff, IReadOnlyList<DiffRowViewModel> rows)
    {
        CurrentDiff = diff;
        Rows = rows;
        _textAnchor = null;
        _highlighted = null;
        _highlightedRows.Clear();
        _hoveredHunk = null;
        if (IsSearchOpen)
        {
            Search(keepPosition: true); // the same search on the new rows (a refresh, or another file)
        }
        _selection.Clear();
        _anchor = null;
        NotifySelectionChanged();
        OnPropertyChanged(nameof(CanEditLines));
    }

    private async Task ShowLoadingAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(150, cancellationToken);
            State = DiffState.Loading;
        }
        catch (OperationCanceledException)
        {
            // Loaded quickly (or another file was picked): no indicator needed.
        }
    }

    [RelayCommand]
    private Task LoadAnywayAsync() =>
        _repositoryPath is null || _lastLoad is null ? Task.CompletedTask : LoadAsync(_repositoryPath, Change, IsStaged, forceLarge: true, _lastLoad);
}
