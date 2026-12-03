using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MyGit.App.ViewModels;

/// <summary>One thing running in the background, e.g. "Fetching", with how long it has run.</summary>
public sealed partial class ActivityItem : ObservableObject
{
    public ActivityItem(string key, string description)
    {
        Key = key;
        Description = description;
        Started = DateTime.Now;
    }

    public string Key { get; }

    public string Description { get; }

    public DateTime Started { get; }

    /// <summary>"12 s", "2 min".</summary>
    [ObservableProperty]
    public partial string ElapsedText { get; set; } = "0 s";

    public void Tick()
    {
        var elapsed = DateTime.Now - Started;
        ElapsedText = elapsed.TotalSeconds < 60 ? $"{(int)elapsed.TotalSeconds} s" : $"{(int)elapsed.TotalMinutes} min";
    }
}

/// <summary>
/// The "2 running" pill next to the bell: what's working in the background (fetch, pull, push, discards, a rebase
/// or cherry-pick running aside, pull requests, an update download). Each one's toast says how it ended.
/// </summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    public ActivityViewModel()
    {
        _ = TickAsync();
    }

    public ObservableCollection<ActivityItem> Items { get; } = [];

    public bool IsRunning => Items.Count > 0;

    /// <summary>"1 running", "3 running".</summary>
    public string CountText => $"{Items.Count} running";

    [ObservableProperty]
    public partial bool IsListOpen { get; set; }

    /// <summary>Something started (a key it ends with later; starting the same key again just keeps it).</summary>
    public void Start(string key, string description)
    {
        if (Items.Any(item => item.Key == key))
        {
            return;
        }

        Items.Add(new ActivityItem(key, description));
        Changed();
    }

    public void End(string key)
    {
        if (Items.FirstOrDefault(item => item.Key == key) is { } item)
        {
            Items.Remove(item);
            Changed();
        }
    }

    /// <summary>Starts or ends <paramref name="key"/> to follow a busy flag.</summary>
    public void Track(string key, string description, bool running)
    {
        if (running)
        {
            Start(key, description);
        }
        else
        {
            End(key);
        }
    }

    [RelayCommand]
    private void ToggleList() => IsListOpen = !IsListOpen && IsRunning;

    [RelayCommand]
    private void CloseList() => IsListOpen = false;

    private void Changed()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CountText));
        if (!IsRunning)
        {
            IsListOpen = false;
        }
    }

    private async Task TickAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync())
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var item in Items)
                {
                    item.Tick();
                }
            });
        }
    }
}
