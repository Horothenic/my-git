using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Material.Icons;
using Material.Icons.Avalonia;

namespace MyGit.App.Controls;

/// <summary>
/// A button's icon and label that say what's running while it runs: the icon turns into the spinner and the label
/// into <see cref="BusyText"/> ("Push stack" → "Pushing…"). The same whether you pressed it or an agent is doing it.
/// </summary>
public sealed class BusyLabel : StackPanel
{
    public static readonly StyledProperty<MaterialIconKind> IconProperty =
        AvaloniaProperty.Register<BusyLabel, MaterialIconKind>(nameof(Icon));

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<BusyLabel, string?>(nameof(Text));

    public static readonly StyledProperty<string?> BusyTextProperty =
        AvaloniaProperty.Register<BusyLabel, string?>(nameof(BusyText));

    public static readonly StyledProperty<bool> IsBusyProperty =
        AvaloniaProperty.Register<BusyLabel, bool>(nameof(IsBusy));

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<BusyLabel, double>(nameof(IconSize), 16);

    private readonly MaterialIcon _icon = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };

    public BusyLabel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        Children.Add(_icon);
        Children.Add(_text);
        Update();
    }

    public MaterialIconKind Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The label while it runs, e.g. "Pushing…".</summary>
    public string? BusyText
    {
        get => GetValue(BusyTextProperty);
        set => SetValue(BusyTextProperty, value);
    }

    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty || change.Property == TextProperty || change.Property == BusyTextProperty
            || change.Property == IsBusyProperty || change.Property == IconSizeProperty)
        {
            Update();
        }
    }

    private void Update()
    {
        _icon.Kind = IsBusy ? MaterialIconKind.Loading : Icon;
        _icon.Width = _icon.Height = IconSize;
        _icon.Classes.Set("spin", IsBusy);
        _text.Text = IsBusy ? BusyText ?? Text : Text;
    }
}
