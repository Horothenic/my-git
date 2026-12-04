using Avalonia;
using Avalonia.Controls;
using MyGit.Core.Settings;

namespace MyGit.App.Controls;

/// <summary>
/// Remembers where a GridSplitter was dragged, between sessions: <c>controls:SplitterMemory.Key="History.Branches"</c>.
/// The size kept is the splitter's fixed-size neighbor (the one that isn't "*"), within its MinWidth / MaxWidth.
/// </summary>
public static class SplitterMemory
{
    /// <summary>Where the sizes are saved (set once at startup).</summary>
    public static AppSettingsStore? Store { get; set; }

    public static readonly AttachedProperty<string?> KeyProperty =
        AvaloniaProperty.RegisterAttached<GridSplitter, string?>("Key", typeof(SplitterMemory));

    static SplitterMemory()
    {
        KeyProperty.Changed.AddClassHandler<GridSplitter>((splitter, _) =>
        {
            splitter.AttachedToVisualTree -= Restore;
            splitter.AttachedToVisualTree += Restore;
            splitter.DragCompleted -= Save;
            splitter.DragCompleted += Save;
        });
    }

    public static string? GetKey(GridSplitter splitter) => splitter.GetValue(KeyProperty);

    public static void SetKey(GridSplitter splitter, string? value) => splitter.SetValue(KeyProperty, value);

    private static void Restore(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is GridSplitter splitter && GetKey(splitter) is { } key && Store?.Settings.SplitterSizes.GetValueOrDefault(key) is { } saved && saved > 0)
        {
            Resize(splitter, saved);
        }
    }

    private static void Save(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        if (sender is GridSplitter splitter && GetKey(splitter) is { } key && Store is { } store && Size(splitter) is { } size)
        {
            store.Settings.SplitterSizes[key] = Math.Round(size);
            store.Save();
        }
    }

    private static double? Size(GridSplitter splitter) => Neighbor(splitter) switch
    {
        ColumnDefinition column => column.ActualWidth,
        RowDefinition row => row.ActualHeight,
        _ => null,
    };

    private static void Resize(GridSplitter splitter, double size)
    {
        switch (Neighbor(splitter))
        {
            case ColumnDefinition column:
                column.Width = new GridLength(Math.Clamp(size, column.MinWidth, column.MaxWidth));
                break;
            case RowDefinition row:
                row.Height = new GridLength(Math.Clamp(size, row.MinHeight, row.MaxHeight));
                break;
        }
    }

    // The definition before or after the splitter that has a fixed size (the "*" one takes the rest).
    private static DefinitionBase? Neighbor(GridSplitter splitter)
    {
        if (splitter.Parent is not Grid grid)
        {
            return null;
        }

        if (splitter.ResizeDirection == GridResizeDirection.Rows)
        {
            var index = Grid.GetRow(splitter);
            return new[] { index - 1, index + 1 }
                .Where(i => i >= 0 && i < grid.RowDefinitions.Count)
                .Select(i => grid.RowDefinitions[i])
                .FirstOrDefault(row => !row.Height.IsStar);
        }

        var at = Grid.GetColumn(splitter);
        return new[] { at - 1, at + 1 }
            .Where(i => i >= 0 && i < grid.ColumnDefinitions.Count)
            .Select(i => grid.ColumnDefinitions[i])
            .FirstOrDefault(column => !column.Width.IsStar);
    }
}
