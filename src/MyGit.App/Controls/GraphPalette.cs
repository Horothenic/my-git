using Avalonia.Media;
using MyGit.Core.History;

namespace MyGit.App.Controls;

/// <summary>
/// How History colors its graph: your commits (on your branch, on none of the other shown branches) are blue; a
/// pinned branch's line has that branch's color; the main branch and everything else are grey.
/// </summary>
public sealed class GraphPalette
{
    public static readonly IBrush Yours = new SolidColorBrush(Color.Parse("#378ADD"));
    public static readonly IBrush Grey = new SolidColorBrush(Color.Parse("#8B929C"));

    // Pinned branches, in pin order (the main branch stays grey).
    private static readonly IBrush[] PinBrushes =
    [
        new SolidColorBrush(Color.Parse("#B18AE8")),
        new SolidColorBrush(Color.Parse("#3FBFA0")),
        new SolidColorBrush(Color.Parse("#D9A23B")),
        new SolidColorBrush(Color.Parse("#E07BA8")),
        new SolidColorBrush(Color.Parse("#E5835E")),
    ];

    private readonly IReadOnlySet<string>? _own;
    private readonly string? _current;
    private readonly Dictionary<string, IBrush> _branchBrushes = new(StringComparer.Ordinal);

    /// <param name="own">Your commits; null when no other branch is shown (then everything is yours).</param>
    /// <param name="current">The branch you're on (null when detached).</param>
    /// <param name="pinned">The pinned branches, in pin order.</param>
    /// <param name="mainBranch">The repository's main branch: grey even when pinned.</param>
    public GraphPalette(IReadOnlySet<string>? own, string? current, IReadOnlyList<string> pinned, string? mainBranch)
    {
        _own = own;
        _current = current;
        var next = 0;
        foreach (var branch in pinned.Where(branch => branch != current))
        {
            _branchBrushes[branch] = branch == mainBranch ? Grey : PinBrushes[next++ % PinBrushes.Length];
        }
    }

    /// <summary>A palette for no repository: everything blue.</summary>
    public static GraphPalette Empty { get; } = new(null, null, [], null);

    /// <summary>False when other branches are shown and this commit isn't yours (its row is dimmed).</summary>
    public bool IsYours(string sha) => _own is null || _own.Contains(sha);

    /// <summary>The color of a shown branch (blue for the one you're on).</summary>
    public IBrush BrushForBranch(string branch) =>
        branch == _current ? Yours : _branchBrushes.GetValueOrDefault(branch, Grey);

    public IBrush NodeBrush(string sha, GraphRow row) => IsYours(sha) ? Yours : OwnerBrush(row.NodeOwner);

    public IBrush EdgeBrush(string sha, GraphRow row, GraphEdge edge)
    {
        // A line down to one of your commits is yours. So is the line from your first commit down to where your
        // branch started (it's still your branch's line, though the commit it reaches isn't yours). A merge's other
        // parents keep their own color: that's what got merged in.
        if (edge.Toward is { } toward && IsYours(toward))
        {
            return Yours;
        }

        if (edge.Half == GraphHalf.Bottom && IsYours(sha) && edge == FirstParentEdge(row))
        {
            return Yours;
        }

        return OwnerBrush(edge.Owner);
    }

    // The layout adds the lines down to the parents first and in order, so the first one leaving the dot is the
    // line to the first parent.
    private static GraphEdge? FirstParentEdge(GraphRow row) =>
        row.Edges.FirstOrDefault(edge => edge.Half == GraphHalf.Bottom && edge.From == row.NodeLane) is { Toward: not null } first ? first : null;

    private IBrush OwnerBrush(string? owner) =>
        owner is not null && _branchBrushes.TryGetValue(owner, out var brush) ? brush : Grey;
}
