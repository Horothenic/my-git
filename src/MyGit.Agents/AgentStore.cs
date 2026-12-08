using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyGit.Agents;

/// <summary>
/// The paired agents, saved as JSON (by default agents.json next to settings.json). Thread-safe: the server reads it
/// from its own threads while Settings changes it.
/// </summary>
public sealed class AgentStore
{
    private const string TokenPrefix = "mga_";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;
    private readonly Lock _lock = new();
    private List<PairedAgent> _agents;

    public AgentStore(string filePath)
    {
        _filePath = filePath;
        _agents = Load();
    }

    public static string DefaultFilePath => Core.Platform.AppPaths.DataFile("agents.json");

    /// <summary>A paired agent, a level change, or a revoke.</summary>
    public event Action? Changed;

    public IReadOnlyList<PairedAgent> Agents
    {
        get
        {
            lock (_lock)
            {
                return [.. _agents];
            }
        }
    }

    /// <summary>Pairs a new agent. Returns its token: the only time it's available, since only its hash is saved.</summary>
    public (PairedAgent Agent, string Token) Pair(string name, AgentLevel level)
    {
        var token = TokenPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
        var agent = new PairedAgent(Guid.NewGuid().ToString("N"), name.Trim(), level, Hash(token), DateTimeOffset.Now);
        Update(agents => agents.Add(agent));
        return (agent, token);
    }

    public void SetLevel(string id, AgentLevel level) =>
        Update(agents =>
        {
            var index = agents.FindIndex(agent => agent.Id == id);
            if (index >= 0)
            {
                agents[index] = agents[index] with { Level = level };
            }
        });

    public void Rename(string id, string name) =>
        Update(agents =>
        {
            var index = agents.FindIndex(agent => agent.Id == id);
            if (index >= 0)
            {
                agents[index] = agents[index] with { Name = name.Trim() };
            }
        });

    /// <summary>The token stops working at once (the next call from that agent is refused).</summary>
    public void Revoke(string id) => Update(agents => agents.RemoveAll(agent => agent.Id == id));

    /// <summary>The agent this token belongs to, or null. Compares hashes in constant time.</summary>
    public PairedAgent? FindByToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = Encoding.ASCII.GetBytes(Hash(token));
        lock (_lock)
        {
            return _agents.FirstOrDefault(agent => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(agent.TokenHash), hash));
        }
    }

    internal static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void Update(Action<List<PairedAgent>> change)
    {
        lock (_lock)
        {
            var agents = new List<PairedAgent>(_agents);
            change(agents);
            _agents = agents;
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_agents, JsonOptions));
        }

        Changed?.Invoke();
    }

    private List<PairedAgent> Load()
    {
        try
        {
            return File.Exists(_filePath)
                ? JsonSerializer.Deserialize<List<PairedAgent>>(File.ReadAllText(_filePath), JsonOptions) ?? []
                : [];
        }
        catch (JsonException)
        {
            // A damaged file pairs nobody; agents pair again.
            return [];
        }
    }
}
