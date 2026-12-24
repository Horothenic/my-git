using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MyGit.Agents.Commands;
using MyGit.Agents.Setup;
using MyGit.Agents.Tools;
using MyGit.Core.Branches;
using MyGit.Core.Changes;
using MyGit.Core.Commits;
using MyGit.Core.Stashes;
using MyGit.Core.Diffs;
using MyGit.Core.Git;
using MyGit.Core.History;
using MyGit.Core.Operations;
using MyGit.Core.Repositories;
using MyGit.Core.Stacks;
using MyGit.Core.Sync;

namespace MyGit.Agents;

/// <summary>
/// The MCP server agents connect to: http://127.0.0.1:{port}/mcp, only on this computer (other computers reach it
/// through an SSH tunnel or <c>tailscale serve</c>). Every request needs "Authorization: Bearer {token}" from a paired
/// agent; anything else gets 401 before MCP sees it. Idle, it's a socket waiting: no work, no timers.
/// </summary>
public sealed class AgentServer : IAsyncDisposable
{
    public const string Route = "/mcp";

    /// <summary>Where the mygit command sends what was typed (<see cref="CommandRequest"/>).</summary>
    public const string CommandRoute = "/v1/run";

    /// <summary>Where "mygit pair" asks for a token (<see cref="PairRequest"/>): the one call that doesn't need one.</summary>
    public const string PairRoute = "/v1/pair";

    /// <summary>A header a web page can't send here without asking first (and My Git never agrees).</summary>
    public const string PairHeader = "X-MyGit-Pair";

    private readonly WebApplication _app;

    private AgentServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    /// <summary>The port it listens on (the one asked for, or the one picked when 0 was asked).</summary>
    public int Port { get; private set; }

    public string Address => $"http://127.0.0.1:{Port}{Route}";

    /// <summary>A paired agent made a call (for the "connected" dot in Settings). Raised on a server thread.</summary>
    public event Action<PairedAgent>? AgentSeen;

    /// <param name="port">0 picks a free port (tests).</param>
    public static async Task<AgentServer> StartAsync(
        int port,
        IGitRunner git,
        AgentStore agents,
        AgentRepositories repositories,
        AgentActivityLog? activity = null,
        IAgentApprover? approver = null,
        IAgentGitHub? gitHub = null,
        TimeSpan? approvalTimeout = null,
        IAgentPairer? pairer = null,
        CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(git);
        builder.Services.AddSingleton(agents);
        builder.Services.AddSingleton(repositories);
        builder.Services.AddSingleton(activity ?? new AgentActivityLog());
        builder.Services.AddScoped<AgentCaller>();
        builder.Services.AddScoped<AgentChanges>();
        builder.Services.AddScoped<CommandRunner>();
        builder.Services.AddSingleton<CommandJobs>();
        builder.Services.AddSingleton(new AgentPairings(agents, pairer));
        builder.Services.AddScoped(provider => new AgentApprovals(approver, approvalTimeout));
        builder.Services.AddSingleton(gitHub ?? new NoGitHub());
        builder.Services.AddSingleton(provider => new SyncService(git));
        builder.Services.AddSingleton(provider => new RepositoryService(git));
        builder.Services.AddSingleton(provider => new ChangesService(git));
        builder.Services.AddSingleton(provider => new DiffService(git));
        builder.Services.AddSingleton(provider => new CommitService(git));
        builder.Services.AddSingleton(provider => new StashService(git));
        builder.Services.AddSingleton(provider => new HistoryService(git));
        builder.Services.AddSingleton(provider => new BranchService(git));
        builder.Services.AddSingleton(provider => new OperationService(git));
        builder.Services.AddSingleton(provider => new RebaseService(git));
        builder.Services.AddSingleton(provider => new StackService(git, new RebaseService(git)));
        builder.Services.AddSingleton(provider => new PartialChangesService(git, new ChangesService(git), new DiffService(git)));

        builder.Services
            .AddMcpServer(options => options.ServerInfo = new() { Name = "My Git", Version = (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(AgentServer).Assembly).GetName().Version?.ToString(3) ?? "0.0.0" })
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<ReadTools>()
            .WithTools<WriteTools>()
            .WithTools<OutwardTools>()
            .WithTools<StackTools>()
            .WithTools<OperationTools>();

        var app = builder.Build();
        var server = new AgentServer(app, port);

        // The token check, before MCP: no token, or one that isn't paired (or was revoked), is refused.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == PairRoute)
            {
                // From a program on this computer, not from a web page open in a browser on it.
                if (!context.Request.Headers.ContainsKey(PairHeader) || context.Request.Headers.ContainsKey("Origin") || context.Request.Host.Host is not ("127.0.0.1" or "localhost"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsync("Pair from a terminal on this computer: mygit pair");
                    return;
                }

                await next(context);
                return;
            }

            // Only these exist. Anything else, like OAuth's discovery and registration paths, is "not found", not
            // "unauthorized": a 401 there tells an MCP client to sign in with OAuth (which My Git doesn't have), and
            // it then fails with "Dynamic Client Registration rejected" instead of sending its token.
            if (!context.Request.Path.StartsWithSegments(Route) && context.Request.Path != CommandRoute)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await context.Response.WriteAsync("My Git has no OAuth: send the token from Settings > Agents as \"Authorization: Bearer <token>\" to /mcp.");
                return;
            }

            var header = context.Request.Headers.Authorization.ToString();
            var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
            if (agents.FindByToken(token) is not { } agent)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Pair this agent in My Git (Settings > Agents) and send its token as \"Authorization: Bearer <token>\".");
                return;
            }

            context.Items[AgentCaller.ItemKey] = agent;
            server.AgentSeen?.Invoke(agent);
            await next(context);
        });

        app.MapMcp(Route);
        app.MapPost(CommandRoute, (Delegate)RunCommandAsync);
        app.MapPost(PairRoute, (Delegate)PairAsync);
        await app.StartAsync(cancellationToken);

        if (port == 0 && app.Urls.FirstOrDefault() is { } url)
        {
            server.Port = new Uri(url).Port;
        }

        return server;
    }

    private static async Task<IResult> RunCommandAsync(HttpContext context, CommandRequest request, CommandJobs jobs) =>
        Results.Json(await jobs.RunAsync((PairedAgent)context.Items[AgentCaller.ItemKey]!, request, context.RequestAborted));

    private static async Task<IResult> PairAsync(HttpContext context, PairRequest request, AgentPairings pairings) =>
        Results.Json(await pairings.PairAsync(request, context.RequestAborted));

    public async ValueTask DisposeAsync()
    {
        _app.Services.GetRequiredService<CommandJobs>().Dispose(); // first: calls that wait for a card would hold it up
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
