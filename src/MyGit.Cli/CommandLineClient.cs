using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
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

        if (connection.Token is not { } token)
        {
            return await FailAsync("This isn't paired with My Git. Pair it in My Git, Settings > Agents, and put the token in the MYGIT_TOKEN environment variable.");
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
                return await FailAsync("My Git doesn't know this token: it was revoked, or it's from another computer. Pair again in My Git, Settings > Agents.");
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
            return await FailAsync($"Can't reach My Git at {connection.Address}. Open it, and turn on Settings > Agents > Agent access.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string json, string? token)
    {
        // Straight to this computer: a proxy would only get to see the token. No time limit: My Git says when to stop waiting.
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Post, connection.Address + path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token is not null)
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
