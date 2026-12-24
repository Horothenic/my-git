using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyGit.Core.Git;
using MyGit.Core.History;

namespace MyGit.App.ViewModels.History;

/// <summary>A line in the blame card. Who and when are said once per run of lines from the same commit.</summary>
public sealed class BlameRowViewModel(BlameLine line, bool startsRun)
{
    public string? Sha { get; } = line.Sha;

    public string Number { get; } = line.Number.ToString(CultureInfo.InvariantCulture);

    public string Text { get; } = line.Text;

    public string Who { get; } = !startsRun ? string.Empty : line.Sha is null ? "Not committed yet" : line.Author;

    public string When { get; } = startsRun && line.Sha is not null ? CommitRowViewModel.Describe(line.AuthoredAt) : string.Empty;

    public string ToolTip { get; } = line.Sha is { } sha
        ? $"{sha[..7]} {line.Subject}\n{line.Author}, {line.AuthoredAt.ToString("f", CultureInfo.CurrentCulture)}"
        : "You changed this line and didn't commit it yet.";
}

/// <summary>"Who changed each line": a file's lines with the commit that last changed each, which can be shown in the History tab.</summary>
public sealed partial class BlameViewModel : ObservableObject
{
    private readonly HistoryService _history;
    private readonly string _repositoryPath;
    private readonly string _path;
    private readonly string? _sha;

    /// <param name="sha">The file as it was in this commit; null for the one on disk.</param>
    public BlameViewModel(HistoryService history, string repositoryPath, string path, string? sha)
    {
        _history = history;
        _repositoryPath = repositoryPath;
        _path = path;
        _sha = sha;
        Subtitle = sha is null ? path : $"{path}, as it was in {sha[..7]}";
    }

    /// <summary>Raised when the card should close.</summary>
    public event Action? Finished;

    public string Subtitle { get; }

    [ObservableProperty]
    public partial IReadOnlyList<BlameRowViewModel> Lines { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowInHistoryCommand))]
    public partial BlameRowViewModel? Selected { get; set; }

    /// <summary>Why there are no lines, or what the selected one's commit is.</summary>
    [ObservableProperty]
    public partial string Note { get; private set; } = "Reading the file's history…";

    /// <summary>The commit to show in the History tab, or null when the card was just closed.</summary>
    public string? Chosen { get; private set; }

    /// <summary>Fills the list (when the card opens).</summary>
    public async Task LoadAsync()
    {
        try
        {
            var lines = await _history.BlameAsync(_repositoryPath, _path, _sha);
            if (lines.Any(line => line.Text.Contains('\0')))
            {
                Note = "This isn't a text file, so it has no lines to show.";
                return;
            }

            Lines = lines.Select((line, index) => new BlameRowViewModel(line, index == 0 || lines[index - 1].Sha != line.Sha)).ToList();
            Note = lines.Count == 0 ? "The file is empty." : "Select a line to see its commit.";
        }
        catch (GitCommandException exception)
        {
            var error = exception.Result.StandardError.Trim();
            Note = error.Contains("no such path", StringComparison.OrdinalIgnoreCase)
                ? "This file isn't in a commit yet, so nobody changed it before you."
                : error.Length > 0 ? error : exception.Message;
        }
    }

    partial void OnSelectedChanged(BlameRowViewModel? value)
    {
        if (value is not null)
        {
            Note = value.ToolTip.Split('\n')[0];
        }
    }

    [RelayCommand(CanExecute = nameof(HasCommit))]
    private void ShowInHistory()
    {
        Chosen = Selected?.Sha;
        Finished?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => Finished?.Invoke();

    private bool HasCommit() => Selected?.Sha is not null;
}
