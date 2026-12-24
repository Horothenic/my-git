using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.App.Services;
using MyGit.Core.Changes;
using MyGit.Core.Commits;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.Settings;

namespace MyGit.App.ViewModels.Changes;

/// <summary>
/// The Changes tab: Unstaged and Staged trees, the diff of the selected file, and the commit box.
/// Actions take the files selected in a tree; the view passes them in (see ChangesView.axaml.cs).
/// </summary>
public sealed partial class ChangesViewModel : ObservableObject, IDisposable
{
    private readonly ChangesService _changes;
    private readonly PartialChangesService _partial;
    private readonly Core.Stashes.StashService _stashes;
    private readonly Core.Operations.ConflictService _conflicts;
    private readonly Core.Operations.MergeToolService _mergeTools;
    private readonly CommitService _commits;
    private readonly HiddenFilesStore _hidden;
    private readonly Core.Repositories.RepositoryService _repositories;
    private readonly AppSettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private RepositoryWatcher? _watcher;
    private WorkingTreeStatus _status = WorkingTreeStatus.Empty;
    private bool _refreshPending;
    private (string Summary, string Description) _messageBeforeAmend;

    // For the green strip: the branch it went to, and the message Undo puts back into the box.
    private string _lastCommitBranch = string.Empty;
    private (string Summary, string Description) _lastCommitMessage;

    // Which hidden list applies: the repo's GitHub address, or its folder if it has no remote.
    private string _hiddenKey = string.Empty;

    public ChangesViewModel(
        ChangesService changes,
        PartialChangesService partial,
        Core.Stashes.StashService stashes,
        Core.Operations.ConflictService conflicts,
        Core.Operations.MergeToolService mergeTools,
        CommitService commits,
        Core.Diffs.DiffService diffs,
        HiddenFilesStore hidden,
        Core.Repositories.RepositoryService repositories,
        AppSettingsStore settings,
        IDialogService dialogs,
        IShellService shell)
    {
        _changes = changes;
        _partial = partial;
        _stashes = stashes;
        _conflicts = conflicts;
        _mergeTools = mergeTools;
        _commits = commits;
        _hidden = hidden;
        _repositories = repositories;
        _settings = settings;
        _dialogs = dialogs;
        _shell = shell;

        Diff = new DiffViewModel(diffs);
        Diff.MessageRaised += message => MessageRaised?.Invoke(message);
        Resolver.SaveRefused += () => MessageRaised?.Invoke("Decide every conflict first (or edit them away by hand), then save.");
        Diff.OpenFileRequested += inEditor =>
        {
            if (RepositoryPath is { } repository && Diff.Change is { } file)
            {
                var path = Path.Combine(repository, file.Path.Replace('/', Path.DirectorySeparatorChar));
                if (inEditor)
                {
                    _shell.OpenInEditor(path);
                }
                else
                {
                    _shell.OpenFile(path);
                }
            }
        };
        Diff.ActionRequested += (action, lines) => ApplyLinesAsync(lines, discard: action == DiffAction.Discard);
        IsFlat = settings.Settings.FlatFileList;
    }

    /// <summary>Raised with an error message for the main window's message bar.</summary>
    public event Action<string>? MessageRaised;

    /// <summary>Raised when the repository changed on disk; the main window refreshes everything.</summary>
    public event Func<Task>? ChangedOnDisk;

    /// <summary>Raised after a commit, so the main window can refresh branch info.</summary>
    public event Action? Committed;

    public string? RepositoryPath { get; private set; }

    /// <summary>The file lists' width, kept between sessions (the view clamps it to what fits).</summary>
    public double? FileListWidth
    {
        get => _settings.Settings.ChangesFileListWidth;
        set
        {
            _settings.Settings.ChangesFileListWidth = value;
            _settings.Save();
        }
    }

    public FileTree Unstaged { get; } = new();

    public FileTree Staged { get; } = new();

    public DiffViewModel Diff { get; }

    // ---- Conflicts (while a rebase, merge, cherry-pick or revert is stopped) ----

    public System.Collections.ObjectModel.ObservableCollection<FileChange> ConflictFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    public partial int ConflictCount { get; set; }

    public bool HasConflicts => ConflictCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConflictSelected), nameof(IsDiffShown))]
    public partial FileChange? SelectedConflict { get; set; }

    public bool IsConflictSelected => SelectedConflict is not null;

    /// <summary>
    /// Set while an interactive rebase runs aside: its conflicts are in that side folder, not in the project.
    /// Unstaged and Staged still show the project's own changes.
    /// </summary>
    public string? ConflictsPath { get; set; }

    // Where the conflicted files are (the side folder, or the repository).
    private string? ConflictRoot => ConflictsPath ?? RepositoryPath;

    /// <summary>The built-in resolver for the selected conflict (active for text files with conflict markers).</summary>
    public ConflictResolverViewModel Resolver { get; } = new();

    /// <summary>The normal diff, unless a conflicted file is selected.</summary>
    public bool IsDiffShown => !IsConflictSelected;

    /// <summary>The stopped operation, set by the window. Used to name the two sides clearly.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OursLabel), nameof(TheirsLabel), nameof(UseOursText), nameof(UseTheirsText),
        nameof(OursExplanation), nameof(TheirsExplanation), nameof(IsCommitBoxVisible), nameof(IsOperationActive))]
    public partial Core.Operations.OperationState Operation { get; set; } = Core.Operations.OperationState.Idle;

    /// <summary>The stopped rebase / merge / cherry-pick / revert, for its panel (where the commit box is), set by the window.</summary>
    public OperationViewModel? StoppedOperation { get; set; }

    /// <summary>During a rebase / merge / cherry-pick / revert, Continue (in its panel) commits; the box is hidden.</summary>
    public bool IsCommitBoxVisible => !Operation.IsActive;

    public bool IsOperationActive => Operation.IsActive;

    public string OursExplanation => $"{UseOursText} keeps the version from {OursLabel}.";

    public string TheirsExplanation => $"{UseTheirsText} keeps the version from {TheirsLabel}.";

    // git's "ours" and "theirs" swap meaning in a rebase: name them by what they are.
    public string OursLabel => Operation.Kind switch
    {
        Core.Operations.OperationKind.Rebase => $"{Operation.Onto ?? "the target branch"} (rebasing onto)",
        Core.Operations.OperationKind.CherryPick when Operation.Branch is { } branch => $"{branch} (picking onto)",
        _ => "yours (current branch)",
    };

    public string TheirsLabel => Operation.Kind switch
    {
        Core.Operations.OperationKind.Rebase => $"yours: “{Operation.CurrentCommit}”",
        Core.Operations.OperationKind.Merge => "the branch being merged in",
        Core.Operations.OperationKind.CherryPick => $"the picked commit “{Operation.CurrentCommit}”",
        Core.Operations.OperationKind.Revert => $"the revert of “{Operation.CurrentCommit}”",
        _ => "theirs",
    };

    public string UseOursText => Operation.Kind == Core.Operations.OperationKind.Rebase ? $"Use {Operation.Onto ?? "target"}'s" : "Use yours";

    public string UseTheirsText => Operation.Kind switch
    {
        Core.Operations.OperationKind.Rebase => "Use yours",
        Core.Operations.OperationKind.Merge => "Use theirs",
        _ => "Use the commit's",
    };

    /// <summary>Merge tools that fit the selected conflict (UnityYAMLMerge only for Unity assets).</summary>
    public System.Collections.ObjectModel.ObservableCollection<Core.Operations.MergeTool> MergeTools { get; } = [];

    public bool HasMergeTools => MergeTools.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRunningTool))]
    public partial string? RunningTool { get; set; }

    public bool IsNotRunningTool => RunningTool is null;

    partial void OnSelectedConflictChanged(FileChange? value)
    {
        _ = LoadMergeToolsAsync(value);
        _ = LoadResolverAsync(value);
    }

    private async Task LoadResolverAsync(FileChange? conflict)
    {
        if (conflict is null || ConflictRoot is not { } repository)
        {
            Resolver.Clear();
            return;
        }

        var fullPath = Path.Combine(repository, conflict.Path.Replace('/', Path.DirectorySeparatorChar));
        var parsed = File.Exists(fullPath) ? Core.Operations.ConflictFile.Parse(await File.ReadAllTextAsync(fullPath)) : null;

        // Deleted on one side, binary, or no markers: the whole-file buttons are the way to go.
        if (parsed is null)
        {
            Resolver.Clear();
            return;
        }

        var labels = (Ours: OursLabel, Theirs: TheirsLabel);
        Resolver.Load(parsed, labels.Ours, labels.Theirs, result => SaveResolvedAsync(conflict, fullPath, result));
    }

    private async Task SaveResolvedAsync(FileChange conflict, string fullPath, string result)
    {
        await File.WriteAllTextAsync(fullPath, result, new System.Text.UTF8Encoding(false));

        if (Core.Operations.ConflictFile.Parse(result) is not null || Core.Operations.ConflictService.HasConflictMarkers(fullPath))
        {
            MessageRaised?.Invoke($"Saved {conflict.FileName}, but some conflicts are still undecided, so it stays under Conflicts.");
            return;
        }

        await RunAsync(_ => _conflicts.MarkResolvedAsync(ConflictRoot!, conflict.Path));
    }

    [RelayCommand]
    private Task UseOursAsync() => ResolveSelectedAsync(path => _conflicts.UseSideAsync(ConflictRoot!, path, Core.Operations.ConflictSide.Ours));

    [RelayCommand]
    private Task UseTheirsAsync() => ResolveSelectedAsync(path => _conflicts.UseSideAsync(ConflictRoot!, path, Core.Operations.ConflictSide.Theirs));

    [RelayCommand]
    private Task MarkResolvedAsync()
    {
        if (SelectedConflict is { } conflict && ConflictRoot is { } repository &&
            Core.Operations.ConflictService.HasConflictMarkers(Path.Combine(repository, conflict.Path.Replace('/', Path.DirectorySeparatorChar))))
        {
            MessageRaised?.Invoke($"{conflict.FileName} still has conflict markers (<<<<<<<). Remove them first, or use one of the other buttons.");
            return Task.CompletedTask;
        }

        return ResolveSelectedAsync(path => _conflicts.MarkResolvedAsync(ConflictRoot!, path));
    }

    [RelayCommand]
    private void OpenConflictInDefaultApp()
    {
        if (SelectedConflict is { } conflict && ConflictRoot is { } repository)
        {
            _shell.OpenFile(Path.Combine(repository, conflict.Path.Replace('/', Path.DirectorySeparatorChar)));
        }
    }

    [RelayCommand]
    private async Task RunMergeToolAsync(Core.Operations.MergeTool tool)
    {
        if (SelectedConflict is not { } conflict || ConflictRoot is not { } repository)
        {
            return;
        }

        RunningTool = $"Waiting for {tool.Name} to close…";

        try
        {
            if (await _mergeTools.RunAsync(repository, conflict.Path, tool) == Core.Operations.MergeToolOutcome.NotResolved)
            {
                MessageRaised?.Invoke($"{tool.Name} closed without a finished result, so {conflict.FileName} is still conflicted.");
            }
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke($"Couldn't run {tool.Name}: {exception.Message}");
        }
        finally
        {
            RunningTool = null;
        }

        await RefreshAsync();
    }

    private async Task ResolveSelectedAsync(Func<string, Task> resolve)
    {
        if (SelectedConflict is not { } conflict || RepositoryPath is null)
        {
            return;
        }

        await RunShowingAsync(() => _resolving.Add(conflict.Path), () => _resolving.Remove(conflict.Path), _ => resolve(conflict.Path));
    }

    private async Task LoadMergeToolsAsync(FileChange? conflict)
    {
        MergeTools.Clear();

        if (conflict is not null && ConflictRoot is { } repository)
        {
            // The one picked in Settings comes first (when it's installed and fits the file).
            var preferred = _settings.Settings.MergeTool;
            foreach (var tool in (await _mergeTools.GetToolsForAsync(repository, conflict.Path)).OrderByDescending(tool => tool.Name == preferred))
            {
                MergeTools.Add(tool);
            }
        }

        OnPropertyChanged(nameof(HasMergeTools));
    }

    // ---- Stashes ----

    public System.Collections.ObjectModel.ObservableCollection<StashItemViewModel> Stashes { get; } = [];

    public int StashCount => Stashes.Count;

    public bool HasStashes => Stashes.Count > 0;

    [ObservableProperty]
    public partial bool IsStashesExpanded { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedStash))]
    public partial StashItemViewModel? SelectedStash { get; set; }

    public bool HasSelectedStash => SelectedStash is not null;

    /// <summary>Files of the selected stash.</summary>
    public System.Collections.ObjectModel.ObservableCollection<FileChange> StashFiles { get; } = [];

    [ObservableProperty]
    public partial FileChange? SelectedStashFile { get; set; }

    /// <summary>Branch name for the commit button, set by the main window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitButtonText))]
    public partial string BranchName { get; set; } = string.Empty;

    /// <summary>When true, the Unstaged list shows only hidden files (Ctrl+H or the eye button).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnstagedTitle), nameof(IsShowingChanges), nameof(UnstagedEmptyText))]
    public partial bool IsShowingHidden { get; set; }

    public bool IsShowingChanges => !IsShowingHidden;

    public string UnstagedTitle => IsShowingHidden ? "Hidden" : "Unstaged";

    public string UnstagedEmptyText => IsShowingHidden ? "Nothing hidden. Select files and press H to hide them." : "No changes";

    /// <summary>A repository was just picked and its files aren't read yet (the lists say so, the dropdowns wait).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsUnstagedEmpty))]
    public partial bool IsOpening { get; set; }

    [ObservableProperty]
    public partial string OpeningName { get; set; } = string.Empty;

    public bool ShowsUnstagedEmpty => IsUnstagedEmpty && !IsOpening;

    [ObservableProperty]
    public partial bool IsFlat { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnstagedEmpty), nameof(ShowsUnstagedEmpty), nameof(ChangedFileCount), nameof(HasChangedFiles))]
    public partial int UnstagedCount { get; set; }

    public bool IsUnstagedEmpty => UnstagedCount == 0;

    public bool IsStagedEmpty => StagedCount == 0;

    /// <summary>For the count on the Changes tab: files in either list (hidden ones don't count).</summary>
    public int ChangedFileCount => _visibleUnstagedCount + StagedCount;

    // Unstaged files that aren't hidden, whichever list is showing.
    private int _visibleUnstagedCount;

    public bool HasChangedFiles => ChangedFileCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StagedCountText), nameof(CanCommit), nameof(IsStagedEmpty), nameof(ChangedFileCount), nameof(HasChangedFiles))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial int StagedCount { get; set; }

    [ObservableProperty]
    public partial int HiddenCount { get; set; }

    public string StagedCountText => StagedCount == 1 ? "1 file staged" : $"{StagedCount} files staged";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CommitButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial bool IsAmend { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CommitButtonText), nameof(IsNotCommitting))]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    public partial bool IsCommitting { get; set; }

    public bool IsNotCommitting => !IsCommitting;

    private bool _agentCommitting;

    /// <summary>An agent is committing: the commit button says "Committing…" as if you'd pressed it.</summary>
    public void ShowAgentCommitting(bool committing)
    {
        if (committing && !IsCommitting)
        {
            _agentCommitting = true;
            IsCommitting = true;
        }
        else if (!committing && _agentCommitting)
        {
            _agentCommitting = false;
            IsCommitting = false;
        }
    }

    public bool CanCommit => !IsCommitting && Summary.Trim().Length > 0 && (StagedCount > 0 || IsAmend);

    public string CommitButtonText =>
        IsCommitting ? "Committing…" :
        IsAmend ? "Amend last commit" :
        string.IsNullOrEmpty(BranchName) ? "Commit" : $"Commit to {BranchName}";

    /// <summary>The commit just made from this box, shown in the green strip with Undo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastCommit), nameof(LastCommitTitle), nameof(LastCommitDetails))]
    public partial CommitInfo? LastCommit { get; set; }

    public bool HasLastCommit => LastCommit is not null;

    /// <summary>Raised after a commit, in parts. The window shows it as a toast with Undo.</summary>
    public event Action<CommitToast>? CommitDone;

    /// <summary>For the toast's Undo button.</summary>
    public System.Windows.Input.ICommand UndoCommit => UndoLastCommitCommand;

    public string LastCommitTitle => LastCommit is null
        ? string.Empty
        : $"{(LastCommit.WasAmend ? "Amended" : "Committed")} “{LastCommit.Summary}” to {_lastCommitBranch}";

    public string LastCommitDetails => LastCommit is null
        ? string.Empty
        : $"{LastCommit.ShortSha} · {(LastCommit.FileCount == 1 ? "1 file" : $"{LastCommit.FileCount} files")}";

    /// <summary>Starts showing a repository (or nothing, for null).</summary>
    public async Task OpenAsync(string? repositoryPath)
    {
        _watcher?.Dispose();
        _watcher = null;

        RepositoryPath = repositoryPath;
        OpeningName = repositoryPath is null ? string.Empty : Path.GetFileName(repositoryPath.TrimEnd('/', '\\'));
        IsOpening = repositoryPath is not null; // until its first status read: the last repository's files go now
        _status = WorkingTreeStatus.Empty;
        _sideConflicts = null;
        _moves.Clear(); // the last repository's moves don't apply to this one's files
        _committed.Clear();
        _stashing.Clear();
        _stashingAll = false;
        _stashesGoing.Clear();
        _resolving.Clear();
        _discarding.Clear();
        _discardingAll = false;
        IsShowingHidden = false;
        IsAmend = false;
        LastCommit = null;
        Summary = string.Empty;
        Description = string.Empty;
        UpdateTrees(); // empty, before anything is awaited
        await Diff.ShowAsync(repositoryPath ?? string.Empty, null, staged: false);

        if (repositoryPath is null)
        {
            _status = WorkingTreeStatus.Empty;
            UpdateTrees();
            return;
        }

        // Hidden files follow the repo's GitHub address, so moving or re-cloning keeps them.
        // Lists saved under the folder path (before this, or before a remote existed) move over.
        var remote = await _repositories.GetRemoteUrlAsync(repositoryPath);
        _hiddenKey = HiddenFilesStore.KeyFor(repositoryPath, remote);
        _hidden.MoveKey(repositoryPath, _hiddenKey);

        _watcher = new RepositoryWatcher(repositoryPath);
        // Files changed on disk (an editor, Unity, or git in a terminal). The main window refreshes
        // everything (branch, sync counts and these lists); without a listener, just the lists.
        _watcher.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            _ = ChangedOnDisk is { } handler ? handler() : RefreshAsync());

        await RefreshAsync();
    }

    /// <summary>Re-reads git status. Safe to call often: overlapping calls are merged.</summary>
    public async Task RefreshAsync()
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        if (!await _refreshGate.WaitAsync(0))
        {
            // A refresh is running; run once more when it's done so nothing is missed.
            _refreshPending = true;
            return;
        }

        try
        {
            // Each read is for the repository open when it starts. One asked for meanwhile runs after it, even when
            // the read failed or another repository was opened (that one's first read mustn't be lost).
            do
            {
                _refreshPending = false;
                if (RepositoryPath is not { } reading)
                {
                    break;
                }

                try
                {
                    var finished = _lastFinished; // git commands done before this read: it includes them
                    var status = await _changes.GetStatusAsync(reading, Diff.StagedAgainst);
                    var sideConflicts = ConflictsPath is { } side && Directory.Exists(side)
                        ? (await _changes.GetStatusAsync(side)).Unstaged.Where(change => change.Kind == ChangeKind.Conflicted).ToList()
                        : null;

                    if (RepositoryPath != reading)
                    {
                        _refreshPending = true; // another repository was opened meanwhile: read that one
                        continue;
                    }

                    _status = status;
                    _sideConflicts = sideConflicts;
                    SettleUpTo(finished);
                    UpdateTrees();
                    IsOpening = false;
                    DiscardAllCommand.NotifyCanExecuteChanged();
                    await RefreshDiffAsync();
                    await RefreshStashesAsync(reading);
                }
                catch (GitCommandException exception)
                {
                    MessageRaised?.Invoke(exception.Message);
                    if (RepositoryPath == reading)
                    {
                        IsOpening = false; // it can't be read: don't keep the dropdowns waiting
                    }
                }
            }
            while (_refreshPending);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>Shows the diff for a file picked in one of the trees.</summary>
    public Task SelectFileAsync(FileTreeNodeViewModel? node, bool staged) =>
        Diff.ShowAsync(RepositoryPath ?? string.Empty, node?.IsFile == true ? node.Change : null, staged);

    // ---- Actions on the selection (called from the view) ----

    /// <summary>Enter / double-click: Unstaged → Staged, or Staged → Unstaged.</summary>
    public Task ToggleStageAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection, bool fromStaged) =>
        fromStaged ? UnstageAsync(selection) : StageAsync(selection);

    /// <summary>Moves the files to Staged at once; git catches up in the background (they move back if it fails).</summary>
    public Task StageAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection)
    {
        var files = FilesOf(selection).Select(file => file.Path).ToList();
        var paths = PathsOf(selection);
        RunInBackground(Describe("Staging", files), toStaged: true, files, "Couldn't stage", repository => _changes.StageAsync(repository, paths));
        return Task.CompletedTask;
    }

    /// <summary>Moves the files back to Unstaged at once; git catches up in the background.</summary>
    public Task UnstageAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection)
    {
        var files = FilesOf(selection).Select(file => file.Path).ToList();
        var paths = PathsOf(selection);
        var stagedAgainst = Diff.StagedAgainst;
        RunInBackground(Describe("Unstaging", files), toStaged: false, files, "Couldn't unstage", repository => _changes.UnstageAsync(repository, paths, stagedAgainst));
        return Task.CompletedTask;
    }

    // ---- Changes that show at once while git catches up (stage, unstage, discard) ----

    // One git command at a time: quick Enters in a row mustn't trip over git's index lock.
    private readonly SemaphoreSlim _gitQueue = new(1, 1);

    // Files shown in their new list (Staged, or back in Unstaged) before git's status says so. The newest move of a
    // file wins: an older one finishing doesn't put it back.
    private readonly Dictionary<string, (bool ToStaged, int Move)> _moves = new(StringComparer.Ordinal);
    private int _lastMove;

    // Moves (and discards) whose git command finished, each waiting for a status read that started after it. Until
    // then they still show as moved: a read already under way (the watcher starts one as soon as git touches the
    // index) has the old state, and would flash the files back for a moment.
    private readonly List<(int Ticket, Action Settle)> _settling = [];
    private int _lastFinished;

    private void Settle(Action settle) => _settling.Add((++_lastFinished, settle));

    // Called with the git status about to be shown: drops the moves that status already includes.
    private void SettleUpTo(int finished)
    {
        foreach (var item in _settling.Where(item => item.Ticket <= finished).ToList())
        {
            item.Settle();
            _settling.Remove(item);
        }
    }

    // Files that were in Staged when a commit went in: they leave Staged at once, before a fresh status read says so.
    private readonly HashSet<string> _committed = new(StringComparer.Ordinal);

    // The paths Staged shows right now (what a commit takes).
    private List<string> _stagedShown = [];

    private bool IsMoving(string path, bool toStaged) => _moves.TryGetValue(path, out var move) && move.ToStaged == toStaged;

    private static string Describe(string verb, IReadOnlyList<string> files) =>
        files.Count == 1 ? $"{verb} {Path.GetFileName(files[0])}" : $"{verb} {files.Count} files";

    // Marks the files as moved (the lists show them in their new place), runs git in the queue, then refreshes.
    private void RunInBackground(string description, bool toStaged, IReadOnlyList<string> files, string failure, Func<string, Task> work)
    {
        if (RepositoryPath is not { } repository || files.Count == 0)
        {
            return;
        }

        var move = ++_lastMove;
        foreach (var file in files)
        {
            _moves[file] = (toStaged, move);
            _committed.Remove(file); // staged again after the commit: it shows
        }

        UpdateTrees();
        _ = RunAsync();

        async Task RunAsync()
        {
            BackgroundWork?.Invoke(description, false);
            await _gitQueue.WaitAsync();
            try
            {
                await work(repository);
            }
            catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
            {
                MessageRaised?.Invoke($"{failure}: {exception.Message}");
            }
            finally
            {
                Settle(() =>
                {
                    foreach (var file in files.Where(file => _moves.TryGetValue(file, out var now) && now.Move == move))
                    {
                        _moves.Remove(file);
                    }
                });
                _gitQueue.Release();
                BackgroundWork?.Invoke(description, true);
            }

            await RefreshAsync(); // the real state (anything that didn't work moves back)
        }
    }

    /// <summary>Del: throw away unstaged changes, after asking.</summary>
    public async Task DiscardAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection)
    {
        var files = FilesOf(selection).Select(file => file.Change!).ToList();
        if (files.Count == 0 || RepositoryPath is null)
        {
            return;
        }

        var untracked = files.Count(file => file.Kind == ChangeKind.Untracked);
        var what = files.Count == 1 ? files[0].Path : $"{files.Count} files";
        var detail = untracked == 0
            ? "Your changes will be lost. This can't be undone."
            : untracked == files.Count
                ? $"New files are moved to {PlatformText.Trash}."
                : $"Changes to existing files are lost and can't be undone. New files are moved to {PlatformText.Trash}.";

        if (await _dialogs.ConfirmAsync($"Discard changes to {what}?", detail, "Discard"))
        {
            // Gone from the list at once; git finishes in the background (they come back if it fails).
            DiscardInBackground(files.Select(file => file.Path), all: false, repository => _changes.DiscardAsync(repository, files));
        }
    }

    // ---- Discarding in the background: the files leave the list right away ----

    private readonly HashSet<string> _discarding = new(StringComparer.Ordinal);
    private bool _discardingAll;

    /// <summary>Raised while a discard runs and when it ends (for the "running" indicator): (description, done).</summary>
    public event Action<string, bool>? BackgroundWork;

    private void DiscardInBackground(IEnumerable<string> paths, bool all, Func<string, Task> discard)
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        var list = paths.ToList();
        _discarding.UnionWith(list);
        _discardingAll |= all;
        UpdateTrees();
        if (Diff.Change is { } shown && (all || list.Contains(shown.Path)))
        {
            _ = Diff.ShowAsync(repository, null, staged: false);
        }

        var description = all ? "Discarding all changes" : list.Count == 1 ? $"Discarding {Path.GetFileName(list[0])}" : $"Discarding {list.Count} files";
        _ = RunDiscardAsync();

        async Task RunDiscardAsync()
        {
            BackgroundWork?.Invoke(description, false);
            await _gitQueue.WaitAsync();
            try
            {
                await discard(repository);
            }
            catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
            {
                MessageRaised?.Invoke($"Couldn't discard: {exception.Message}");
            }
            finally
            {
                Settle(() =>
                {
                    _discarding.ExceptWith(list);
                    _discardingAll &= !all;
                });
                _gitQueue.Release();
                BackgroundWork?.Invoke(description, true);
            }

            await RefreshAsync(); // anything that couldn't go comes back
        }
    }

    /// <summary>H: hide the selection, or unhide it when the hidden list is showing.</summary>
    public async Task ToggleHiddenAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection)
    {
        if (RepositoryPath is null || selection.Count == 0)
        {
            return;
        }

        var entries = selection.Select(node => node.IsFolder ? node.Path + "/" : node.Path).ToList();

        if (IsShowingHidden)
        {
            _hidden.Unhide(_hiddenKey, entries);
        }
        else
        {
            _hidden.Hide(_hiddenKey, entries);
        }

        UpdateTrees();
        await RefreshDiffAsync();
    }

    [RelayCommand]
    private Task UnstageAllAsync() => UnstageAsync(Staged.Roots.ToList());

    [RelayCommand]
    private async Task ToggleHiddenViewAsync()
    {
        IsShowingHidden = !IsShowingHidden;
        UpdateTrees();
        await RefreshDiffAsync();
    }

    [RelayCommand]
    private void ToggleFlat()
    {
        IsFlat = !IsFlat;
        _settings.Settings.FlatFileList = IsFlat;
        _settings.Save();
        UpdateTrees();
    }

    /// <summary>Stage or unstage the file shown in the diff (buttons in the diff header).</summary>
    [RelayCommand]
    private Task StageShownFileAsync() =>
        Diff.Change is not { } change ? Task.CompletedTask
        : Diff.IsStaged ? (Staged.FindFile(change.Path) is { } staged ? UnstageAsync([staged]) : Task.CompletedTask)
        : Unstaged.FindFile(change.Path) is { } unstaged ? StageAsync([unstaged]) : Task.CompletedTask;

    [RelayCommand]
    private Task DiscardShownFileAsync() =>
        Diff.Change is { } change && Unstaged.FindFile(change.Path) is { } node ? DiscardAsync([node]) : Task.CompletedTask;

    // ---- Hunks and lines (Phase 3b) ----

    private async Task ApplyLinesAsync(IReadOnlySet<DiffLineRef> lines, bool discard)
    {
        if (RepositoryPath is not { } repository || Diff.Change is not { } change || Diff.CurrentDiff is not { } shown || lines.Count == 0)
        {
            return;
        }

        if (discard)
        {
            if (Diff.IsStaged)
            {
                return; // staged changes are unstaged first, never discarded directly
            }

            var what = lines.Count == 1 ? "this line" : $"these {lines.Count} lines";
            if (!await _dialogs.ConfirmAsync($"Discard {what}?", "Those changes will be lost. This can't be undone.", "Discard"))
            {
                return;
            }
        }

        try
        {
            if (discard)
            {
                await _partial.DiscardAsync(repository, change, shown, lines);
            }
            else if (Diff.IsStaged)
            {
                await _partial.UnstageAsync(repository, change, shown, lines);
            }
            else
            {
                await _partial.StageAsync(repository, change, shown, lines);
            }
        }
        catch (StaleDiffException exception)
        {
            MessageRaised?.Invoke(exception.Message);
        }
        catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
        {
            MessageRaised?.Invoke(exception is GitCommandException git && !string.IsNullOrWhiteSpace(git.Result.StandardError)
                ? $"Couldn't apply that change: {git.Result.StandardError.Trim()}"
                : exception.Message);
        }

        await RefreshAsync();
    }

    /// <summary>
    /// A clean slate: every uncommitted change goes (staged, unstaged, new and hidden files), after asking.
    /// New files go to the Recycle Bin. Committed work and stashes stay.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasAnythingToDiscard))]
    private async Task DiscardAllAsync()
    {
        if (RepositoryPath is null)
        {
            return;
        }

        var count = _status.Unstaged.Count + _status.Staged.Count;
        var during = IsOperationActive ? " The stopped rebase (or merge) stays in progress: Continue or Abort it afterwards." : string.Empty;
        if (!await _dialogs.ConfirmAsync(
                $"Discard all {(count == 1 ? "1 change" : $"{count} changes")}?",
                $"Every uncommitted change goes: staged and unstaged edits, new files (to {PlatformText.Trash}) and files you've hidden. " +
                "Your commits and stashes aren't touched." + during,
                "Discard all"))
        {
            return;
        }

        DiscardInBackground([], all: true, repository => _changes.DiscardAllAsync(repository));
    }

    private bool HasAnythingToDiscard() => _status.Unstaged.Count + _status.Staged.Count > 0;

    /// <summary>Right-click Stash… in Unstaged; with files selected, stashes only those (untick to stash everything).</summary>
    public async Task StashAsync(IReadOnlyCollection<FileTreeNodeViewModel> selection)
    {
        if (RepositoryPath is not { } repository || _status.Unstaged.Count + _status.Staged.Count == 0)
        {
            return;
        }

        var selectedPaths = PathsOf(selection);
        var answer = await _dialogs.AskNameAsync(new NameDialogOptions(
            "Stash changes",
            "Puts your uncommitted changes aside (new files too), so the working tree is clean. Bring them back from Stashes.",
            $"WIP on {BranchName}",
            "Stash",
            _ => Task.FromResult<string?>(null),
            CheckBoxText: selectedPaths.Count > 0 ? $"Only the {selectedPaths.Count} selected file(s)" : null,
            CheckBoxDefault: selectedPaths.Count > 0,
            AllowEmpty: true));

        if (answer is null)
        {
            return;
        }

        var message = answer.Name.Length > 0 ? answer.Name : null;
        var only = answer.IsChecked ? FilesOf(selection).Select(file => file.Path).ToList() : null;
        await RunShowingAsync(
            () => { if (only is null) { _stashingAll = true; } else { _stashing.UnionWith(only); } },
            () => { if (only is null) { _stashingAll = false; } else { _stashing.ExceptWith(only); } },
            async path =>
        {
            if (!await _stashes.PushAsync(path, message, answer.IsChecked ? selectedPaths : null))
            {
                MessageRaised?.Invoke("There was nothing to stash.");
            }
        });
    }

    public async Task ApplyStashAsync(StashItemViewModel item, bool remove)
    {
        if (RepositoryPath is null)
        {
            return;
        }

        await RunAsync(async path =>
        {
            switch (await _stashes.ApplyAsync(path, item.Stash, remove))
            {
                case Core.Stashes.StashApplyOutcome.Blocked:
                    MessageRaised?.Invoke("Your current changes are in the way of that stash. Commit or stash them first. Nothing was changed.");
                    break;
                case Core.Stashes.StashApplyOutcome.Conflict:
                    MessageRaised?.Invoke("The stash was applied, but some files clash with it: they're under Conflicts in the Changes tab. " +
                                          "The stash is kept, just in case.");
                    break;
            }
        });
    }

    public async Task DropStashAsync(StashItemViewModel item)
    {
        if (RepositoryPath is null ||
            !await _dialogs.ConfirmAsync($"Delete the stash “{item.Message}”?", "Its changes will be gone. This can't be undone.", "Delete stash"))
        {
            return;
        }

        var sha = item.Stash.Sha;
        await RunShowingAsync(
            () => { _stashesGoing.Add(sha); Stashes.Remove(item); OnPropertyChanged(nameof(StashCount)); OnPropertyChanged(nameof(HasStashes)); },
            () => _stashesGoing.Remove(sha),
            path => _stashes.DropAsync(path, item.Stash));
    }

    partial void OnSelectedStashChanged(StashItemViewModel? value) => _ = LoadStashFilesAsync(value);

    partial void OnSelectedStashFileChanged(FileChange? value)
    {
        if (RepositoryPath is { } repository && SelectedStash is { } stash && value is not null)
        {
            _ = Diff.ShowCommitFileAsync(repository, value, token => _stashes.GetFileDiffAsync(repository, stash.Stash, value, token));
        }
    }

    private async Task LoadStashFilesAsync(StashItemViewModel? stash)
    {
        StashFiles.Clear();

        if (stash is null || RepositoryPath is not { } repository)
        {
            return;
        }

        try
        {
            foreach (var file in await _stashes.GetFilesAsync(repository, stash.Stash))
            {
                StashFiles.Add(file);
            }
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke($"Couldn't read the stash: {exception.Message}");
        }
    }

    private async Task RefreshStashesAsync(string repository)
    {
        var list = (await _stashes.ListAsync(repository)).Where(stash => !_stashesGoing.Contains(stash.Sha)).ToList();

        // Only rebuild when something changed, so the selection survives auto-refresh.
        if (list.Select(s => s.Sha).SequenceEqual(Stashes.Select(s => s.Stash.Sha)))
        {
            return;
        }

        var selectedSha = SelectedStash?.Stash.Sha;
        Stashes.Clear();
        foreach (var stash in list)
        {
            Stashes.Add(new StashItemViewModel(stash, this));
        }

        SelectedStash = Stashes.FirstOrDefault(s => s.Stash.Sha == selectedSha);
        OnPropertyChanged(nameof(StashCount));
        OnPropertyChanged(nameof(HasStashes));
    }

    /// <summary>Raised to show the commits that changed a file: its path (the one it had in the last commit).</summary>
    public event Action<string>? FileHistoryRequested;

    public void ShowFileHistory(FileTreeNodeViewModel node) => FileHistoryRequested?.Invoke(node.Change?.OriginalPath ?? node.Path);

    /// <summary>Raised to show who last changed each line of a file: its path.</summary>
    public event Action<string>? BlameRequested;

    public void ShowBlame(FileTreeNodeViewModel node) => BlameRequested?.Invoke(node.Path);

    public void OpenInEditor(FileTreeNodeViewModel node) => _shell.OpenInEditor(FullPath(node));

    /// <summary>Folder tree (false) or flat list (true), from Settings.</summary>
    public void SetFlat(bool flat)
    {
        if (IsFlat != flat)
        {
            ToggleFlatCommand.Execute(null);
        }
    }

    public void ShowInExplorer(FileTreeNodeViewModel node) => _shell.ShowInExplorer(FullPath(node));

    public Task CopyPathAsync(FileTreeNodeViewModel node) => _shell.CopyTextAsync(node.Path);

    // ---- Commit ----

    partial void OnIsAmendChanged(bool value)
    {
        _ = LoadAmendMessageAsync(value);
        _ = ShowAmendFilesAsync(value);
    }

    // Amending: Staged shows the last commit's files too (compared with the commit before it), so what's in Staged is
    // exactly what the amended commit will hold. Unstaging one takes it out of the commit.
    private async Task ShowAmendFilesAsync(bool amend)
    {
        // First, at once: add (or take away) the last commit's files in Staged. The exact comparison follows.
        await PreviewAmendFilesAsync(amend);

        try
        {
            Diff.StagedAgainst = amend && RepositoryPath is { } repository && await _changes.HasCommitsAsync(repository)
                ? await _changes.GetAmendBaseAsync(repository)
                : null;
        }
        catch (GitCommandException exception)
        {
            Diff.StagedAgainst = null;
            MessageRaised?.Invoke(exception.Message);
        }

        await RefreshAsync();
    }

    // What Staged held just before Amend was ticked, to put back when it's unticked.
    private HashSet<string>? _stagedBeforeAmend;

    private async Task PreviewAmendFilesAsync(bool amend)
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        try
        {
            if (amend)
            {
                _stagedBeforeAmend = _status.Staged.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
                var last = await _changes.GetLastCommitFilesAsync(repository);
                if (!IsAmend || RepositoryPath != repository)
                {
                    return; // unticked (or another repository) meanwhile
                }

                var staged = _status.Staged.Concat(last).DistinctBy(change => change.Path).OrderBy(change => change.Path, StringComparer.Ordinal).ToList();
                _status = _status with { Staged = staged };
            }
            else if (_stagedBeforeAmend is { } before)
            {
                var last = (await _changes.GetLastCommitFilesAsync(repository)).Select(change => change.Path).Where(path => !before.Contains(path)).ToHashSet(StringComparer.Ordinal);
                if (IsAmend || RepositoryPath != repository)
                {
                    return;
                }

                _status = _status with { Staged = _status.Staged.Where(change => !last.Contains(change.Path)).ToList() };
            }

            UpdateTrees();
        }
        catch (Exception exception) when (exception is GitCommandException or IOException)
        {
            // Only a preview: the real refresh right after shows the truth (and any error).
        }
    }

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task CommitAsync()
    {
        if (RepositoryPath is not { } repository || !CanCommit)
        {
            return;
        }

        IsCommitting = true;

        // Stages and unstages still running go in first, so the commit takes what Staged shows.
        await _gitQueue.WaitAsync();
        var queued = true;
        try
        {
            var message = (Summary, Description);
            var committing = _stagedShown;
            var commit = await _commits.CommitAsync(repository, CommitService.BuildMessage(Summary, Description), IsAmend);

            // They leave Staged now; a status read already under way (the watcher starts one as git writes) still
            // lists them, so they stay hidden until a read that started after the commit.
            _committed.UnionWith(committing);
            Settle(() => _committed.ExceptWith(committing));
            _gitQueue.Release();
            queued = false;
            UpdateTrees();

            _lastCommitMessage = message;
            _lastCommitBranch = BranchName;
            LastCommit = commit;
            CommitDone?.Invoke(new CommitToast(commit.WasAmend ? "Amended" : "Committed", LastCommitDetails, commit.Summary, _lastCommitBranch ?? string.Empty));

            // Clear the box. Reset the amend memory first so unticking Amend doesn't bring text back.
            _messageBeforeAmend = (string.Empty, string.Empty);
            IsAmend = false;
            Summary = string.Empty;
            Description = string.Empty;
            Committed?.Invoke();
        }
        catch (GitCommandException exception)
        {
            // Usually a commit hook said no; its output explains why.
            MessageRaised?.Invoke("Couldn't commit: " + (string.IsNullOrWhiteSpace(exception.Result.StandardError) ? exception.Message : exception.Result.StandardError.Trim()));
        }
        finally
        {
            if (queued)
            {
                _gitQueue.Release();
            }

            IsCommitting = false;
            await RefreshAsync();
        }
    }

    /// <summary>Takes back the commit in the green strip: its files return to Staged, its message to the box.</summary>
    [RelayCommand]
    private async Task UndoLastCommitAsync()
    {
        if (RepositoryPath is not { } repository || LastCommit is not { } commit)
        {
            return;
        }

        try
        {
            if (await _commits.UndoAsync(repository, commit) is { } reason)
            {
                MessageRaised?.Invoke(reason);
                return;
            }

            LastCommit = null;
            (Summary, Description) = _lastCommitMessage;
            Committed?.Invoke(); // the main window refreshes branch info, same as after a commit
        }
        catch (GitCommandException exception)
        {
            MessageRaised?.Invoke($"Couldn't undo the commit: {exception.Message}");
        }
        finally
        {
            await RefreshAsync();
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _refreshGate.Dispose();
    }

    private async Task LoadAmendMessageAsync(bool amend)
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        if (amend)
        {
            _messageBeforeAmend = (Summary, Description);
            if (await _commits.GetLastMessageAsync(repository) is { } last)
            {
                (Summary, Description) = CommitService.SplitMessage(last);
            }
        }
        else
        {
            (Summary, Description) = _messageBeforeAmend;
        }
    }

    // ---- Helpers ----

    // The conflicts of a rebase running aside (from the side folder), or null.
    private List<FileChange>? _sideConflicts;

    private void UpdateTrees()
    {
        // Conflicts get their own list above Unstaged, and are never hidden.
        var conflicts = (_sideConflicts ?? _status.Unstaged.Where(change => change.Kind == ChangeKind.Conflicted))
            .Where(change => !_resolving.Contains(change.Path)).ToList();
        // Files being discarded in the background are already gone, and ones being staged or unstaged already moved.
        var unstagedNow = (_discardingAll || _stashingAll ? []
            : _status.Unstaged.Where(change => !_discarding.Contains(change.Path) && !_stashing.Contains(change.Path) && !_resolving.Contains(change.Path))).ToList();
        var stagedNow = _discardingAll || _stashingAll ? [] : _status.Staged.Where(change => !_stashing.Contains(change.Path)).ToList();
        var toStaged = unstagedNow.Where(change => IsMoving(change.Path, toStaged: true))
            .Select(change => change.Kind == ChangeKind.Untracked ? change with { Kind = ChangeKind.Added } : change);
        var toUnstaged = stagedNow.Where(change => IsMoving(change.Path, toStaged: false))
            .Select(change => change.Kind == ChangeKind.Added ? change with { Kind = ChangeKind.Untracked } : change);
        var stagedView = stagedNow.Where(change => !IsMoving(change.Path, toStaged: false)).Concat(toStaged)
            .Where(change => !_committed.Contains(change.Path))
            .DistinctBy(change => change.Path).OrderBy(change => change.Path, StringComparer.Ordinal).ToList();
        _stagedShown = [.. stagedView.Select(change => change.Path)];
        var others = unstagedNow.Where(change => !IsMoving(change.Path, toStaged: true)).Concat(toUnstaged)
            .DistinctBy(change => change.Path).OrderBy(change => change.Path, StringComparer.Ordinal)
            .Where(change => change.Kind != ChangeKind.Conflicted).ToList();
        UpdateConflicts(conflicts);

        var hidden = others.Where(change => _hidden.IsHidden(_hiddenKey, change.Path)).ToList();
        var visible = others.Where(change => !_hidden.IsHidden(_hiddenKey, change.Path)).ToList();

        Unstaged.Update(IsShowingHidden ? hidden : visible, IsFlat);
        Staged.Update(stagedView, IsFlat);

        _visibleUnstagedCount = visible.Count;
        UnstagedCount = Unstaged.FileCount;
        StagedCount = Staged.FileCount;
        HiddenCount = hidden.Count;
    }

    private void UpdateConflicts(List<FileChange> conflicts)
    {
        var selected = SelectedConflict?.Path;

        if (!conflicts.Select(c => c.Path).SequenceEqual(ConflictFiles.Select(c => c.Path)))
        {
            ConflictFiles.Clear();
            foreach (var conflict in conflicts)
            {
                ConflictFiles.Add(conflict);
            }
        }

        // Selection first: the window may open the first conflict when the count changes.
        SelectedConflict = ConflictFiles.FirstOrDefault(c => c.Path == selected);
        ConflictCount = conflicts.Count;
    }

    /// <summary>Keeps the diff in sync after a refresh: reload it, or clear it if the file left its list.</summary>
    private Task RefreshDiffAsync()
    {
        // Nothing shown, or a stash file (read-only): a working-tree refresh doesn't affect it.
        if (Diff.Change is not { } shown || Diff.IsReadOnly)
        {
            return Task.CompletedTask;
        }

        var node = (Diff.IsStaged ? Staged : Unstaged).FindFile(shown.Path);
        return Diff.ShowAsync(RepositoryPath ?? string.Empty, node?.Change, Diff.IsStaged);
    }

    // Stashing, dropping a stash and resolving a conflict show at once; they stay shown until a status read that
    // started after git was done (like staging), and whatever git refused comes back with that read.
    private readonly HashSet<string> _stashing = new(StringComparer.Ordinal);
    private bool _stashingAll;
    private readonly HashSet<string> _stashesGoing = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resolving = new(StringComparer.Ordinal);

    private async Task RunShowingAsync(Action show, Action settle, Func<string, Task> action)
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        show();
        UpdateTrees();
        await _gitQueue.WaitAsync(); // after stages still running, like a commit
        try
        {
            await action(repository);
        }
        catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
        {
            MessageRaised?.Invoke(exception.Message);
        }
        finally
        {
            Settle(settle);
            _gitQueue.Release();
        }

        await RefreshAsync();
    }

    private async Task RunAsync(Func<string, Task> action)
    {
        if (RepositoryPath is not { } repository)
        {
            return;
        }

        try
        {
            await action(repository);
        }
        catch (Exception exception) when (exception is GitCommandException or IOException or UnauthorizedAccessException)
        {
            MessageRaised?.Invoke(exception.Message);
        }

        await RefreshAsync();
    }

    private static List<FileTreeNodeViewModel> FilesOf(IEnumerable<FileTreeNodeViewModel> selection) =>
        selection.SelectMany(node => node.Files()).Where(file => file.Change is not null).DistinctBy(file => file.Path).ToList();

    private static List<string> PathsOf(IEnumerable<FileTreeNodeViewModel> selection) =>
        FilesOf(selection).SelectMany(file => file.Change!.OriginalPath is { } original ? new[] { original, file.Path } : [file.Path]).Distinct().ToList();

    private string FullPath(FileTreeNodeViewModel node) =>
        Path.Combine(RepositoryPath ?? string.Empty, node.Path.Replace('/', Path.DirectorySeparatorChar));
}
