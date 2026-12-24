using System.Text.Json;

namespace MyGit.Cli;

/// <summary>
/// Where My Git is and who is asking. Normally from My Git's own folder: the port in settings.json, and the token of
/// this agent in agent-tokens.json. MYGIT_ADDRESS and MYGIT_TOKEN go first, for another computer (through a tunnel).
/// </summary>
internal sealed class Connection(string dataFolder, Func<string, string?> environment)
{
    private const int DefaultPort = 47100;

    private string TokensFile => Path.Combine(dataFolder, "agent-tokens.json");

    /// <summary>"http://127.0.0.1:47100".</summary>
    public string Address => Setting("MYGIT_ADDRESS")?.TrimEnd('/') ?? $"http://127.0.0.1:{Port}";

    public string? Token => Setting("MYGIT_TOKEN") ?? Tokens.GetValueOrDefault(AgentKey);

    /// <summary>
    /// Which of the paired agents this is, so each keeps its own name and access: MYGIT_AGENT, the agent whose terminal
    /// this is, or else you.
    /// </summary>
    public string AgentKey => Setting("MYGIT_AGENT")
        ?? (Setting("CLAUDECODE") is not null ? "Claude Code" : Setting("CURSOR_AGENT") is not null ? "Cursor" : "Terminal");

    /// <summary>MYGIT_TOKEN is used whatever is saved here.</summary>
    public bool HasOwnToken => Setting("MYGIT_TOKEN") is not null;

    /// <summary>Keeps this agent's token, in a file only you can read.</summary>
    public void SaveToken(string token)
    {
        var tokens = Tokens;
        tokens[AgentKey] = token;
        Directory.CreateDirectory(dataFolder);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Written next to it and moved over it, so it's never half there.
        var written = $"{TokensFile}.{Environment.ProcessId}";
        using (var stream = new FileStream(written, options))
        {
            JsonSerializer.Serialize(stream, tokens, Messages.Default.DictionaryStringString);
        }

        File.Move(written, TokensFile, overwrite: true);
    }

    private int Port
    {
        get
        {
            try
            {
                var file = Path.Combine(dataFolder, "settings.json");
                return File.Exists(file) && JsonSerializer.Deserialize(File.ReadAllText(file), Messages.Default.PortSetting)?.AgentsPort is { } port
                    ? port
                    : DefaultPort;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                return DefaultPort;
            }
        }
    }

    private Dictionary<string, string> Tokens
    {
        get
        {
            try
            {
                return File.Exists(TokensFile)
                    ? JsonSerializer.Deserialize(File.ReadAllText(TokensFile), Messages.Default.DictionaryStringString) ?? []
                    : [];
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    private string? Setting(string name) => environment(name) is { Length: > 0 } value ? value : null;
}
