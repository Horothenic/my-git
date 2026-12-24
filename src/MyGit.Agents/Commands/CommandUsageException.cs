namespace MyGit.Agents.Commands;

/// <summary>A command written in a way My Git doesn't understand (nothing was tried); the message says how to write it.</summary>
public sealed class CommandUsageException(string message) : Exception(message);
