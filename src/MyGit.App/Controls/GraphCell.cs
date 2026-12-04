using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MyGit.Core.History;

namespace MyGit.App.Controls;

/// <summary>
/// Draws the commit graph for one row of the History list: the lines passing through,
/// the lines joining this commit, and its dot. Lanes are <see cref="LaneWidth"/> apart.
/// </summary>
public sealed class GraphCell : Control
{
    public const double LaneWidth = 14;

    public static readonly StyledProperty<GraphRow?> RowProperty =
        AvaloniaProperty.Register<GraphCell, GraphRow?>(nameof(Row));

    public static readonly StyledProperty<string?> ShaProperty =
        AvaloniaProperty.Register<GraphCell, string?>(nameof(Sha));

    public static readonly StyledProperty<GraphPalette?> PaletteProperty =
        AvaloniaProperty.Register<GraphCell, GraphPalette?>(nameof(Palette));

    static GraphCell()
    {
        AffectsRender<GraphCell>(RowProperty, ShaProperty, PaletteProperty);
        AffectsMeasure<GraphCell>(RowProperty);
    }

    /// <summary>The commit this row is for.</summary>
    public string? Sha
    {
        get => GetValue(ShaProperty);
        set => SetValue(ShaProperty, value);
    }

    /// <summary>Which lines are yours (blue) and which branch the others belong to.</summary>
    public GraphPalette? Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public GraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new((Row?.LaneCount ?? 1) * LaneWidth + 4, 0);

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row)
        {
            return;
        }

        var palette = Palette ?? GraphPalette.Empty;
        var sha = Sha ?? string.Empty;
        var height = Bounds.Height;
        var middle = height / 2;

        foreach (var edge in row.Edges)
        {
            // Your lines are a little thicker, so your branch stands out from what it's based on.
            var brush = palette.EdgeBrush(sha, row, edge);
            var pen = new Pen(brush, ReferenceEquals(brush, GraphPalette.Yours) ? 2.5 : 2);

            var start = edge.Half == GraphHalf.Top ? new Point(X(edge.From), 0) : new Point(X(edge.From), middle);
            var end = edge.Half == GraphHalf.Top ? new Point(X(edge.To), middle) : new Point(X(edge.To), height);

            if (start.X == end.X)
            {
                context.DrawLine(pen, start, end);
            }
            else
            {
                // A soft curve between lanes reads better than a diagonal.
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(start, isFilled: false);
                    g.CubicBezierTo(new Point(start.X, (start.Y + end.Y) / 2), new Point(end.X, (start.Y + end.Y) / 2), end);
                    g.EndFigure(isClosed: false);
                }

                context.DrawGeometry(null, pen, geometry);
            }
        }

        var node = new Point(X(row.NodeLane), middle);
        context.DrawEllipse(palette.NodeBrush(sha, row), new Pen(Brushes.Transparent), node, 4.5, 4.5);
    }

    private static double X(int lane) => lane * LaneWidth + LaneWidth / 2 + 2;
}
