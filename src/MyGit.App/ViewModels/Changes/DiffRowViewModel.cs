using CommunityToolkit.Mvvm.ComponentModel;
using MyGit.Core.Diffs;

namespace MyGit.App.ViewModels.Changes;

public enum DiffSide
{
    Left,
    Right,
}

/// <summary>
/// One row of the side-by-side diff, flattened for binding.
/// Changed lines can be picked (clicked) to stage, unstage or discard just them.
/// </summary>
public sealed partial class DiffRowViewModel : ObservableObject
{
    public DiffRowViewModel(SideBySideRow row)
    {
        IsHunkHeader = row.Kind == SideBySideRowKind.HunkHeader;
        HunkHeader = row.HunkHeader ?? string.Empty;
        HunkIndex = row.HunkIndex;

        LeftNumber = row.Left?.OldNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        LeftText = Shorten(row.Left?.Text);
        _leftFull = row.Left?.Text;
        IsLeftRemoved = row.Left?.Kind == DiffLineKind.Removed;
        IsLeftEmpty = row.Kind == SideBySideRowKind.Change && row.Left is null;
        LeftRef = IsLeftRemoved ? new DiffLineRef(row.HunkIndex, row.LeftIndex) : null;

        RightNumber = row.Right?.NewNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        RightText = Shorten(row.Right?.Text);
        _rightFull = row.Right?.Text;
        IsRightAdded = row.Right?.Kind == DiffLineKind.Added;
        IsRightEmpty = row.Kind == SideBySideRowKind.Change && row.Right is null;
        RightRef = IsRightAdded ? new DiffLineRef(row.HunkIndex, row.RightIndex) : null;
    }

    public bool IsHunkHeader { get; }

    public bool IsLine => !IsHunkHeader;

    public string HunkHeader { get; }

    public int HunkIndex { get; }

    public string LeftNumber { get; }

    public string LeftText { get; }

    /// <summary>The most characters of one line that are shown (staging still uses the whole line).</summary>
    public const int MaxShownCharacters = 400;

    // Unity writes some assets (font atlases) as one line of millions of characters; laying that out freezes the view.
    private static string Shorten(string? text) =>
        text is null ? string.Empty
        : text.Length <= MaxShownCharacters ? text
        : $"{text[..MaxShownCharacters]} … (+{text.Length - MaxShownCharacters:N0} more characters)";

    public bool IsLeftRemoved { get; }

    /// <summary>The left side has no line on this row (a pure addition): shown dim.</summary>
    public bool IsLeftEmpty { get; }

    /// <summary>Which diff line the left side is, when it's a removal that can be picked.</summary>
    public DiffLineRef? LeftRef { get; }

    public string RightNumber { get; }

    public string RightText { get; }

    public bool IsRightAdded { get; }

    public bool IsRightEmpty { get; }

    /// <summary>Which diff line the right side is, when it's an addition that can be picked.</summary>
    public DiffLineRef? RightRef { get; }

    [ObservableProperty]
    public partial bool IsLeftSelected { get; set; }

    [ObservableProperty]
    public partial bool IsRightSelected { get; set; }

    public DiffLineRef? RefFor(DiffSide side) => side == DiffSide.Left ? LeftRef : RightRef;

    // ---- Text selection (drawn by the view; owned by DiffViewModel, which spans rows) ----

    private readonly string? _leftFull;
    private readonly string? _rightFull;

    [ObservableProperty]
    public partial int LeftSelectionStart { get; set; }

    [ObservableProperty]
    public partial int LeftSelectionEnd { get; set; }

    [ObservableProperty]
    public partial int RightSelectionStart { get; set; }

    [ObservableProperty]
    public partial int RightSelectionEnd { get; set; }

    /// <summary>True when this side has a line (not a hunk header, not the blank side of an added or removed line).</summary>
    public bool HasText(DiffSide side) => IsLine && (side == DiffSide.Left ? _leftFull : _rightFull) is not null;

    /// <summary>The text as shown (long lines are cut).</summary>
    public string ShownText(DiffSide side) => side == DiffSide.Left ? LeftText : RightText;

    /// <summary>
    /// The real text from shown position <paramref name="start"/> to <paramref name="end"/>, so copying a cut line
    /// still copies all of it. Positions in the "… (+N more characters)" note count as the end of the line.
    /// </summary>
    public string FullText(DiffSide side, int start, int end)
    {
        var full = (side == DiffSide.Left ? _leftFull : _rightFull) ?? string.Empty;
        var shortened = full.Length > MaxShownCharacters;
        int Map(int position) => shortened && position > MaxShownCharacters ? full.Length : Math.Min(position, full.Length);
        var from = Map(start);
        return full[from..Math.Max(from, Map(end))];
    }

    /// <summary>Highlights characters <paramref name="start"/> to <paramref name="end"/> of one side (and none of the other).</summary>
    public void SetTextSelection(DiffSide side, int start, int end)
    {
        (LeftSelectionStart, LeftSelectionEnd) = side == DiffSide.Left ? (start, end) : (0, 0);
        (RightSelectionStart, RightSelectionEnd) = side == DiffSide.Right ? (start, end) : (0, 0);
    }

    // ---- Search matches (Ctrl+F) and the hovered hunk ----

    /// <summary>Search matches on the old side, in shown-text positions; the current one has IsCurrent.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Controls.TextHighlight> LeftHighlights { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Controls.TextHighlight> RightHighlights { get; set; } = [];

    /// <summary>The pointer is over this hunk (its header shows Stage / Discard).</summary>
    [ObservableProperty]
    public partial bool IsHunkHovered { get; set; }

    /// <summary>The whole line, for searching (not the cut one shown).</summary>
    public string? FullLine(DiffSide side) => side == DiffSide.Left ? _leftFull : _rightFull;

    /// <summary>Where a match at <paramref name="start"/> in the whole line shows: past the cut, it marks the "… more" note.</summary>
    public (int Start, int Length) ShownRange(DiffSide side, int start, int length)
    {
        var shown = ShownText(side).Length;
        var full = FullLine(side)?.Length ?? 0;
        if (full <= MaxShownCharacters || start + length <= MaxShownCharacters)
        {
            return (start, length);
        }

        return start >= MaxShownCharacters ? (MaxShownCharacters, shown - MaxShownCharacters) : (start, MaxShownCharacters - start);
    }

    public void SetHighlights(DiffSide side, IReadOnlyList<Controls.TextHighlight> highlights)
    {
        if (side == DiffSide.Left)
        {
            LeftHighlights = highlights;
        }
        else
        {
            RightHighlights = highlights;
        }
    }

    public void ClearTextSelection()
    {
        LeftSelectionStart = LeftSelectionEnd = 0;
        RightSelectionStart = RightSelectionEnd = 0;
    }

    public void SetSelected(DiffSide side, bool selected)
    {
        if (side == DiffSide.Left)
        {
            IsLeftSelected = selected;
        }
        else
        {
            IsRightSelected = selected;
        }
    }
}
