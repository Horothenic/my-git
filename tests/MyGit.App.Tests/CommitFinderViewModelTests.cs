using MyGit.App.ViewModels.History;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Tests;

namespace MyGit.App.Tests;

public sealed class CommitFinderViewModelTests
{
    private readonly GitRunner _git = new();

    [Fact]
    public async Task Finds_commits_by_their_message()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "1", "Add login");
        await repository.CommitFileAsync("a.txt", "2", "Fix the menu");
        var finder = Finder(repository);

        await finder.LoadAsync();
        Assert.Equal(["Fix the menu", "Add login"], finder.Commits.Select(commit => commit.Subject));

        finder.Query = "LOGIN";
        await finder.LoadAsync();
        Assert.Equal(["Add login"], finder.Commits.Select(commit => commit.Subject));

        finder.Query = "nothing like this";
        await finder.LoadAsync();
        Assert.Equal("No commit matches.", finder.Note);
        Assert.False(finder.ShowInHistoryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Finds_a_commit_by_its_id()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "1", "First");
        var sha = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await repository.CommitFileAsync("a.txt", "2", "Second");
        var finder = Finder(repository);

        finder.Query = sha[..10];
        await finder.LoadAsync();
        finder.ShowInHistoryCommand.Execute(null);

        Assert.Equal(sha, finder.Chosen);
    }

    [Fact]
    public async Task Blame_says_who_once_per_run_of_lines()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "one\ntwo\n", "First");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "one\ntwo\nthree\n");
        var blame = new BlameViewModel(new HistoryService(_git), repository.Path, "a.txt", sha: null);

        await blame.LoadAsync();

        Assert.Equal(["Test User", "", "Not committed yet"], blame.Lines.Select(line => line.Who));
        blame.Selected = blame.Lines[2];
        Assert.False(blame.ShowInHistoryCommand.CanExecute(null)); // there's no commit to show yet
    }

    private CommitFinderViewModel Finder(TempRepository repository) =>
        new(new HistoryService(_git), new DiffService(_git), repository.Path, path: null);
}
