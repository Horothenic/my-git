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

/// <summary>A commit's toast, in parts: "Committed  5d2b739 · 2 files", the message, then the branch.</summary>
/// <param name="Verb">"Committed" or "Amended".</param>
/// <param name="Details">"5d2b739 · 2 files".</param>
public sealed record CommitToast(string Verb, string Details, string Summary, string Branch)
{
    /// <summary>The whole thing as one sentence, for the bell's list.</summary>
    public string Text => $"{Verb} “{Summary}” to {Branch} · {Details}";
}

/// <summary>
/// A success note: a short title that says what happened ("Fetched") and a subtitle with the rest
/// ("Up to date with origin/main"). The toast shows the title bold and the subtitle under it.
/// </summary>
public sealed record Notice(string Title, string? Subtitle = null)
{
    /// <summary>One line, for the bell's list, Copy and the toast's buttons.</summary>
    public string Text => Subtitle is null ? Title : $"{Title} · {Subtitle}";
}

/// <summary>One pull request in a "created" toast: a row that opens it on GitHub.</summary>
public sealed record PullRequestToastRow(int Number, string Title, ToastAction Open)
{
    public string NumberText => $"#{Number}";
}

/// <summary>
/// The toast after Create PRs: one PR ("Pull request created  #44 · 1 commit", its title, then where it goes) or
/// several (a row each). Its button opens the PR (the top one when there are several) on GitHub.
/// </summary>
/// <param name="Into">One PR: "into stack-push-up-to-date".</param>
/// <param name="Stack">"stack #42" (one PR) or the stack's name (several); null when GitHub doesn't stack them.</param>
public sealed record PullRequestToast(string Heading, string Details, IReadOnlyList<PullRequestToastRow> PullRequests, string? Into, string? Stack)
{
    public bool IsSingle => PullRequests.Count == 1;

    public bool IsSeveral => PullRequests.Count > 1;

    public string Summary => PullRequests.Count > 0 ? PullRequests[0].Title : string.Empty;

    public bool HasInto => Into is not null;

    public bool HasStack => Stack is not null;

    public bool HasDetails => Details.Length > 0;

    /// <summary>The whole thing as one sentence, for the bell's list.</summary>
    public string Text => IsSingle
        ? $"Created pull request #{PullRequests[0].Number} “{PullRequests[0].Title}” {Into}".TrimEnd()
        : $"{Heading}: {string.Join(", ", PullRequests.Select(row => row.NumberText))}{(HasDetails ? $" · {Details}" : string.Empty)}";
}

/// <summary>One notification: a toast while it's showing, then a line in the bell's list.</summary>
public sealed partial class ToastViewModel : ObservableObject
{
    private readonly NotificationsViewModel _owner;

    public ToastViewModel(NotificationsViewModel owner, ToastKind kind, string title, string? details, IReadOnlyList<ToastAction> actions, bool sticky,
        CommitToast? commit = null, PullRequestToast? pullRequests = null, Notice? notice = null)
    {
        _owner = owner;
        Commit = commit;
        PullRequests = pullRequests;
        Kind = kind;
        (Title, Body) = notice is not null ? (notice.Title, notice.Subtitle) : Split(title);

        // git's own words don't make a title: an error that doesn't say what failed shows as plain text.
        if (notice is null && kind == ToastKind.Error && !IsNamedFailure(title))
        {
            (Title, Body) = (string.Empty, title);
        }
        Text = title;
        Details = details;
        Actions = actions;
        IsSticky = sticky;
        Time = DateTime.Now;
        Remaining = FullDuration;
    }

    /// <summary>How long it stays when it goes by itself: longer when it has a button (Undo, Switch to it).</summary>
    public TimeSpan FullDuration => Actions.Count > 0 ? NotificationsViewModel.SuccessWithActionDuration : NotificationsViewModel.SuccessDuration;

    public ToastKind Kind { get; }

    /// <summary>Set for a commit's toast, which has its own layout.</summary>
    public CommitToast? Commit { get; }

    public bool IsCommit => Commit is not null;

    /// <summary>Set for the toast after Create PRs, which has its own layout.</summary>
    public PullRequestToast? PullRequests { get; }

    public bool IsPullRequests => PullRequests is not null;

    /// <summary>Neither a commit nor pull requests: the title, body and buttons layout.</summary>
    public bool IsNotCommit => Commit is null && PullRequests is null;

    public string Title { get; }

    public bool HasTitle => Title.Length > 0;

    /// <summary>The rest of a long message, under the title in normal weight (null when it's all one sentence).</summary>
    public string? Body { get; }

    public bool HasBody => Body is not null;

    /// <summary>The whole message (title and body), for the bell's list and Copy.</summary>
    public string Text { get; }

    // "Switched to x. Your changes clash…" → title "Switched to x.", body "Your changes clash…". Short ones stay whole.
    private static bool IsNamedFailure(string message)
    {
        var colon = message.IndexOf(": ", StringComparison.Ordinal);
        return colon is > 0 and <= 40 && colon + 2 < message.Length
            && (message.StartsWith("Couldn't ", StringComparison.Ordinal) || message.StartsWith("Can't ", StringComparison.Ordinal))
            && !message[..colon].Contains(". ", StringComparison.Ordinal);
    }

    // "Couldn't push: <git's message>" → title "Couldn't push", body git's message: what failed leads, not git's wording.
    private static (string Title, string? Body) Split(string message)
    {
        if (IsNamedFailure(message))
        {
            var colon = message.IndexOf(": ", StringComparison.Ordinal);
            return (message[..colon], message[(colon + 2)..].Trim());
        }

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

    /// <summary>The badge's check (a "created" toast shows a pull request icon instead).</summary>
    public bool ShowsCheck => IsSuccess && !IsPullRequests;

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

    /// <summary>A commit's toast (green, with its own layout).</summary>
    public ToastViewModel ShowCommit(CommitToast commit, IReadOnlyList<ToastAction> actions) =>
        Show(ToastKind.Success, commit.Text, actions: actions, commit: commit);

    /// <summary>The toast after Create PRs (green, with its own layout and Open on GitHub).</summary>
    public ToastViewModel ShowPullRequests(PullRequestToast pullRequests, IReadOnlyList<ToastAction> actions) =>
        Show(ToastKind.Success, pullRequests.Text, actions: actions, pullRequests: pullRequests);

    /// <summary>A success note: its title bold, its subtitle under it.</summary>
    public ToastViewModel ShowNotice(Notice notice, IReadOnlyList<ToastAction>? actions = null, bool sticky = false) =>
        Show(ToastKind.Success, notice.Text, actions: actions, sticky: sticky, notice: notice);

    public ToastViewModel Show(ToastKind kind, string title, string? details = null, IReadOnlyList<ToastAction>? actions = null, bool sticky = false,
        CommitToast? commit = null, PullRequestToast? pullRequests = null, Notice? notice = null)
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

        var toast = new ToastViewModel(this, kind, title, details, actions ?? [], sticky, commit, pullRequests, notice);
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
