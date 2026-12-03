using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MyGit.App.ViewModels;

public enum ToastKind
{
    Success,
    Warning,
    Error,
}

/// <summary>A button in a toast that does the next step, e.g. "Open on GitHub", "Sign in", "Fetch".</summary>
public sealed record ToastAction(string Label, Action Run);

/// <summary>One notification: a toast while it's showing, then a line in the bell's list.</summary>
public sealed partial class ToastViewModel : ObservableObject
{
    private readonly NotificationsViewModel _owner;

    public ToastViewModel(NotificationsViewModel owner, ToastKind kind, string title, string? details, IReadOnlyList<ToastAction> actions, bool sticky)
    {
        _owner = owner;
        Kind = kind;
        (Title, Body) = Split(title);
        Details = details;
        Actions = actions;
        IsSticky = sticky;
        Time = DateTime.Now;
        Remaining = FullDuration;
    }

    /// <summary>How long it stays when it goes by itself: longer when it has a button (Undo, Switch to it).</summary>
    public TimeSpan FullDuration => Actions.Count > 0 ? NotificationsViewModel.SuccessWithActionDuration : NotificationsViewModel.SuccessDuration;

    public ToastKind Kind { get; }

    public string Title { get; }

    /// <summary>The rest of a long message, under the title in normal weight (null when it's all one sentence).</summary>
    public string? Body { get; }

    public bool HasBody => Body is not null;

    /// <summary>The whole message (title and body), for the bell's list and Copy.</summary>
    public string Text => Body is null ? Title : $"{Title} {Body}";

    // "Switched to x. Your changes clash…" → title "Switched to x.", body "Your changes clash…". Short ones stay whole.
    private static (string Title, string? Body) Split(string message)
    {
        const int ShortEnough = 60;
        var end = message.IndexOf(". ", StringComparison.Ordinal);
        return message.Length <= ShortEnough || end < 0 || end + 1 >= message.Length
            ? (message, null)
            : (message[..(end + 1)], message[(end + 2)..].Trim());
    }

    /// <summary>git's own output, behind "Show details" (null when there's none).</summary>
    public string? Details { get; }

    public IReadOnlyList<ToastAction> Actions { get; }

    /// <summary>Stays until closed even when it's a success (e.g. "My Git 1.2 is ready").</summary>
    public bool IsSticky { get; }

    public bool IsSuccess => Kind == ToastKind.Success;

    public bool IsWarning => Kind == ToastKind.Warning;

    public bool IsError => Kind == ToastKind.Error;

    public bool HasDetails => Details is not null;

    public bool HasActions => Actions.Count > 0 || HasDetails;

    /// <summary>Goes away by itself (a plain success note).</summary>
    public bool ClosesItself => IsSuccess && !IsSticky;

    [ObservableProperty]
    public partial DateTime Time { get; set; }

    public string TimeText => Time.ToString("t", System.Globalization.CultureInfo.CurrentCulture);

    partial void OnTimeChanged(DateTime value) => OnPropertyChanged(nameof(TimeText));

    /// <summary>The same message again merges into this one: "×3".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasCount))]
    public partial int Count { get; set; } = 1;

    public string CountText => $"×{Count}";

    public bool HasCount => Count > 1;

    /// <summary>False while it fades in and out (bound to the fade).</summary>
    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsButtonText))]
    public partial bool IsDetailsShown { get; set; }

    public string DetailsButtonText => IsDetailsShown ? "Hide details" : "Show details";

    /// <summary>The timer waits while the pointer is over the toast.</summary>
    public bool IsHovered { get; set; }

    /// <summary>Time left before a success note goes (restarted when the same note comes again).</summary>
    public TimeSpan Remaining { get; set; } = NotificationsViewModel.SuccessDuration;

    [RelayCommand]
    private void Close() => _owner.Close(this);

    [RelayCommand]
    private void ToggleDetails() => IsDetailsShown = !IsDetailsShown;

    [RelayCommand]
    private Task CopyAsync() => _owner.CopyAsync(this);

    [RelayCommand]
    private void Run(ToastAction action)
    {
        action.Run();
        _owner.Close(this);
    }
}

/// <summary>
/// Every message in the app, as toasts in the top right: green notes go after a few seconds (not while the pointer is
/// on them), warnings and errors stay until closed. At most three show; the rest fold into "+2 more". The same message
/// twice merges into one ("×2"). The bell keeps this session's messages.
/// </summary>
public sealed partial class NotificationsViewModel : ObservableObject
{
    /// <summary>How long a green note stays.</summary>
    public static readonly TimeSpan SuccessDuration = TimeSpan.FromSeconds(5);

    /// <summary>A green note with a button (Undo, Switch to it) stays longer, so there's time to use it.</summary>
    public static readonly TimeSpan SuccessWithActionDuration = TimeSpan.FromSeconds(10);

    private const int MaxShown = 3;
    private const int MaxHistory = 50;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    // Showing or waiting their turn, newest first.
    private readonly List<ToastViewModel> _active = [];
    private readonly Func<string, Task> _copy;

    public NotificationsViewModel(Func<string, Task> copy)
    {
        _copy = copy;
        _ = TickAsync();
    }

    /// <summary>The toasts on screen, newest first.</summary>
    public ObservableCollection<ToastViewModel> Shown { get; } = [];

    /// <summary>The bell's list: this session's messages, newest first.</summary>
    public ObservableCollection<ToastViewModel> History { get; } = [];

    /// <summary>"+2 more" under the toasts (opens the bell's list).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore), nameof(MoreText))]
    public partial int MoreCount { get; set; }

    public bool HasMore => MoreCount > 0;

    public string MoreText => $"+{MoreCount} more";

    /// <summary>Warnings and errors not seen in the bell's list yet (the number on the bell).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    public bool HasUnread => UnreadCount > 0;

    [ObservableProperty]
    public partial bool IsHistoryOpen { get; set; }

    public bool HasHistory => History.Count > 0;

    public ToastViewModel Show(ToastKind kind, string title, string? details = null, IReadOnlyList<ToastAction>? actions = null, bool sticky = false)
    {
        // The same message again: one toast with a count, brought back to the top.
        var same = _active.FirstOrDefault(toast => toast.Kind == kind && toast.Text == title && toast.Details == details);
        if (same is not null)
        {
            same.Count++;
            same.Time = DateTime.Now;
            same.Remaining = same.FullDuration;
            _active.Remove(same);
            _active.Insert(0, same);
            Layout();
            return same;
        }

        var toast = new ToastViewModel(this, kind, title, details, actions ?? [], sticky);
        _active.Insert(0, toast);
        History.Insert(0, toast);
        while (History.Count > MaxHistory)
        {
            History.RemoveAt(History.Count - 1);
        }

        if (kind != ToastKind.Success)
        {
            UnreadCount++;
        }

        OnPropertyChanged(nameof(HasHistory));
        Layout();
        return toast;
    }

    /// <summary>Closes the toasts that match (e.g. "stopped on a conflict" once the rebase is over).</summary>
    public void CloseWhere(Func<ToastViewModel, bool> match)
    {
        foreach (var toast in _active.Where(match).ToList())
        {
            Close(toast);
        }
    }

    public void Close(ToastViewModel toast)
    {
        if (!_active.Remove(toast))
        {
            return;
        }

        // Fade out first, then leave the stack (the next waiting one moves up).
        toast.IsShown = false;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            Shown.Remove(toast);
            Layout();
        }, Controls.PopupFade.Duration);
        MoreCount = Math.Max(0, _active.Count - MaxShown);
    }

    public Task CopyAsync(ToastViewModel toast) =>
        _copy(toast.Details is { } details ? $"{toast.Text}\n{details}" : toast.Text);

    [RelayCommand]
    private void ToggleHistory()
    {
        IsHistoryOpen = !IsHistoryOpen;
        if (IsHistoryOpen)
        {
            UnreadCount = 0;
        }
    }

    [RelayCommand]
    private void CloseHistory() => IsHistoryOpen = false;

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        UnreadCount = 0;
        OnPropertyChanged(nameof(HasHistory));
    }

    // The newest three of the active toasts are on screen, in order; the rest wait.
    private void Layout()
    {
        var wanted = _active.Take(MaxShown).ToList();
        foreach (var gone in Shown.Where(toast => !wanted.Contains(toast) && toast.IsShown).ToList())
        {
            Shown.Remove(gone); // pushed down by newer ones: waits in the "+N more"
        }

        for (var index = 0; index < wanted.Count; index++)
        {
            var toast = wanted[index];
            var at = Shown.IndexOf(toast);
            if (at < 0)
            {
                toast.IsShown = true;
                Shown.Insert(Math.Min(index, Shown.Count), toast);
            }
            else if (at != index && index < Shown.Count)
            {
                Shown.Move(at, index);
            }
        }

        MoreCount = Math.Max(0, _active.Count - MaxShown);
    }

    // Counts down the green notes on screen (not while the pointer is on them).
    private async Task TickAsync()
    {
        using var timer = new PeriodicTimer(Tick);
        while (await timer.WaitForNextTickAsync())
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var toast in Shown.Where(toast => toast.ClosesItself && toast.IsShown && !toast.IsHovered).ToList())
                {
                    toast.Remaining -= Tick;
                    if (toast.Remaining <= TimeSpan.Zero)
                    {
                        Close(toast);
                    }
                }
            });
        }
    }
}
