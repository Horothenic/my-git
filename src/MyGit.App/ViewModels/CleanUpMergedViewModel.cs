using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MyGit.App.ViewModels;

/// <summary>A branch in the Clean up card: its merged pull request, ticked to delete.</summary>
public sealed partial class MergedBranchRowViewModel(string name, int number, string baseBranch, string? upstream, CleanUpMergedViewModel owner) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>"#51 merged into main".</summary>
    public string Note { get; } = $"#{number} merged into {baseBranch}";

    /// <summary>Its GitHub branch (e.g. "origin/x"), when it's still there.</summary>
    public string? Upstream { get; } = upstream;

    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = true;

    partial void OnIsIncludedChanged(bool value) => owner.Update();
}

/// <summary>
/// "Delete 3 merged branches?": the local branches whose pull requests were merged on GitHub (and that have nothing
/// GitHub didn't get), all ticked. Optionally deletes their GitHub branches too.
/// </summary>
public sealed partial class CleanUpMergedViewModel : ObservableObject
{
    public CleanUpMergedViewModel(IEnumerable<(string Name, int Number, string BaseBranch, string? Upstream)> branches)
    {
        foreach (var branch in branches)
        {
            Rows.Add(new MergedBranchRowViewModel(branch.Name, branch.Number, branch.BaseBranch, branch.Upstream, this));
        }

        HasAnyOnGitHub = Rows.Any(row => row.Upstream is not null);
        Update();
    }

    /// <summary>Raised when the card should close.</summary>
    public event Action? Finished;

    public ObservableCollection<MergedBranchRowViewModel> Rows { get; } = [];

    /// <summary>Some still have a branch on GitHub (GitHub often deletes it on merge).</summary>
    public bool HasAnyOnGitHub { get; }

    [ObservableProperty]
    public partial bool AlsoOnGitHub { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DeleteText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial int IncludedCount { get; set; }

    /// <summary>Set when Delete is pressed: the ticked rows.</summary>
    public IReadOnlyList<MergedBranchRowViewModel>? Result { get; private set; }

    public void Update()
    {
        IncludedCount = Rows.Count(row => row.IsIncluded);
        Title = Rows.Count == 1 ? "Delete the merged branch?" : $"Delete {Rows.Count} merged branches?";
        DeleteText = IncludedCount switch
        {
            0 => "Delete",
            1 => "Delete 1 branch",
            _ => $"Delete {IncludedCount} branches",
        };
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        Result = Rows.Where(row => row.IsIncluded).ToList();
        Finished?.Invoke();
    }

    private bool CanDelete() => IncludedCount > 0;

    [RelayCommand]
    private void Cancel() => Finished?.Invoke();
}
