namespace MyGit.Agents;

/// <summary>What to paste into an agent so it connects to My Git: its address and token in that agent's format.</summary>
public static class AgentConfig
{
    /// <summary>The name agents list My Git under.</summary>
    public const string ServerName = "my-git";

    /// <summary>For a terminal: adds My Git to Claude Code for every project.</summary>
    public static string ClaudeCode(string address, string token) =>
        $"claude mcp add --transport http --scope user {ServerName} {address} --header \"Authorization: Bearer {token}\"";

    /// <summary>For Cursor's mcp.json (~/.cursor/mcp.json for every project).</summary>
    public static string Cursor(string address, string token) =>
        System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    [ServerName] = new Dictionary<string, object>
                    {
                        ["url"] = address,
                        ["headers"] = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
                    },
                },
            },
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}
