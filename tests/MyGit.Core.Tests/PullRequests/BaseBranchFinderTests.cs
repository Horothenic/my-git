using MyGit.Core.Git;
using MyGit.Core.PullRequests;

namespace MyGit.Core.Tests.PullRequests;

public sealed class BaseBranchFinderTests
{
    private readonly BaseBranchFinder _finder = new(new GitRunner());

    /// <summary>main (default) with a long history, develop a bit ahead of it, release further back.</summary>
    private static async Task<TempRepository> RepositoryAsync()
    {
        var repository = await TempRepository.CreateAsync();
        for (var i = 0; i < 5; i++)
        {
            await repository.CommitFileAsync($"main{i}.txt", "main", $"main {i}");
        }

        await repository.RunAsync("switch", "-q", "-c", "develop");
        await repository.CommitFileAsync("develop.txt", "develop", "develop work");
        await repository.RunAsync("branch", "release", "main~3");
        return repository;
    }

    private static readonly HashSet<string> OnGitHub = ["main", "develop", "release"];

    [Fact]
    public async Task SuggestsTheBranchItWasCreatedFrom_First()
    {
        using var repository = await RepositoryAsync();
        await repository.RunAsync("switch", "-q", "-c", "feature", "develop");
        await repository.CommitFileAsync("feature.txt", "feature", "feature work");

        var suggestions = await _finder.SuggestAsync(repository.Path, "feature", "main", OnGitHub);

        Assert.Equal(
            [new BaseSuggestion("develop", "you branched from it", 1), new BaseSuggestion("main", "default branch", 2)],
            suggestions);
    }

    [Fact]
    public async Task TheStackParent_ComesBeforeEverythingElse()
    {
        using var repository = await RepositoryAsync();
        await repository.RunAsync("switch", "-q", "-c", "feature", "develop");
        await repository.RunAsync("config", "branch.feature.mygit-parent", "release");

        var suggestions = await _finder.SuggestAsync(repository.Path, "feature", "main", OnGitHub);

        Assert.Equal(["release", "develop", "main"], suggestions.Select(suggestion => suggestion.Branch));
        Assert.Equal("stack parent", suggestions[0].Reason);
    }

    [Fact]
    public async Task WithoutARecord_SuggestsTheClosestBranch()
    {
        using var repository = await RepositoryAsync();
        var tip = (await repository.RunAsync("rev-parse", "develop")).StandardOutput.Trim();
        await repository.RunAsync("update-ref", "refs/heads/feature", tip); // no "Created from" note
        await repository.RunAsync("switch", "-q", "feature");
        await repository.CommitFileAsync("feature.txt", "feature", "feature work");

        var suggestions = await _finder.SuggestAsync(repository.Path, "feature", "main", OnGitHub);

        Assert.Equal(new BaseSuggestion("develop", "closest branch", 1), suggestions[0]);
        Assert.Equal("main", suggestions[^1].Branch);
    }

    [Fact]
    public async Task OnATie_TheDefaultBranchIsTheClosest()
    {
        using var repository = await RepositoryAsync();
        await repository.RunAsync("branch", "same-as-main", "main");
        var tip = (await repository.RunAsync("rev-parse", "main")).StandardOutput.Trim();
        await repository.RunAsync("update-ref", "refs/heads/feature", tip);
        await repository.RunAsync("switch", "-q", "feature");
        await repository.CommitFileAsync("feature.txt", "feature", "feature work");

        var suggestions = await _finder.SuggestAsync(repository.Path, "feature", "main", new HashSet<string> { "main", "same-as-main" });

        Assert.Equal(new BaseSuggestion("main", "closest branch", 1), suggestions[0]);
    }

    [Fact]
    public async Task ABranchGitHubDoesntHave_IsNotSuggested()
    {
        using var repository = await RepositoryAsync();
        await repository.RunAsync("switch", "-q", "-c", "local-only", "develop");
        await repository.RunAsync("switch", "-q", "-c", "feature", "local-only");

        var suggestions = await _finder.SuggestAsync(repository.Path, "feature", "main", OnGitHub);

        Assert.DoesNotContain(suggestions, suggestion => suggestion.Branch == "local-only");
    }
}
