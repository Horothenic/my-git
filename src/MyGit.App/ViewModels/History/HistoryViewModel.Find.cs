using CommunityToolkit.Mvvm.Input;

namespace MyGit.App.ViewModels.History;

/// <summary>Finding a commit, a file's history and who changed its lines: a card over the window that can end at a row of the graph.</summary>
public sealed partial class HistoryViewModel
{
    /// <summary>Raised when a commit was picked elsewhere and should be seen: the window goes to the History tab.</summary>
    public event Action? ShowRequested;

    /// <summary>The search button above the branches (and the command palette).</summary>
    [RelayCommand]
    private Task FindCommitAsync() => ShowFinderAsync(path: null);

    /// <summary>The commits that changed a file, with what each changed in it.</summary>
    public Task ShowFileHistoryAsync(string path) => ShowFinderAsync(path);

    /// <summary>Who last changed each line of a file: the one on disk, or as it was in a commit.</summary>
    public async Task ShowBlameAsync(string path, string? sha)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var blame = new BlameViewModel(_history, repository, path, sha);
        await _dialogs.ShowBlameAsync(blame);
        if (blame.Chosen is { } chosen)
        {
            await ShowCommitAsync(chosen);
        }
    }

    private async Task ShowFinderAsync(string? path)
    {
        if (_repositoryPath is not { } repository)
        {
            return;
        }

        var finder = new CommitFinderViewModel(_history, _diffs, repository, path);
        await _dialogs.ShowCommitFinderAsync(finder);
        if (finder.Chosen is { } sha)
        {
            await ShowCommitAsync(sha);
        }
    }

    /// <summary>Goes to the History tab with this commit selected.</summary>
    private async Task ShowCommitAsync(string sha)
    {
        ShowRequested?.Invoke();
        if (await FindRowAsync(sha) is { } row)
        {
            SelectedCommit = row;
        }
        else
        {
            MessageRaised?.Invoke($"{sha[..7]} isn't drawn in the graph: it's on a branch that isn't pinned, or very far back.");
        }
    }
}
