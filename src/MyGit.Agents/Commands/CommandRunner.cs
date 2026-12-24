using System.Text.Encodings.Web;
using System.Text.Json;

namespace MyGit.Agents.Commands;

/// <summary>Runs one command line for a paired agent, and turns whatever comes out into text (or JSON) and an exit code.</summary>
public sealed class CommandRunner(IServiceProvider services, AgentCaller caller, AgentRepositories repositories)
{
    // Read by people and agents, not put in a web page: quotes and accents stay as they are.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<CommandResponse> RunAsync(PairedAgent agent, CommandRequest request, CancellationToken cancellationToken)
    {
        caller.Agent = agent;
        try
        {
            if (CommandHelp.For(request.Arguments) is { } help)
            {
                return new CommandResponse(CommandExit.Done, help);
            }

            var line = CommandLine.Parse(request.Arguments);
            if (line.Help)
            {
                return new CommandResponse(CommandExit.Done, CommandHelp.Of(line.Command));
            }

            var place = line.Command.NeedsRepository ? CommandPlace.Find(repositories, line.Repository, request.Folder) : null;
            var result = await line.Command.RunAsync(services, place?.Repository.Path, line.Values, file => place!.ToRepositoryPath(file), cancellationToken);
            return new CommandResponse(CommandExit.Done, line.Json
                ? JsonSerializer.Serialize(result is string said ? new { result = said } : result, JsonOptions)
                : CommandText.Of(result, place));
        }
        catch (CommandUsageException exception)
        {
            return new CommandResponse(CommandExit.Usage, string.Empty, exception.Message);
        }
        catch (AgentToolException exception)
        {
            return new CommandResponse(CommandExit.Failed, string.Empty, exception.Message);
        }
        catch (OperationCanceledException)
        {
            return new CommandResponse(CommandExit.Failed, string.Empty, "My Git was closed, or agent access was turned off, before it was done.");
        }
        catch (Exception exception)
        {
            return new CommandResponse(CommandExit.Failed, string.Empty, $"Something went wrong in My Git: {exception.Message}");
        }
    }
}
