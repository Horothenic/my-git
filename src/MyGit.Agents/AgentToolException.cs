using ModelContextProtocol;

namespace MyGit.Agents;

/// <summary>A tool call that can't be done; the message goes back to the agent as the tool's error.</summary>
public sealed class AgentToolException(string message) : McpException(message);
