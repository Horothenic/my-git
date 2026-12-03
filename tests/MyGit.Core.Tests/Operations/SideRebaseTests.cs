using MyGit.Core.Git;
using MyGit.Core.Operations;

namespace MyGit.Core.Tests.Operations;

public sealed class SideRebaseTests
{
    private readonly GitRunner _git = new();

    private SideRebaseService Service => new(_git, new RebaseService(_git));

    /// <summary>main: "base", then one, two, three (each adds its own file).</summary>
    private static async Task<(TempRepository Repository, string Base)> ThreeCommitsAsync()
    {
        var repository = await TempRepository.CreateAsync();
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("base.txt", "base\n", "base");
        var @base = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        foreach (var name in new[] { "one", "two", "three" })
        {
            await repository.CommitFileAsync($"{name}.txt", $"{name}\n", name);
        }

        return (repository, @base);
    }

    private async Task<List<RebaseStep>> PlanAsync(TempRepository repository, string? upstream) =>
        (await new RebaseService(_git).GetCommitsToRebaseAsync(repository.Path, upstream))
            .Select(commit => new RebaseStep(commit, RebaseAction.Pick))
            .ToList();

    private static async Task<string[]> SubjectsAsync(TempRepository repository, string rev = "HEAD") =>
        [.. (await repository.RunAsync("log", "--format=%s", rev)).OutputLines];

    private static string FileIn(TempRepository repository, string name) => Path.Combine(repository.Path, name);

    [Fact]
    public async Task Rebase_MovesTheBranch_AndKeepsUncommittedChanges_WithoutStashing()
    {
        var (repository, @base) = await ThreeCommitsAsync();
        using var _ = repository;
        await File.WriteAllTextAsync(FileIn(repository, "base.txt"), "edited, not committed\n");
        await File.WriteAllTextAsync(FileIn(repository, "new.txt"), "untracked\n");
        var plan = await PlanAsync(repository, @base);

        // Drop "two", reword "one".
        plan[0] = plan[0] with { Action = RebaseAction.Reword, NewMessage = "one, reworded" };
        plan[1] = plan[1] with { Action = RebaseAction.Drop };

        Assert.Equal(SideRebaseOutcome.Done, await Service.RebaseAsync(repository.Path, "main", @base, plan));

        Assert.Equal(["three", "one, reworded", "base"], await SubjectsAsync(repository));
        Assert.False(File.Exists(FileIn(repository, "two.txt")));
        Assert.Equal("edited, not committed\n", await File.ReadAllTextAsync(FileIn(repository, "base.txt")));
        Assert.True(File.Exists(FileIn(repository, "new.txt")));
        Assert.Equal("main", (await repository.RunAsync("branch", "--show-current")).StandardOutput.Trim());
        Assert.Empty((await repository.RunAsync("stash", "list")).OutputLines);
        Assert.Null(await Service.GetPendingAsync(repository.Path));
        Assert.DoesNotContain("mygit-side", (await repository.RunAsync("worktree", "list")).StandardOutput);
        Assert.DoesNotContain("mygit-side", (await repository.RunAsync("branch", "--list")).StandardOutput);
    }

    [Fact]
    public async Task Rebase_OfABranchThatIsntCheckedOut_OnlyMovesTheBranch()
    {
        var (repository, @base) = await ThreeCommitsAsync();
        using var _ = repository;
        var plan = await PlanAsync(repository, @base);
        await repository.RunAsync("switch", "-q", "-c", "other", @base);
        plan[2] = plan[2] with { Action = RebaseAction.Drop };

        Assert.Equal(SideRebaseOutcome.Done, await Service.RebaseAsync(repository.Path, "main", @base, plan));

        Assert.Equal(["two", "one", "base"], await SubjectsAsync(repository, "main"));
        Assert.Equal("other", (await repository.RunAsync("branch", "--show-current")).StandardOutput.Trim());
    }

    [Fact]
    public async Task Conflict_StopsInTheSideFolder_WritingOnlyTheConflictedFile_ThenFinishes()
    {
        var repository = await TempRepository.CreateAsync();
        using var _ = repository;
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("base.txt", "base\n", "base");
        var @base = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await repository.CommitFileAsync("other.txt", "other\n", "other");
        await repository.CommitFileAsync("shared.txt", "first\n", "first");
        await repository.CommitFileAsync("shared.txt", "second\n", "second");
        var plan = await PlanAsync(repository, @base);

        // Dropping "first" makes "second" conflict (it changes a line "first" wrote).
        plan[1] = plan[1] with { Action = RebaseAction.Drop };

        Assert.Equal(SideRebaseOutcome.Conflict, await Service.RebaseAsync(repository.Path, "main", @base, plan));

        var pending = Assert.IsType<SideRebase>(await Service.GetPendingAsync(repository.Path));
        Assert.Equal("main", pending.Branch);
        var written = Directory.EnumerateFiles(pending.SidePath, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetFileName(path))
            .Where(name => name != ".git")
            .ToList();
        Assert.Equal(["shared.txt"], written);
        Assert.True((await new OperationService(_git).GetStateAsync(pending.SidePath)).IsActive);
        Assert.False((await new OperationService(_git).GetStateAsync(repository.Path)).IsActive);

        // Resolve in the side folder, continue there, then finish.
        await File.WriteAllTextAsync(Path.Combine(pending.SidePath, "shared.txt"), "second\n");
        await new ConflictService(_git).MarkResolvedAsync(pending.SidePath, "shared.txt");
        Assert.Equal(ContinueOutcome.Done, await new OperationService(_git).ContinueAsync(pending.SidePath, OperationKind.Rebase));
        Assert.Equal(SideRebaseOutcome.Done, await Service.FinishAsync(repository.Path));

        Assert.Equal(["second", "other", "base"], await SubjectsAsync(repository));
        Assert.Equal("second\n", await File.ReadAllTextAsync(FileIn(repository, "shared.txt")));
        Assert.Null(await Service.GetPendingAsync(repository.Path));
    }

    [Fact]
    public async Task Abort_LeavesTheBranchAndTheProjectFolderAlone()
    {
        var repository = await TempRepository.CreateAsync();
        using var _ = repository;
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("base.txt", "base\n", "base");
        var @base = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await repository.CommitFileAsync("shared.txt", "first\n", "first");
        await repository.CommitFileAsync("shared.txt", "second\n", "second");
        var tip = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        var plan = await PlanAsync(repository, @base);
        plan[0] = plan[0] with { Action = RebaseAction.Drop };
        Assert.Equal(SideRebaseOutcome.Conflict, await Service.RebaseAsync(repository.Path, "main", @base, plan));

        await Service.AbortAsync(repository.Path);

        Assert.Equal(tip, (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim());
        Assert.Null(await Service.GetPendingAsync(repository.Path));
        Assert.Empty((await repository.RunAsync("status", "--porcelain")).OutputLines);
    }

    [Fact]
    public async Task UncommittedChangesInTheWay_AreStashedAroundIt_AndOnlyARealClashIsLeft()
    {
        var (repository, @base) = await ThreeCommitsAsync();
        using var _ = repository;
        await File.WriteAllTextAsync(FileIn(repository, "two.txt"), "edited\n");     // "two" is dropped below: a real clash
        await File.WriteAllTextAsync(FileIn(repository, "notes.txt"), "untracked\n"); // unrelated: just comes back
        var plan = await PlanAsync(repository, @base);
        plan[1] = plan[1] with { Action = RebaseAction.Drop };

        Assert.Equal(SideRebaseOutcome.Done, await Service.RebaseAsync(repository.Path, "main", @base, plan));

        Assert.Equal(["three", "one", "base"], await SubjectsAsync(repository));
        Assert.Null(await Service.GetPendingAsync(repository.Path));
        Assert.Equal("untracked\n", await File.ReadAllTextAsync(FileIn(repository, "notes.txt")));
        Assert.Equal(["two.txt"], (await repository.RunAsync("diff", "--name-only", "--diff-filter=U")).OutputLines);
        Assert.Single((await repository.RunAsync("stash", "list")).OutputLines); // the copy
    }

    [Fact]
    public async Task APlainRebase_DropsACommitTheTargetAlreadyHas_LikeGitRebase()
    {
        var repository = await TempRepository.CreateAsync();
        using var _ = repository;
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("base.txt", "base\n", "base");
        await repository.RunAsync("switch", "-q", "-c", "feature");
        await repository.CommitFileAsync("fix.txt", "fix\n", "fix");
        var fix = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await repository.CommitFileAsync("own.txt", "own\n", "own work");

        // main got the same fix (cherry-picked) plus its own commit.
        await repository.RunAsync("switch", "-q", "main");
        await repository.RunAsync("cherry-pick", fix);
        await repository.CommitFileAsync("main.txt", "main\n", "main work");
        await repository.RunAsync("switch", "-q", "feature");

        var plan = await PlanAsync(repository, "main");
        Assert.Equal(SideRebaseOutcome.Done, await Service.RebaseAsync(repository.Path, "feature", "main", plan));

        Assert.Equal(["own work", "main work", "fix", "base"], await SubjectsAsync(repository));
    }

    [Fact]
    public async Task AFailedRebase_LeavesNoSideFolderBehind()
    {
        var (repository, _) = await ThreeCommitsAsync();
        using var _ = repository;
        var plan = await PlanAsync(repository, null);

        await Assert.ThrowsAsync<GitCommandException>(() => Service.RebaseAsync(repository.Path, "main", "not-a-commit", plan));

        Assert.Null(await Service.GetPendingAsync(repository.Path));
        Assert.DoesNotContain("mygit-side", (await repository.RunAsync("worktree", "list")).StandardOutput);
    }

    [Fact]
    public async Task BranchThatMovedMeanwhile_IsLeftAlone()
    {
        var repository = await TempRepository.CreateAsync();
        using var _ = repository;
        await repository.RunAsync("config", "core.autocrlf", "false");
        await repository.CommitFileAsync("base.txt", "base\n", "base");
        var @base = (await repository.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await repository.CommitFileAsync("shared.txt", "first\n", "first");
        await repository.CommitFileAsync("shared.txt", "second\n", "second");
        var plan = await PlanAsync(repository, @base);
        plan[0] = plan[0] with { Action = RebaseAction.Drop };
        Assert.Equal(SideRebaseOutcome.Conflict, await Service.RebaseAsync(repository.Path, "main", @base, plan));
        var pending = (await Service.GetPendingAsync(repository.Path))!;
        await new ConflictService(_git).UseSideAsync(pending.SidePath, "shared.txt", ConflictSide.Theirs);
        await new OperationService(_git).ContinueAsync(pending.SidePath, OperationKind.Rebase);

        await repository.CommitFileAsync("later.txt", "later\n", "committed elsewhere meanwhile");

        Assert.Equal(SideRebaseOutcome.BranchMoved, await Service.FinishAsync(repository.Path));
        Assert.Equal(["committed elsewhere meanwhile", "second", "first", "base"], await SubjectsAsync(repository));
        Assert.Null(await Service.GetPendingAsync(repository.Path));
    }
}
