using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyGit.App.Controls;

/// <summary>A search match in a diff line: characters <paramref name="Start"/> for <paramref name="Length"/>.</summary>
public sealed record TextHighlight(int Start, int Length, bool IsCurrent);

/// <summary>
/// One side of a diff line, with a text-selection highlight drawn behind it. The selection is owned by the view model
/// (it spans many rows, and rows are recycled as the list scrolls), so this only draws it: characters
/// <see cref="SelectionStart"/> to <see cref="SelectionEnd"/>, and an end past the text marks the line break as selected.
/// </summary>
public sealed class DiffCodeText : TextBlock
{
    public static readonly StyledProperty<int> SelectionStartProperty = AvaloniaProperty.Register<DiffCodeText, int>(nameof(SelectionStart));

    public static readonly StyledProperty<int> SelectionEndProperty = AvaloniaProperty.Register<DiffCodeText, int>(nameof(SelectionEnd));

    public static readonly StyledProperty<IBrush?> SelectionBrushProperty = AvaloniaProperty.Register<DiffCodeText, IBrush?>(nameof(SelectionBrush));

    /// <summary>Search matches (Ctrl+F) to mark behind the text.</summary>
    public static readonly StyledProperty<IReadOnlyList<TextHighlight>?> HighlightsProperty =
        AvaloniaProperty.Register<DiffCodeText, IReadOnlyList<TextHighlight>?>(nameof(Highlights));

    public static readonly StyledProperty<IBrush?> MatchBrushProperty = AvaloniaProperty.Register<DiffCodeText, IBrush?>(nameof(MatchBrush));

    public static readonly StyledProperty<IBrush?> CurrentMatchBrushProperty = AvaloniaProperty.Register<DiffCodeText, IBrush?>(nameof(CurrentMatchBrush));

    // The width that marks a selected line break (like an editor shows past the end of a selected line).
    private const double LineBreakWidth = 6;

    static DiffCodeText()
    {
        AffectsRender<DiffCodeText>(SelectionStartProperty, SelectionEndProperty, SelectionBrushProperty, HighlightsProperty, MatchBrushProperty, CurrentMatchBrushProperty);
    }

    public IReadOnlyList<TextHighlight>? Highlights
    {
        get => GetValue(HighlightsProperty);
        set => SetValue(HighlightsProperty, value);
    }

    public IBrush? MatchBrush
    {
        get => GetValue(MatchBrushProperty);
        set => SetValue(MatchBrushProperty, value);
    }

    public IBrush? CurrentMatchBrush
    {
        get => GetValue(CurrentMatchBrushProperty);
        set => SetValue(CurrentMatchBrushProperty, value);
    }

    public int SelectionStart
    {
        get => GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    public int SelectionEnd
    {
        get => GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    public IBrush? SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    /// <summary>The character position nearest to <paramref name="point"/> (in this control's coordinates).</summary>
    public int CharacterAt(Point point)
    {
        var length = Text?.Length ?? 0;
        if (length == 0)
        {
            return 0;
        }

        var hit = TextLayout.HitTestPoint(new Point(point.X - Padding.Left, point.Y - Padding.Top));
        return Math.Clamp(hit.TextPosition, 0, length);
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        // Search matches first, so a selection over them still shows.
        if (Highlights is { Count: > 0 } highlights)
        {
            var textLength = Text?.Length ?? 0;
            using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                foreach (var highlight in highlights)
                {
                    var from = Math.Clamp(highlight.Start, 0, textLength);
                    var count = Math.Clamp(highlight.Length, 0, textLength - from);
                    if ((highlight.IsCurrent ? CurrentMatchBrush : MatchBrush) is { } matchBrush && count > 0)
                    {
                        foreach (var rect in TextLayout.HitTestTextRange(from, count))
                        {
                            context.FillRectangle(matchBrush, rect, 2);
                        }
                    }
                }
            }
        }

        var start = SelectionStart;
        var end = SelectionEnd;
        if (end > start && SelectionBrush is { } brush)
        {
            var length = Text?.Length ?? 0;
            using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                var textEnd = Math.Min(end, length);
                if (textEnd > start)
                {
                    foreach (var rect in TextLayout.HitTestTextRange(start, textEnd - start))
                    {
                        context.FillRectangle(brush, rect);
                    }
                }

                if (end > length)
                {
                    // The line break: a small block after the last character.
                    var caret = TextLayout.HitTestTextPosition(length);
                    var height = caret.Height > 0 ? caret.Height : TextLayout.Height;
                    context.FillRectangle(brush, new Rect(caret.X, caret.Y, LineBreakWidth, height));
                }
            }
        }

        base.RenderTextLayout(context, origin);
    }
}
