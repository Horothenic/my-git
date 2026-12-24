using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyGit.Cli;

/// <summary>One run of mygit: sends the words to My Git, prints the answer, and returns the exit code.</summary>
/// <param name="isPerson">Someone is at the terminal: wait for the answer instead of saying how to ask again.</param>
internal sealed class CommandLineClient(Connection connection, TextReader input, TextWriter output, TextWriter error, bool isPerson = false)
{
    /// <summary>My Git is closed, agent access is off, or this agent isn't paired. My Git's own codes are 0 to 3.</summary>
    public const int NoConnection = 4;

    public async Task<int> RunAsync(IReadOnlyList<string> arguments, string folder)
    {
        if (arguments is ["--version"])
        {
            await output.WriteLineAsync($"mygit {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}");
            return 0;
        }

        if (arguments.ToArray() is ["pair", .. var rest])
        {
            return await PairAsync(rest);
        }

        if (connection.Token is not { } token)
        {
            return await FailAsync($"{connection.AgentKey} isn't paired with My Git. Ask the user with: mygit pair");
        }

        // "-" is what's piped in: a commit message or a description too long for one line.
        if (arguments.Contains("-"))
        {
            var piped = (await input.ReadToEndAsync()).TrimEnd();
            arguments = [.. arguments.Select(argument => argument == "-" ? piped : argument)];
        }

        try
        {
            using var response = await SendAsync("/v1/run", JsonSerializer.Serialize(new RunRequest(arguments, folder), Messages.Default.RunRequest), token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return await FailAsync("My Git doesn't know this token: it was revoked, or it's from another computer. Pair again with: mygit pair");
            }

            if (!response.IsSuccessStatusCode)
            {
                return await FailAsync($"My Git answered {(int)response.StatusCode}. It may be an older version than this command: update it.");
            }

            var answer = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(), Messages.Default.RunResponse)!;
            if (isPerson && answer.Waiting is { } number && !arguments.Contains("--wait"))
            {
                if (arguments is not ["wait", ..])
                {
                    await error.WriteLineAsync(answer.Error?.Split('\n')[0]);
                }

                return await RunAsync(["wait", number.ToString(CultureInfo.InvariantCulture)], folder);
            }

            await output.WriteAsync(answer.Output);
            if (!string.IsNullOrEmpty(answer.Error))
            {
                await error.WriteLineAsync(answer.Error);
            }

            return answer.ExitCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or UriFormatException)
        {
            return await FailAsync($"Can't reach My Git at {connection.Address}. Open it, and turn on agent access in its Agents window.");
        }
    }

    // Waits while the card is up in My Git. Stopping the command takes the card away.
    private async Task<int> PairAsync(string[] rest)
    {
        if (rest is not ([] or ["--name", _]))
        {
            await error.WriteLineAsync("Usage: mygit pair [--name <name>]");
            return 2;
        }

        if (connection.HasOwnToken)
        {
            await error.WriteLineAsync("This uses the token in the MYGIT_TOKEN environment variable. Take that away to pair.");
            return 1;
        }

        var name = rest is [_, var given] ? given : connection.AgentKey;
        var code = RandomNumberGenerator.GetInt32(10000).ToString("0000", CultureInfo.InvariantCulture);
        await error.WriteLineAsync($"My Git is asking whether to pair {name}. Answer there, if it shows the code {code}.");
        try
        {
            using var response = await SendAsync("/v1/pair", JsonSerializer.Serialize(new PairRequest(name, code), Messages.Default.PairRequest), token: null);
            if (!response.IsSuccessStatusCode)
            {
                await error.WriteLineAsync(await response.Content.ReadAsStringAsync());
                return 1;
            }

            var answer = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(), Messages.Default.PairResponse)!;
            if (answer.Token is not { } token)
            {
                await error.WriteLineAsync(answer.Error);
                return 1;
            }

            connection.SaveToken(token);
            await output.WriteLineAsync($"Paired as {name}. \"mygit help\" lists what it can do.");
            return 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or UriFormatException)
        {
            return await FailAsync($"Can't reach My Git at {connection.Address}. Open it, and turn on agent access in its Agents window.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string json, string? token)
    {
        // Straight to this computer: a proxy would only get to see the token. No time limit: My Git says when to stop waiting.
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, connection.Address + path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token is null)
        {
            request.Headers.Add("X-MyGit-Pair", "1");
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await http.SendAsync(request);
    }

    private async Task<int> FailAsync(string message)
    {
        await error.WriteLineAsync(message);
        return NoConnection;
    }
}
