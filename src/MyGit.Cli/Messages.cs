using System.Text.Json.Serialization;

namespace MyGit.Cli;

/// <summary>What was typed after "mygit", and where (My Git's side: CommandRequest).</summary>
internal sealed record RunRequest(IReadOnlyList<string> Arguments, string Folder);

/// <summary>What to print, and the exit code (My Git's side: CommandResponse).</summary>
internal sealed record RunResponse(int ExitCode, string? Output, string? Error, int? Waiting = null);

/// <summary>Asks to be paired (My Git's side: PairRequest and PairResponse).</summary>
internal sealed record PairRequest(string Name, string Code);

internal sealed record PairResponse(string? Token, string? Error);

/// <summary>The one thing it reads from My Git's settings.</summary>
internal sealed record PortSetting([property: JsonPropertyName("AgentsPort")] int? AgentsPort);

/// <summary>Written at compile time: ahead-of-time code can't look at types while it runs.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(RunRequest))]
[JsonSerializable(typeof(RunResponse))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairResponse))]
[JsonSerializable(typeof(PortSetting))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class Messages : JsonSerializerContext;
