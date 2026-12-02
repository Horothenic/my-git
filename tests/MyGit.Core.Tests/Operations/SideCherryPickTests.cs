using MyGit.Core.Git;
using MyGit.Core.Operations;

namespace MyGit.Core.Tests.Operations;

public sealed class SideCherryPickTests
{
    private readonly GitRunner _git = new();

    private SideRebaseService Service => new(_git, new RebaseService(_git));

    /// <summary>main: base, then "fix" (changes shared.txt); release: base, then "release work". You're on main.</summary>
    private static async Task<(TempRepository Repository, string Fix)> RepositoryAsync()
    {
        var repository = await TempRepository.CreateAsync();
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("shared.txt", "base\n", "base");
        await repository.RunAsync("branch", "release");
        await repository.CommitFileAsync("shared.txt", "fixed\n", "fix");
        var fix = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();

        await repository.RunAsync("switch", "-q", "release");
        await repository.CommitFileAsync("release.txt", "release\n", "release work");
        await repository.RunAsync("switch", "-q", "main");
        return (repository, fix);
    }

    private static async Task<string[]> SubjectsAsync(TempRepository repository, string branch) =>
        [.. (await repository.RunAsync("log", "--format=%s", branch)).OutputLines];

    [Fact]
    public async Task PicksOntoAnotherBranch_WithoutTouchingTheCurrentOne()
    {
        var (repository, fix) = await RepositoryAsync();
        using var _ = repository;
        await File.WriteAllTextAsync(Path.Combine(repository.Path, "notes.txt"), "uncommitted\n");
        var mainTip = (await repository.RunAsync("rev-parse", "main")).StandardOutput.Trim();

        Assert.Equal(SideCherryPickOutcome.Done, await Service.CherryPickAsync(repository.Path, fix, "release"));

        Assert.Equal(["fix", "release work", "base"], await SubjectsAsync(repository, "release"));
        Assert.Equal(mainTip, (await repository.RunAsync("rev-parse", "main")).StandardOutput.Trim());
        Assert.Equal("main", (await repository.RunAsync("branch", "--show-current")).StandardOutput.Trim());
        Assert.Equal("uncommitted\n", await File.ReadAllTextAsync(Path.Combine(repository.Path, "notes.txt")));
        Assert.Null(await Service.GetPendingAsync(repository.Path));
        Assert.DoesNotContain("mygit-side", (await repository.RunAsync("worktree", "list")).StandardOutput);
    }

    [Fact]
    public async Task AConflict_StopsInTheSideFolder_AndFinishesAfterResolving()
    {
        var (repository, fix) = await RepositoryAsync();
        using var _ = repository;
        await repository.RunAsync("switch", "-q", "release");
        await repository.CommitFileAsync("shared.txt", "release's own change\n", "release changes shared");
        await repository.RunAsync("switch", "-q", "main");

        Assert.Equal(SideCherryPickOutcome.Conflict, await Service.CherryPickAsync(repository.Path, fix, "release"));

        var pending = Assert.IsType<SideRebase>(await Service.GetPendingAsync(repository.Path));
        Assert.True(pending.IsCherryPick);
        Assert.Equal(OperationKind.CherryPick, (await new OperationService(_git).GetStateAsync(pending.SidePath)).Kind);
        Assert.False((await new OperationService(_git).GetStateAsync(repository.Path)).IsActive);

        await new ConflictService(_git).UseSideAsync(pending.SidePath, "shared.txt", ConflictSide.Theirs);
        Assert.Equal(ContinueOutcome.Done, await new OperationService(_git).ContinueAsync(pending.SidePath, OperationKind.CherryPick));
        Assert.Equal(SideRebaseOutcome.Done, await Service.FinishAsync(repository.Path));

        Assert.Equal(["fix", "release changes shared", "release work", "base"], await SubjectsAsync(repository, "release"));
        Assert.Null(await Service.GetPendingAsync(repository.Path));
    }

    [Fact]
    public async Task Abort_LeavesTheBranchAsItWas()
    {
        var (repository, fix) = await RepositoryAsync();
        using var _ = repository;
        await repository.RunAsync("switch", "-q", "release");
        await repository.CommitFileAsync("shared.txt", "release's own change\n", "release changes shared");
        await repository.RunAsync("switch", "-q", "main");
        var releaseTip = (await repository.RunAsync("rev-parse", "release")).StandardOutput.Trim();
        Assert.Equal(SideCherryPickOutcome.Conflict, await Service.CherryPickAsync(repository.Path, fix, "release"));

        await Service.AbortAsync(repository.Path);

        Assert.Equal(releaseTip, (await repository.RunAsync("rev-parse", "release")).StandardOutput.Trim());
        Assert.Null(await Service.GetPendingAsync(repository.Path));
    }

    [Fact]
    public async Task AChangeTheBranchAlreadyHas_AddsNothing()
    {
        var (repository, fix) = await RepositoryAsync();
        using var _ = repository;
        Assert.Equal(SideCherryPickOutcome.Done, await Service.CherryPickAsync(repository.Path, fix, "release"));
        var releaseTip = (await repository.RunAsync("rev-parse", "release")).StandardOutput.Trim();

        Assert.Equal(SideCherryPickOutcome.AlreadyThere, await Service.CherryPickAsync(repository.Path, fix, "release"));

        Assert.Equal(releaseTip, (await repository.RunAsync("rev-parse", "release")).StandardOutput.Trim());
        Assert.Null(await Service.GetPendingAsync(repository.Path));
    }

    [Fact]
    public async Task KnowsWhichBranchesHaveTheCommit_AndWhichAreOpenElsewhere()
    {
        var (repository, fix) = await RepositoryAsync();
        using var _ = repository;
        var other = TempRepository.CreateEmptyFolder();
        Directory.Delete(other);
        await repository.RunAsync("worktree", "add", "-q", other, "release");

        try
        {
            Assert.Equal(["main"], await Service.GetBranchesContainingAsync(repository.Path, fix));
            Assert.Contains("release", await Service.GetBranchesInOtherFoldersAsync(repository.Path));
        }
        finally
        {
            await repository.RunAsync("worktree", "remove", "--force", other);
        }
    }
}
