using Avalonia;
using Avalonia.Controls;

namespace MyGit.App.Views;

/// <summary>
/// A popup that lives in the main window (a card over the dimmed window), shown by <see cref="DialogHost"/>.
/// Same shape as a Window for the dialogs that used to be windows: <see cref="Opened"/> once it's on screen,
/// <see cref="Close"/> when it's done. Esc runs <see cref="Cancel"/>; Enter presses the button with the
/// "default" class.
/// </summary>
public class CardView : UserControl
{
    /// <summary>What it is, e.g. "Create pull request" (for screen readers; the card shows its own heading).</summary>
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<CardView, string>(nameof(Title), string.Empty);

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The host showing it (to open another card on top, e.g. a confirm).</summary>
    public DialogHost? Host { get; internal set; }

    public CardView()
    {
        Focusable = true;
    }

    public bool IsClosed { get; private set; }

    /// <summary>Raised once the card is on screen (focus goes here).</summary>
    public event Action? Opened;

    /// <summary>Raised when it closes, by a button or Esc.</summary>
    public event Action? Closed;

    /// <summary>Runs when Esc closes it (stop what it's waiting for, like a clone or the GitHub sign-in).</summary>
    public Action? Cancelling { get; set; }

    public void Close()
    {
        if (IsClosed)
        {
            return;
        }

        IsClosed = true;
        Closed?.Invoke();
    }

    /// <summary>Esc: like the Cancel button.</summary>
    public virtual void Cancel()
    {
        Cancelling?.Invoke();
        Close();
    }

    internal void RaiseOpened() => Opened?.Invoke();
}
