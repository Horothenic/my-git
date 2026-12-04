using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Controls;
using MyGit.Core.Changes;
using MyGit.Core.Git;
using MyGit.Core.History;

namespace MyGit.App.ViewModels.History;

/// <summary>A local branch in History's branch column: shown in the graph (yours, or pinned) or not.</summary>
public sealed class HistoryBranchItemViewModel(HistoryBranch branch, bool isPinned, IBrush brush)
{
    public string Name { get; } = branch.Name;

    public string When { get; } = branch.When;

    /// <summary>The branch you're on: always shown, always blue, highlighted.</summary>
    public bool IsCurrent { get; } = branch.IsCurrent;

    public bool IsPinned { get; } = isPinned;

    public bool CanPin => !IsCurrent && !IsPinned;

    public bool CanUnpin => !IsCurrent && IsPinned;

    /// <summary>Its line's color in the graph (only for shown branches).</summary>
    public IBrush Brush { get; } = brush;
}

/// <summary>
/// The branch column on History's left, like Fork's: your branch, then the branches pinned to the graph (each with
/// its own line and color), then the other local branches with a pin button. Pins are saved per repository.
/// </summary>
public sealed partial class HistoryViewModel
{
    private List<HistoryBranch> _localBranches = [];
    private List<string> _pinned = [];
    private string? _currentForGraph;
    private string? _pinsKey;

    public ObservableCollection<HistoryBranchItemViewModel> ShownBranches { get; } = [];

    public ObservableCollection<HistoryBranchItemViewModel> OtherBranches { get; } = [];

    public bool HasOtherBranches => OtherBranches.Count > 0;

    /// <summary>Filters the column's branches by name.</summary>
    [ObservableProperty]
    public partial string BranchFilter { get; set; } = string.Empty;

    partial void OnBranchFilterChanged(string value) => FillBranchColumn();

    /// <summary>Colors for the graph: blue for yours, a color per pinned branch, grey for the rest.</summary>
    [ObservableProperty]
    public partial GraphPalette Palette { get; set; } = GraphPalette.Empty;

    [RelayCommand]
    private Task PinAsync(HistoryBranchItemViewModel? branch) =>
        branch is { CanPin: true } ? SavePinsAsync([.. _pinned, branch.Name]) : Task.CompletedTask;

    [RelayCommand]
    private Task UnpinAsync(HistoryBranchItemViewModel? branch) =>
        branch is { CanUnpin: true } ? SavePinsAsync(_pinned.Where(name => name != branch.Name).ToList()) : Task.CompletedTask;

    private async Task SavePinsAsync(List<string> pins)
    {
        if (_pinsKey is not { } key || _repositoryPath is not { } repository)
        {
            return;
        }

        _pinStore.Set(key, pins);
        _refsFingerprint = null; // same refs, other branches shown: draw it again
        await RefreshAsync(repository);
    }

    // Before a reload: which branches there are, which are pinned, and so which commits are yours.
    private async Task LoadBranchesAsync(string repository)
    {
        _localBranches = (await _branchService.GetLocalBranchesAsync(repository)).ToList();
        var names = _localBranches.Select(branch => branch.Name).ToHashSet(StringComparer.Ordinal);

        // Pins follow the repo's GitHub address (like hidden files), so moving or re-cloning keeps them.
        var remote = await _git.RunAsync(repository, ["remote", "get-url", "origin"]);
        _pinsKey = HiddenFilesStore.KeyFor(repository, remote.Succeeded ? remote.StandardOutput.Trim() : null);

        // At first, the main branch is pinned: your branch shows against what it's based on.
        var main = await _branchService.GetDefaultBranchAsync(repository, names);
        var pins = _pinStore.Get(_pinsKey) ?? (main is null ? [] : [main]);
        _pinned = pins.Where(names.Contains).ToList();

        _currentForGraph = _localBranches.FirstOrDefault(branch => branch.IsCurrent)?.Name;
        var others = _pinned.Where(name => name != _currentForGraph).ToList();
        var own = await _branchService.GetOwnCommitsAsync(repository, others);
        Palette = new GraphPalette(own, _currentForGraph, _pinned, main);
        FillBranchColumn();
    }

    private void FillBranchColumn()
    {
        bool Matches(HistoryBranch branch) =>
            BranchFilter.Trim() is not { Length: > 0 } filter || branch.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        ShownBranches.Clear();
        OtherBranches.Clear();

        // Yours first, then the pins in pin order; the rest newest first.
        if (_localBranches.FirstOrDefault(branch => branch.IsCurrent) is { } current && Matches(current))
        {
            ShownBranches.Add(new HistoryBranchItemViewModel(current, false, GraphPalette.Yours));
        }

        foreach (var name in _pinned.Where(name => name != _currentForGraph))
        {
            if (_localBranches.FirstOrDefault(branch => branch.Name == name) is { } pinned && Matches(pinned))
            {
                ShownBranches.Add(new HistoryBranchItemViewModel(pinned, true, Palette.BrushForBranch(name)));
            }
        }

        foreach (var branch in _localBranches.Where(branch => !branch.IsCurrent && !_pinned.Contains(branch.Name) && Matches(branch)))
        {
            OtherBranches.Add(new HistoryBranchItemViewModel(branch, false, GraphPalette.Grey));
        }

        OnPropertyChanged(nameof(HasOtherBranches));
    }

    // The branch a commit is the tip of, for its line's color: yours first, then the pins.
    private string? TipOf(CommitSummary commit)
    {
        var local = commit.Refs.Where(label => label.Kind == RefKind.LocalBranch).Select(label => label.Name).ToList();
        if (_currentForGraph is { } current && local.Contains(current))
        {
            return current;
        }

        return _pinned.FirstOrDefault(local.Contains);
    }
}
