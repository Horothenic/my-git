using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace MyGit.Agents.Tests;

/// <summary>Who gets in: tokens, revoking, levels, and where the server listens.</summary>
public sealed class AccessTests
{
    private const string InitializeRequest =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""";

    [Theory]
    [InlineData(null)]
    [InlineData("mga_not-a-paired-token")]
    [InlineData("something-else")]
    public async Task Without_a_paired_token_every_request_is_refused_before_MCP(string? token)
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, fixture.Server.Address)
        {
            Content = new StringContent(InitializeRequest, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Settings > Agents", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Without_a_paired_token_no_command_runs()
    {
        await using var fixture = await AgentServerFixture.StartAsync(AgentLevel.Outward);
        using var http = new HttpClient();

        using var response = await http.PostAsync(
            $"http://127.0.0.1:{fixture.Server.Port}/v1/run", new StringContent("""{"arguments":["repos"]}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // A 401 on these tells a client to sign in with OAuth, which My Git doesn't have: it then never sends its token.
    [Theory]
    [InlineData("GET", "/.well-known/oauth-protected-resource")]
    [InlineData("GET", "/.well-known/oauth-protected-resource/mcp")]
    [InlineData("GET", "/.well-known/oauth-authorization-server")]
    [InlineData("POST", "/register")]
    public async Task OAuth_paths_are_not_found_so_clients_keep_using_their_token(string method, string path)
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(new Uri(fixture.Server.Address), path))
        {
            Content = method == "POST" ? new StringContent("{}", Encoding.UTF8, "application/json") : null,
        };

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("no OAuth", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_paired_token_gets_in()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        var client = await fixture.ConnectAsync();

        Assert.Equal("My Git", client.ServerInfo?.Name);
    }

    [Fact]
    public async Task A_revoked_token_stops_working_at_once()
    {
        await using var fixture = await AgentServerFixture.StartAsync();
        var client = await fixture.ConnectAsync();
        await client.ListToolsAsync();

        fixture.Store.Revoke(fixture.Store.Agents.Single().Id);

        await Assert.ThrowsAnyAsync<Exception>(async () => await client.ListToolsAsync());
        await Assert.ThrowsAnyAsync<Exception>(async () => await fixture.ConnectAsync());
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

        var client = await fixture.ConnectAsync();
        await client.ListToolsAsync();

        lock (seen)
        {
            Assert.NotEmpty(seen);
            Assert.All(seen, name => Assert.Equal("test agent", name));
        }
    }

    [Fact]
    public async Task It_listens_only_on_this_computer()
    {
        await using var fixture = await AgentServerFixture.StartAsync();

        Assert.StartsWith("http://127.0.0.1:", fixture.Server.Address);
        Assert.EndsWith("/mcp", fixture.Server.Address);
        Assert.NotEqual(0, fixture.Server.Port);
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
        var context = new DefaultHttpContext();
        context.Items[AgentCaller.ItemKey] = agent;
        var caller = new AgentCaller(new HttpContextAccessor { HttpContext = context });

        var exception = Record.Exception(() => caller.Require(needs));

        Assert.Equal(allowed, exception is null);
        if (!allowed)
        {
            Assert.Contains("Settings > Agents", Assert.IsType<AgentToolException>(exception).Message);
        }
    }

    [Fact]
    public void Without_a_paired_agent_on_the_request_nothing_is_allowed()
    {
        var caller = new AgentCaller(new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        Assert.Throws<AgentToolException>(() => caller.Require(AgentLevel.Read));
    }
}
