using Microsoft.AspNetCore.Http;

namespace MyGit.Agents;

/// <summary>
/// Who is calling: the paired agent whose token came with this request (checked before any tool runs), or the one a
/// command is run for.
/// </summary>
public sealed class AgentCaller(IHttpContextAccessor http)
{
    internal const string ItemKey = "mygit.agent";

    private PairedAgent? _agent;

    public PairedAgent Agent
    {
        get => _agent ?? http.HttpContext?.Items[ItemKey] as PairedAgent ?? throw new AgentToolException("Not paired with My Git.");
        internal set => _agent = value;
    }

    /// <summary>Stops the call unless this agent's level allows it.</summary>
    public void Require(AgentLevel level)
    {
        if (!Agent.Allows(level))
        {
            throw new AgentToolException(
                $"\"{Agent.Name}\" can only {Describe(Agent.Level)}. To do this, change its access in My Git's Settings > Agents.");
        }
    }

    private static string Describe(AgentLevel level) => level switch
    {
        AgentLevel.Read => "read",
        AgentLevel.Local => "read and make local changes",
        _ => "do everything",
    };
}
