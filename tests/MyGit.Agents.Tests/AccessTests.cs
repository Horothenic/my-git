using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MyGit.Agents.Tests;

/// <summary>Who gets in: tokens, revoking, levels, and where the server listens.</summary>
public sealed class AccessTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("mga_not-a-paired-token")]
    [InlineData("something-else")]
    public async Task Without_a_paired_token_no_command_runs(string? token)
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Outward);

        using var response = await PostAsync(fixture, "/v1/run", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("mygit pair", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_agent_still_set_up_with_MCP_hears_what_to_do()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        using var old = await PostAsync(fixture, "/mcp", fixture.Token);
        using var other = await PostAsync(fixture, "/register", token: null);

        Assert.Equal(HttpStatusCode.Gone, old.StatusCode);
        Assert.Contains("mygit command", await old.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostAsync(AgentServerFixture fixture, string path, string? token)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, fixture.Server.Address + path)
        {
            Content = new StringContent("""{"arguments":["repos"]}""", Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await http.SendAsync(request);
    }

    [Fact]
    public async Task A_revoked_token_stops_working_at_once()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        using var before = await PostAsync(fixture, "/v1/run", fixture.Token);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        fixture.Store.Revoke(fixture.Store.Agents.Single().Id);

        using var after = await PostAsync(fixture, "/v1/run", fixture.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Each_call_tells_who_it_was_for_the_connected_dot()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        var seen = new List<string>();
        fixture.Server.AgentSeen += agent =>
        {
            lock (seen)
            {
                seen.Add(agent.Name);
            }
        };

        await fixture.RunAsync("repos");

        lock (seen)
        {
            Assert.Equal(["test agent"], seen);
        }
    }

    [Fact]
    public async Task It_listens_only_on_this_computer()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        Assert.NotEqual(0, fixture.Server.Port);
        Assert.Equal($"http://127.0.0.1:{fixture.Server.Port}", fixture.Server.Address);
    }

    [Theory]
    [InlineData(AgentLevel.Read, AgentLevel.Read, true)]
    [InlineData(AgentLevel.Read, AgentLevel.Local, false)]
    [InlineData(AgentLevel.Read, AgentLevel.Outward, false)]
    [InlineData(AgentLevel.Local, AgentLevel.Local, true)]
    [InlineData(AgentLevel.Local, AgentLevel.Outward, false)]
    [InlineData(AgentLevel.Outward, AgentLevel.Read, true)]
    [InlineData(AgentLevel.Outward, AgentLevel.Outward, true)]
    public void A_level_allows_itself_and_the_ones_below(AgentLevel has, AgentLevel needs, bool allowed)
    {
        var agent = new PairedAgent("id", "agent", has, "hash", DateTimeOffset.Now);
        var caller = new AgentCaller { Agent = agent };

        var exception = Record.Exception(() => caller.Require(needs));

        Assert.Equal(allowed, exception is null);
        if (!allowed)
        {
            Assert.Contains("Settings > Agents", Assert.IsType<AgentToolException>(exception).Message);
        }
    }

    [Fact]
    public void Without_a_paired_agent_nothing_is_allowed()
    {
        var caller = new AgentCaller();

        Assert.Throws<AgentToolException>(() => caller.Require(AgentLevel.Read));
    }
}
