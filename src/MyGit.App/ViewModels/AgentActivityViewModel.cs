using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Agents;
using MyGit.App.Services;

namespace MyGit.App.ViewModels;

/// <summary>One line in the agents' list: what an agent changed (or tried to), with Undo.</summary>
public sealed partial class AgentActivityRowViewModel : ObservableObject
{
    private readonly AgentActivity _entry;
    private readonly AgentActivityViewModel _owner;

    public AgentActivityRowViewModel(AgentActivity entry, AgentActivityViewModel owner)
    {
        _entry = entry;
        _owner = owner;
        CanUndo = entry.CanUndo;
        WasUndone = entry.WasUndone;
    }

    public string AgentName => _entry.Agent.Name;

    public string Repository => _entry.Repository;

    public string Summary => _entry.Summary;

    /// <summary>Why it was refused, or null.</summary>
    public string? Error => _entry.Error;

    public bool IsRefused => !_entry.Succeeded;

    /// <summary>The time, with the day when it wasn't today.</summary>
    public string TimeText
    {
        get
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            var at = _entry.HappenedAt.LocalDateTime;
            return at.Date == DateTime.Today ? at.ToString("t", culture) : $"{at.ToString("d MMM", culture)}, {at.ToString("t", culture)}";
        }
    }

    /// <summary>"Claude Code · my-git · 10:42".</summary>
    public string Byline => $"{AgentName} · {Repository} · {TimeText}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial bool CanUndo { get; private set; }

    [ObservableProperty]
    public partial bool WasUndone { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial bool IsUndoing { get; private set; }

    /// <summary>Why the last Undo didn't happen (shown on the row, as the toast is under the list), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndoProblem))]
    public partial string? UndoProblem { get; private set; }

    public bool HasUndoProblem => UndoProblem is not null;

    private bool CanRunUndo() => CanUndo && !IsUndoing;

    [RelayCommand(CanExecute = nameof(CanRunUndo))]
    private async Task UndoAsync()
    {
        IsUndoing = true;
        try
        {
            var problem = await _entry.UndoAsync();
            CanUndo = _entry.CanUndo;
            WasUndone = _entry.WasUndone;
            UndoProblem = problem is null ? null : $"Couldn't undo: {problem}";
            await _owner.UndoneAsync(this, problem);
        }
        finally
        {
            IsUndoing = false;
        }
    }
}

/// <summary>
/// The agent button next to the bell (while agents can connect) and its list: what agents changed, newest first, with
/// Undo for what they changed since My Git started. The number counts changes since the list was last opened.
/// </summary>
public sealed partial class AgentActivityViewModel : ObservableObject
{
    private readonly AgentHost _host;
    private readonly NotificationsViewModel _notifications;
    private readonly Func<Task> _refresh;

    public AgentActivityViewModel(AgentHost host, NotificationsViewModel notifications, Func<Task> refresh)
    {
        _host = host;
        _notifications = notifications;
        _refresh = refresh;
        foreach (var entry in host.Activity.Entries)
        {
            Entries.Add(new AgentActivityRowViewModel(entry, this));
        }

        host.Activity.Added += entry => Dispatcher.UIThread.Post(() => OnAdded(entry));
        host.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgentHost.IsRunning))
            {
                OnPropertyChanged(nameof(IsShown));
            }
        };
    }

    /// <summary>Newest first.</summary>
    public ObservableCollection<AgentActivityRowViewModel> Entries { get; } = [];

    public bool HasEntries => Entries.Count > 0;

    /// <summary>The button shows while agents can connect, or once they've changed something.</summary>
    public bool IsShown => _host.IsRunning || _changedNow;

    // An agent changed something since My Git started.
    private bool _changedNow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnseen))]
    public partial int UnseenCount { get; private set; }

    public bool HasUnseen => UnseenCount > 0;

    [ObservableProperty]
    public partial bool IsListOpen { get; set; }

    [RelayCommand]
    private void ToggleList()
    {
        IsListOpen = !IsListOpen;
        if (IsListOpen)
        {
            UnseenCount = 0;
        }
    }

    [RelayCommand]
    private void CloseList() => IsListOpen = false;

    internal async Task UndoneAsync(AgentActivityRowViewModel row, string? problem)
    {
        if (problem is null)
        {
            _notifications.ShowNotice(new Notice("Undone", $"{row.Summary} · {row.AgentName}"));
            await _refresh();
        }
        else
        {
            _notifications.Show(ToastKind.Error, $"Couldn't undo: {problem}");
        }
    }

    private void OnAdded(AgentActivity entry)
    {
        _changedNow = true;
        Entries.Insert(0, new AgentActivityRowViewModel(entry, this));
        while (Entries.Count > AgentActivityLog.Capacity)
        {
            Entries.RemoveAt(Entries.Count - 1);
        }

        if (!IsListOpen)
        {
            UnseenCount++;
        }

        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsShown));
    }
}
