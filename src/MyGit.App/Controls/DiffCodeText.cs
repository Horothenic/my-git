using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyGit.App.Controls;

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

    // The width that marks a selected line break (like an editor shows past the end of a selected line).
    private const double LineBreakWidth = 6;

    static DiffCodeText()
    {
        AffectsRender<DiffCodeText>(SelectionStartProperty, SelectionEndProperty, SelectionBrushProperty);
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
