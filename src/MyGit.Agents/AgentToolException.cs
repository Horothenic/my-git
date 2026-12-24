namespace MyGit.Agents;

/// <summary>A command that can't be done; the message goes back to the agent.</summary>
public sealed class AgentToolException(string message) : Exception(message);
