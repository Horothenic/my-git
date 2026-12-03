using MyGit.Core.Changes;
using MyGit.Core.Git;

namespace MyGit.Core.Tests.Changes;

public sealed class ChangesServiceTests
{
    private readonly ChangesService _service = new(new GitRunner(), File.Delete);

    [Fact]
    public async Task GetStatusAsync_ListsUnstagedAndStaged()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("tracked.txt", "one", "first");
        await repository.CommitFileAsync("staged.txt", "one", "second");

        await File.WriteAllTextAsync(Path.Combine(repository.Path, "tracked.txt"), "changed");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "staged.txt"), "changed");
        await repository.RunAsync("add", "staged.txt");
        Directory.CreateDirectory(Path.Combine(repository.Path, "Assets", "Scripts"));
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "Assets", "Scripts", "new.cs"), "class A {}");

        var status = await _service.GetStatusAsync(repository.Path);

        Assert.Equal(
            [("Assets/Scripts/new.cs", ChangeKind.Untracked), ("tracked.txt", ChangeKind.Modified)],
            status.Unstaged.Select(change => (change.Path, change.Kind)));
        Assert.Equal([("staged.txt", ChangeKind.Modified)], status.Staged.Select(change => (change.Path, change.Kind)));
    }

    [Fact]
    public async Task GetStatusAsync_ShowsRenameWithOriginalPath()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("old.txt", "same content for rename detection", "first");
        await repository.RunAsync("mv", "old.txt", "new.txt");

        var status = await _service.GetStatusAsync(repository.Path);

        var rename = Assert.Single(status.Staged);
        Assert.Equal(ChangeKind.Renamed, rename.Kind);
        Assert.Equal("new.txt", rename.Path);
        Assert.Equal("old.txt", rename.OriginalPath);
    }

    [Fact]
    public async Task GetStatusAsync_HandlesSpacesAndNonAscii()
    {
        using var repository = await TempRepository.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "mi archivo ñ.txt"), "hola");

        var status = await _service.GetStatusAsync(repository.Path);

        Assert.Equal("mi archivo ñ.txt", Assert.Single(status.Unstaged).Path);
    }

    [Fact]
    public async Task StageAndUnstage_MoveFilesBetweenLists()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "one", "first");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "two");
        File.Delete(Path.Combine(repository.Path, "a.txt"));
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "b.txt"), "new");

        await _service.StageAsync(repository.Path, ["a.txt", "b.txt"]);
        var staged = await _service.GetStatusAsync(repository.Path);

        Assert.Empty(staged.Unstaged);
        Assert.Equal([("a.txt", ChangeKind.Deleted), ("b.txt", ChangeKind.Added)], staged.Staged.Select(c => (c.Path, c.Kind)));

        await _service.UnstageAsync(repository.Path, ["a.txt", "b.txt"]);
        var unstaged = await _service.GetStatusAsync(repository.Path);

        Assert.Empty(unstaged.Staged);
        Assert.Equal(2, unstaged.Unstaged.Count);
    }

    [Fact]
    public async Task UnstageAsync_WorksBeforeTheFirstCommit()
    {
        using var repository = await TempRepository.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "new");
        await _service.StageAsync(repository.Path, ["a.txt"]);

        await _service.UnstageAsync(repository.Path, ["a.txt"]);

        var status = await _service.GetStatusAsync(repository.Path);
        Assert.Empty(status.Staged);
        Assert.Equal(ChangeKind.Untracked, Assert.Single(status.Unstaged).Kind);
    }

    [Fact]
    public async Task DiscardAsync_RestoresTrackedAndRemovesUntracked()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "original", "first");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "changed");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "junk.txt"), "junk");
        var status = await _service.GetStatusAsync(repository.Path);

        await _service.DiscardAsync(repository.Path, status.Unstaged);

        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(repository.Path, "a.txt")));
        Assert.False(File.Exists(Path.Combine(repository.Path, "junk.txt")));
        Assert.Empty((await _service.GetStatusAsync(repository.Path)).Unstaged);
    }

    [Fact]
    public async Task DiscardAsync_KeepsStagedChanges()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "original", "first");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "staged");
        await repository.RunAsync("add", "a.txt");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "a.txt"), "staged plus more");
        var status = await _service.GetStatusAsync(repository.Path);

        await _service.DiscardAsync(repository.Path, status.Unstaged);

        Assert.Equal("staged", await File.ReadAllTextAsync(Path.Combine(repository.Path, "a.txt")));
        Assert.Single((await _service.GetStatusAsync(repository.Path)).Staged);
    }

    [Fact]
    public async Task StageAsync_HandlesManyFiles()
    {
        using var repository = await TempRepository.CreateAsync();
        var paths = Enumerable.Range(0, 250).Select(i => $"file{i:000}.txt").ToList();
        foreach (var path in paths)
        {
            await File.WriteAllTextAsync(Path.Combine(repository.Path, path), path);
        }

        await _service.StageAsync(repository.Path, paths);

        Assert.Equal(250, (await _service.GetStatusAsync(repository.Path)).Staged.Count);
    }

    [Fact]
    public async Task DiscardAll_LeavesACleanSlate_ButKeepsIgnoredFilesAndCommits()
    {
        using var repository = await TempRepository.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(repository.Path, ".gitignore"), "*.log\n");
        await repository.CommitFileAsync("tracked.txt", "committed", "first");
        await repository.RunAsync("add", ".gitignore");
        await repository.RunAsync("commit", "-q", "-m", "ignore logs");

        await File.WriteAllTextAsync(Path.Combine(repository.Path, "tracked.txt"), "edited");             // unstaged edit
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "staged-new.txt"), "new and staged");  // staged new file
        await repository.RunAsync("add", "staged-new.txt");
        Directory.CreateDirectory(Path.Combine(repository.Path, "folder"));
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "folder", "untracked.txt"), "new");    // untracked
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "debug.log"), "ignored");              // ignored

        await _service.DiscardAllAsync(repository.Path);

        var status = await _service.GetStatusAsync(repository.Path);
        Assert.Empty(status.Unstaged);
        Assert.Empty(status.Staged);
        Assert.Equal("committed", await File.ReadAllTextAsync(Path.Combine(repository.Path, "tracked.txt")));
        Assert.False(File.Exists(Path.Combine(repository.Path, "staged-new.txt")));
        Assert.True(File.Exists(Path.Combine(repository.Path, "debug.log")));
        Assert.False(File.Exists(Path.Combine(repository.Path, "folder", "untracked.txt")));
        Assert.Equal("2", (await repository.RunAsync("rev-list", "--count", "HEAD")).StandardOutput.Trim());
    }

    [Fact]
    public async Task Amending_ShowsTheLastCommitsFilesAsStaged_AndUnstagingTakesThemOut()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("old.txt", "old", "first");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "old.txt"), "changed in last");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "added.txt"), "added in last");
        await repository.RunAsync("add", "old.txt", "added.txt");
        await repository.RunAsync("commit", "-q", "-m", "last");
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "extra.txt"), "staged now");
        await repository.RunAsync("add", "extra.txt");

        var amendBase = await _service.GetAmendBaseAsync(repository.Path);
        var status = await _service.GetStatusAsync(repository.Path, amendBase);

        Assert.Equal(
            [("added.txt", ChangeKind.Added), ("extra.txt", ChangeKind.Added), ("old.txt", ChangeKind.Modified)],
            status.Staged.Select(change => (change.Path, change.Kind)));

        await _service.UnstageAsync(repository.Path, ["old.txt", "added.txt"], amendBase);
        var after = await _service.GetStatusAsync(repository.Path, amendBase);

        Assert.Equal(["extra.txt"], after.Staged.Select(change => change.Path));
        Assert.Contains(after.Unstaged, change => change is { Path: "old.txt", Kind: ChangeKind.Modified });
        Assert.Contains(after.Unstaged, change => change is { Path: "added.txt", Kind: ChangeKind.Untracked });
        Assert.Equal("changed in last", await File.ReadAllTextAsync(Path.Combine(repository.Path, "old.txt")));

        // The amended commit is what Staged shows: "old.txt" back as it was, "added.txt" gone, "extra.txt" in.
        await repository.RunAsync("commit", "-q", "--amend", "--no-edit");
        Assert.Equal(["extra.txt"], (await repository.RunAsync("diff", "--name-only", "HEAD~1", "HEAD")).OutputLines);
    }

    [Fact]
    public async Task GetLastCommitFiles_ListsWhatTheLastCommitChanged()
    {
        using var repository = await TempRepository.CreateAsync();
        Assert.Empty(await _service.GetLastCommitFilesAsync(repository.Path)); // no commits yet

        await repository.CommitFileAsync("a.txt", "one", "first");
        Assert.Equal([("a.txt", ChangeKind.Added)], (await _service.GetLastCommitFilesAsync(repository.Path)).Select(change => (change.Path, change.Kind)));

        await repository.CommitFileAsync("a.txt", "two", "second");
        await repository.CommitFileAsync("b.txt", "new", "third");
        Assert.Equal([("b.txt", ChangeKind.Added)], (await _service.GetLastCommitFilesAsync(repository.Path)).Select(change => (change.Path, change.Kind)));
    }

    [Fact]
    public async Task Amending_TheFirstCommit_ComparesAgainstNothing()
    {
        using var repository = await TempRepository.CreateAsync();
        await repository.CommitFileAsync("a.txt", "one", "first");

        var amendBase = await _service.GetAmendBaseAsync(repository.Path);
        var status = await _service.GetStatusAsync(repository.Path, amendBase);
        Assert.Equal([("a.txt", ChangeKind.Added)], status.Staged.Select(change => (change.Path, change.Kind)));

        await _service.UnstageAsync(repository.Path, ["a.txt"], amendBase);
        Assert.Empty((await _service.GetStatusAsync(repository.Path, amendBase)).Staged);
    }

    [Theory]
    [InlineData(-1073741819, "error: short read while indexing Assets/Scripts/A.cs", true)]  // git crashed mid-switch
    [InlineData(128, "error: short read while indexing Assets/Scripts/A.cs", true)]
    [InlineData(128, "fatal: Unable to create 'C:/repo/.git/index.lock': File exists.", true)]
    [InlineData(128, "fatal: not a git repository (or any of the parent directories): .git", false)]
    public void IsTransientFailure_TellsPassingHiccupsFromRealErrors(int exitCode, string error, bool transient)
    {
        Assert.Equal(transient, ChangesService.IsTransientFailure(new GitResult(exitCode, string.Empty, error)));
    }
}
