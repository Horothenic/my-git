using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace MyGit.App.Controls;

/// <summary>
/// Opens and closes an in-window popup (the branch picker, the palette, toasts, the bell's list) with a short fade,
/// its content growing in slightly. Use <c>controls:PopupFade.IsOpen="{Binding …}"</c> instead of IsVisible: the
/// popup stays visible while it fades out, then hides, so closing never just blinks away.
/// </summary>
public static class PopupFade
{
    /// <summary>How long opening and closing take.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(140);

    public static readonly AttachedProperty<bool> IsOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsOpen", typeof(PopupFade));

    // The content's size while hidden: it grows to full size as it fades in.
    private static readonly ITransform Shrunk = TransformOperations.Parse("scale(0.97)");
    private static readonly ITransform Full = TransformOperations.Parse("scale(1)");

    static PopupFade()
    {
        IsOpenProperty.Changed.AddClassHandler<Control>((control, e) => OnIsOpenChanged(control, e.GetNewValue<bool>()));
    }

    public static bool GetIsOpen(Control control) => control.GetValue(IsOpenProperty);

    public static void SetIsOpen(Control control, bool value) => control.SetValue(IsOpenProperty, value);

    private static void OnIsOpenChanged(Control control, bool open)
    {
        Prepare(control);
        var content = (control as Decorator)?.Child ?? control;

        if (open)
        {
            if (!control.IsVisible)
            {
                control.Opacity = 0;
                content.RenderTransform = Shrunk;
                control.IsVisible = true;
            }

            control.IsHitTestVisible = true;

            // After the first layout, so the change is animated rather than applied at once.
            Dispatcher.UIThread.Post(() =>
            {
                if (GetIsOpen(control))
                {
                    control.Opacity = 1;
                    content.RenderTransform = Full;
                }
            }, DispatcherPriority.Render);
        }
        else
        {
            control.IsHitTestVisible = false; // clicks go through while it fades out
            control.Opacity = 0;
            content.RenderTransform = Shrunk;
            DispatcherTimer.RunOnce(() =>
            {
                if (!GetIsOpen(control))
                {
                    control.IsVisible = false;
                }
            }, Duration);
        }
    }

    // The transitions, added once; hidden until the first open.
    private static void Prepare(Control control)
    {
        if (control.Transitions is { Count: > 0 })
        {
            return;
        }

        var easing = new Avalonia.Animation.Easings.CubicEaseOut();
        control.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = Duration, Easing = easing }];

        if ((control as Decorator)?.Child is { } content && content != control)
        {
            content.RenderTransformOrigin = RelativePoint.Center;
            content.Transitions = [new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = Duration, Easing = easing }];
        }
        else
        {
            control.RenderTransformOrigin = RelativePoint.Center;
            control.Transitions.Add(new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = Duration, Easing = easing });
        }
    }
}
