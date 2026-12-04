using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace MyGit.App.Views;

/// <summary>
/// Shows <see cref="CardView"/> popups inside the main window, like the branch picker: the window dims and the card
/// sits in the middle, never bigger than the window. Cards stack (Clone can open Sign in on top); only the top one
/// takes Esc (cancel) and Enter (its "default" button). When one closes, focus goes back where it was.
/// </summary>
public sealed class DialogHost : Panel
{
    private const double Gap = 40; // the card keeps this much window around it

    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#73000000"));

    private TopLevel? _topLevel;

    public DialogHost()
    {
        // Esc and Enter for the top card, caught on the window (after the card's own handlers, e.g. a list's Esc),
        // so they work even when the focus isn't inside the card.
        AttachedToVisualTree += (_, _) =>
        {
            _topLevel = TopLevel.GetTopLevel(this);
            _topLevel?.AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
        };
        DetachedFromVisualTree += (_, _) => _topLevel?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);

        SizeChanged += (_, _) =>
        {
            foreach (var card in Cards)
            {
                Clamp(card);
            }
        };
    }

    /// <summary>True while a card is open: the window's own shortcuts wait.</summary>
    public bool IsOpen => Children.Count > 0;

    private IEnumerable<CardView> Cards =>
        Children.OfType<Panel>().Select(overlay => overlay.Children[0]).OfType<Border>().Select(frame => frame.Child).OfType<CardView>();

    public Task ShowAsync(CardView card)
    {
        var done = new TaskCompletionSource();
        var focusBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as IInputElement;

        var frame = new Border
        {
            Child = card,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };
        frame.Classes.Add("palette");
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle); // Tab stays in the card

        var overlay = new Panel
        {
            Background = Dim,
            Opacity = 0,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) }],
        };
        overlay.Children.Add(frame);

        card.Host = this;
        card.Closed += () =>
        {
            Children.Remove(overlay);
            done.TrySetResult();
            if (Cards.LastOrDefault() is { } below)
            {
                FocusFirst(below); // the card under it gets the keys again
            }
            else
            {
                focusBefore?.Focus();
            }
        };

        Children.Add(overlay);
        Clamp(card);
        Dispatcher.UIThread.Post(() =>
        {
            overlay.Opacity = 1;
            FocusFirst(card);
            card.RaiseOpened();
        }, DispatcherPriority.Loaded);

        return done.Task;
    }

    /// <summary>Esc from the window: cancels the top card. False when none is open.</summary>
    public bool CancelTop()
    {
        if (Cards.LastOrDefault() is not { } top)
        {
            return false;
        }

        top.Cancel();
        return true;
    }

    private void Clamp(CardView card)
    {
        card.MaxWidth = Math.Max(240, Bounds.Width - Gap);
        card.MaxHeight = Math.Max(160, Bounds.Height - Gap);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Cards.LastOrDefault() is not { } card)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            card.Cancel();
            e.Handled = true;
            return;
        }

        // Enter presses the card's default button, unless the focus is in a box that takes new lines.
        if (e.Key == Key.Enter && e.Source is not TextBox { AcceptsReturn: true } && DefaultButton(card) is { } button)
        {
            if (ControlAutomationPeer.CreatePeerForElement(button) is IInvokeProvider invoke)
            {
                invoke.Invoke();
            }

            e.Handled = true;
        }
    }

    private static Button? DefaultButton(CardView card) =>
        card.GetLogicalDescendants().OfType<Button>().FirstOrDefault(button =>
            button.Classes.Contains("default") && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);

    // The card's own focus (set in Opened) wins; this makes sure keys reach the card even when it sets none.
    private static void FocusFirst(CardView card)
    {
        if (card.IsKeyboardFocusWithin)
        {
            return;
        }

        var first = card.GetLogicalDescendants().OfType<InputElement>().FirstOrDefault(element =>
            element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled);
        (first ?? (IInputElement)card).Focus();
    }
}
