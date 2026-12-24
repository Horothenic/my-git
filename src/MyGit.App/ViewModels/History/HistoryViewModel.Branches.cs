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
    private string? _mainBranch;
    private bool _hasUpstream;
    private IReadOnlySet<string>? _own;

    // The repository the pins key and main branch were worked out for (they don't change while it's open).
    private string? _keyedRepository;

    // Bumped by every graph reload: a slower, older one doesn't overwrite a newer one (quick pin clicks).
    private int _graphGeneration;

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

        // The column changes at once; the graph follows as soon as git has the commits (two calls, side by side).
        _pinStore.Set(key, pins);
        var names = _localBranches.Select(branch => branch.Name).ToHashSet(StringComparer.Ordinal);
        _pinned = pins.Where(names.Contains).ToList();
        Palette = new GraphPalette(_own, _currentForGraph, _pinned, _mainBranch);
        FillBranchColumn();

        try
        {
            await ReloadGraphAsync(repository, SelectedCommit?.Sha);
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke(exception.Message);
        }
    }

    // Draws the graph again for the shown branches: which commits are yours, and the first page, asked together.
    private async Task ReloadGraphAsync(string repository, string? selectedSha)
    {
        var generation = ++_graphGeneration;
        var pinned = _pinned.ToList();
        var others = pinned.Where(name => name != _currentForGraph).ToList();

        var own = _branchService.GetOwnCommitsAsync(repository, others, _hasUpstream);
        var commits = _history.GetCommitsAsync(repository, 0, PageSize, pinned, _hasUpstream);
        await Task.WhenAll(own, commits);
        if (generation != _graphGeneration || repository != _repositoryPath)
        {
            return; // a newer reload (or another repository) took over
        }

        _own = own.Result;
        Palette = new GraphPalette(_own, _currentForGraph, _pinned, _mainBranch);
        FillBranchColumn();

        _layout = new GraphLayout();
        var page = BuildRows(commits.Result, skip: 0);
        Commits.Clear();
        foreach (var row in page)
        {
            Commits.Add(row);
        }

        IsLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
        SelectedCommit = Commits.FirstOrDefault(commit => commit.Sha == selectedSha);
    }

    // Before a reload: which branches there are (and the upstream), and which are pinned. Asked side by side.
    private async Task LoadBranchesAsync(string repository)
    {
        var branches = _branchService.GetLocalBranchesAsync(repository);
        var upstream = _history.HasUpstreamAsync(repository);
        var remote = _keyedRepository == repository ? null : _git.RunAsync(repository, ["remote", "get-url", "origin"]);
        await Task.WhenAll(branches, upstream, remote ?? Task.CompletedTask);

        _localBranches = branches.Result.ToList();
        _hasUpstream = upstream.Result;
        var names = _localBranches.Select(branch => branch.Name).ToHashSet(StringComparer.Ordinal);

        if (remote is not null)
        {
            // Pins follow the repo's GitHub address (like hidden files), so moving or re-cloning keeps them.
            _pinsKey = HiddenFilesStore.KeyFor(repository, remote.Result.Succeeded ? remote.Result.StandardOutput.Trim() : null);
            _mainBranch = await _branchService.GetDefaultBranchAsync(repository, names);
            _keyedRepository = repository;
        }

        // At first, the main branch is pinned: your branch shows against what it's based on.
        var pins = _pinStore.Get(_pinsKey!) ?? (_mainBranch is null ? [] : [_mainBranch]);
        _pinned = pins.Where(names.Contains).ToList();
        _currentForGraph = _localBranches.FirstOrDefault(branch => branch.IsCurrent)?.Name;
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

    /// <summary>
    /// The row of a branch's last commit, for clicking it in the column: loads more pages until it shows up (a
    /// branch that isn't drawn may not be in the list at all: then null).
    /// </summary>
    public async Task<CommitRowViewModel?> FindBranchTipAsync(string branch)
    {
        if (_repositoryPath is not { } repository)
        {
            return null;
        }

        var tip = await _git.RunAsync(repository, ["rev-parse", "--verify", "-q", $"refs/heads/{branch}^{{commit}}"]);
        if (!tip.Succeeded)
        {
            return null;
        }

        return await FindRowAsync(tip.StandardOutput.Trim());
    }

    // A commit's row, loading more of the history until it's there; null when the graph doesn't have it.
    private async Task<CommitRowViewModel?> FindRowAsync(string sha)
    {
        for (var tries = 0; tries < 40; tries++)
        {
            if (Commits.FirstOrDefault(commit => commit.Sha == sha) is { } row)
            {
                return row;
            }

            if (!_hasMore)
            {
                return null;
            }

            if (_loadingMore)
            {
                await Task.Delay(50); // a page is on its way already
                continue;
            }

            await LoadMoreAsync();
        }

        return null;
    }

    /// <summary>Clicking a branch: its last commit's row, or null (and why) when it isn't in the graph.</summary>
    public async Task<CommitRowViewModel?> JumpToBranchAsync(string branch)
    {
        var row = await FindBranchTipAsync(branch);
        if (row is null)
        {
            MessageRaised?.Invoke($"{branch} isn't drawn in the graph. Pin it to see where it is.");
        }

        return row;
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
