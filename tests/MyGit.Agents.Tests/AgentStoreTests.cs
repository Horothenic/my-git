using MyGit.Core.Tests;

namespace MyGit.Agents.Tests;

public sealed class AgentStoreTests : IDisposable
{
    private readonly string _folder = TempRepository.CreateEmptyFolder();

    private string FilePath => Path.Combine(_folder, "agents.json");

    [Fact]
    public void Pairing_gives_a_token_that_finds_the_agent()
    {
        var store = new AgentStore(FilePath);

        var (agent, token) = store.Pair("  desk-pc Claude Code ", AgentLevel.Local);

        Assert.StartsWith("mga_", token);
        Assert.True(token.Length > 40);
        Assert.Equal("desk-pc Claude Code", agent.Name);
        Assert.Equal(agent, store.FindByToken(token));
        Assert.Null(store.FindByToken(token + "x"));
        Assert.Null(store.FindByToken(null));
        Assert.Null(store.FindByToken(""));
    }

    [Fact]
    public void Each_pairing_gets_its_own_token()
    {
        var store = new AgentStore(FilePath);

        var (first, firstToken) = store.Pair("one", AgentLevel.Read);
        var (second, secondToken) = store.Pair("two", AgentLevel.Read);

        Assert.NotEqual(firstToken, secondToken);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first, store.FindByToken(firstToken));
        Assert.Equal(second, store.FindByToken(secondToken));
    }

    [Fact]
    public void Only_the_tokens_hash_is_saved()
    {
        var store = new AgentStore(FilePath);

        var (agent, token) = store.Pair("agent", AgentLevel.Read);

        var saved = File.ReadAllText(FilePath);
        Assert.DoesNotContain(token, saved);
        Assert.Contains(AgentStore.Hash(token), saved);
        Assert.Equal(agent.TokenHash, AgentStore.Hash(token));
    }

    [Fact]
    public void Agents_and_their_levels_come_back_after_a_restart()
    {
        var store = new AgentStore(FilePath);
        var (agent, token) = store.Pair("agent", AgentLevel.Read);
        store.SetLevel(agent.Id, AgentLevel.Outward);
        store.Rename(agent.Id, "renamed");

        var reloaded = new AgentStore(FilePath);

        var found = reloaded.FindByToken(token);
        Assert.NotNull(found);
        Assert.Equal(AgentLevel.Outward, found.Level);
        Assert.Equal("renamed", found.Name);
    }

    [Fact]
    public void Revoking_forgets_the_agent_and_its_token()
    {
        var store = new AgentStore(FilePath);
        var (agent, token) = store.Pair("agent", AgentLevel.Read);
        var (kept, keptToken) = store.Pair("kept", AgentLevel.Read);
        var changes = 0;
        store.Changed += () => changes++;

        store.Revoke(agent.Id);

        Assert.Null(store.FindByToken(token));
        Assert.Null(new AgentStore(FilePath).FindByToken(token));
        Assert.Equal(kept, store.FindByToken(keptToken));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_damaged_file_pairs_nobody()
    {
        File.WriteAllText(FilePath, "{ not json");

        var store = new AgentStore(FilePath);

        Assert.Empty(store.Agents);
    }

    public void Dispose() => TempRepository.DeleteFolder(_folder);
}
