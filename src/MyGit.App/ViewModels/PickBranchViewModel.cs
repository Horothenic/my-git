using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MyGit.App.ViewModels;

/// <summary>A branch in the picker; <see cref="CanPick"/> is false with the reason in <see cref="Detail"/>.</summary>
public sealed record BranchChoice(string Name, string Detail, bool CanPick);

/// <summary>
/// "Cherry-pick onto another branch…": a searchable list of your local branches. Ones that already have the commit, or
/// are open in another folder, are listed but can't be picked.
/// </summary>
public sealed partial class PickBranchViewModel : ObservableObject
{
    private readonly IReadOnlyList<BranchChoice> _all;

    public PickBranchViewModel(string title, string subtitle, string actionText, IReadOnlyList<BranchChoice> branches)
    {
        Title = title;
        Subtitle = subtitle;
        ActionText = actionText;
        _all = branches;
        Filter();
    }

    /// <summary>Raised when the window should close.</summary>
    public event Action? Finished;

    public string Title { get; }

    public string Subtitle { get; }

    /// <summary>The main button, e.g. "Cherry-pick".</summary>
    public string ActionText { get; }

    public ObservableCollection<BranchChoice> Rows { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickCommand))]
    public partial BranchChoice? Selected { get; set; }

    public bool HasNoRows => Rows.Count == 0;

    /// <summary>The branch chosen, or null when cancelled.</summary>
    public string? Chosen { get; private set; }

    partial void OnQueryChanged(string value) => Filter();

    /// <summary>↑ ↓ in the search box (skipping branches that can't be picked).</summary>
    public void Move(int step)
    {
        var pickable = Rows.Where(row => row.CanPick).ToList();
        if (pickable.Count == 0)
        {
            return;
        }

        var index = Selected is { } current ? pickable.IndexOf(current) : -1;
        Selected = pickable[Math.Clamp(index + step, 0, pickable.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(CanPick))]
    private void Pick()
    {
        Chosen = Selected?.Name;
        Finished?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Finished?.Invoke();

    private bool CanPick() => Selected is { CanPick: true };

    private void Filter()
    {
        var query = Query.Trim();
        Rows.Clear();
        foreach (var branch in _all.Where(branch => query.Length == 0 || branch.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            Rows.Add(branch);
        }

        Selected = Rows.FirstOrDefault(row => row.CanPick);
        OnPropertyChanged(nameof(HasNoRows));
    }
}
