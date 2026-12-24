using System.Text;
using MyGit.Cli;

// Without a byte order mark, which would end up in what's piped on.
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var connection = new Connection(MyGit.Core.Platform.AppPaths.DataFolder, Environment.GetEnvironmentVariable);
return await new CommandLineClient(connection, Console.In, Console.Out, Console.Error, isPerson: !Console.IsInputRedirected && !Console.IsOutputRedirected).RunAsync(args, Environment.CurrentDirectory);
