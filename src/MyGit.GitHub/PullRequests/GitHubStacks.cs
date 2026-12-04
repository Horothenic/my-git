using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MyGit.GitHub.Accounts;

namespace MyGit.GitHub.PullRequests;

/// <summary>A stack on GitHub (stacked pull requests): its number and its pull requests, bottom first.</summary>
public sealed record GitHubStack(int Number, IReadOnlyList<int> PullRequests);

/// <summary>What linking a My Git stack on GitHub comes down to.</summary>
public abstract record StackLink
{
    /// <summary>Nothing to do: already linked, or fewer than two pull requests (GitHub stacks need two).</summary>
    public sealed record Nothing : StackLink;

    /// <summary>No stack on GitHub yet: create one with these, bottom first.</summary>
    public sealed record Create(IReadOnlyList<int> PullRequests) : StackLink;

    /// <summary>The stack on GitHub ends where ours goes on: add these on its top.</summary>
    public sealed record Add(int Stack, IReadOnlyList<int> PullRequests) : StackLink;

    /// <summary>The stack on GitHub holds other pull requests than ours: leave it alone and say so.</summary>
    public sealed record Mismatch(int Stack) : StackLink;

    /// <summary>
    /// Compares our stack's pull requests (<paramref name="wanted"/>, bottom first, no gaps) with the stack GitHub
    /// has for them. GitHub's may still start with merged ones ours no longer has (after Sync stack removed their
    /// branches): what counts is that its open end runs into ours, so ours can continue it.
    /// </summary>
    public static StackLink Plan(IReadOnlyList<int> wanted, GitHubStack? existing)
    {
        if (existing is null)
        {
            return wanted.Count >= 2 ? new Create(wanted) : new Nothing();
        }

        var theirs = existing.PullRequests;
        for (var skip = 0; skip < theirs.Count; skip++)
        {
            var tail = theirs.Skip(skip).ToList();
            if (tail.Count <= wanted.Count && tail.SequenceEqual(wanted.Take(tail.Count)))
            {
                var more = wanted.Skip(tail.Count).ToList();
                return more.Count > 0 ? new Add(existing.Number, more) : new Nothing();
            }
        }

        return new Mismatch(existing.Number);
    }
}

/// <summary>GitHub's stacks REST API (/repos/{owner}/{repo}/stacks). Octokit doesn't know it yet.</summary>
public sealed class GitHubStackService(AccountManager accounts)
{
    /// <summary>The stack holding pull request <paramref name="number"/>, or null when it's in none.</summary>
    public async Task<GitHubStack?> FindAsync(GitHubRepositoryId repository, int number)
    {
        using var json = await SendAsync(HttpMethod.Get, $"repos/{repository.Owner}/{repository.Name}/stacks?pull_request={number}", body: null);
        var stacks = json.RootElement.EnumerateArray().Select(Parse).ToList();
        return stacks.FirstOrDefault();
    }

    /// <summary>Makes <paramref name="pullRequests"/> (bottom first, each based on the one before) a stack.</summary>
    public async Task<GitHubStack> CreateAsync(GitHubRepositoryId repository, IReadOnlyList<int> pullRequests)
    {
        using var json = await SendAsync(HttpMethod.Post, $"repos/{repository.Owner}/{repository.Name}/stacks", new { pull_requests = pullRequests });
        return Parse(json.RootElement);
    }

    /// <summary>Adds <paramref name="pullRequests"/> on top of stack <paramref name="stack"/> (the first based on its top).</summary>
    public async Task<GitHubStack> AddAsync(GitHubRepositoryId repository, int stack, IReadOnlyList<int> pullRequests)
    {
        using var json = await SendAsync(HttpMethod.Post, $"repos/{repository.Owner}/{repository.Name}/stacks/{stack}/add", new { pull_requests = pullRequests });
        return Parse(json.RootElement);
    }

    private static GitHubStack Parse(JsonElement stack) =>
        new(stack.GetProperty("number").GetInt32(),
            stack.TryGetProperty("pull_requests", out var pulls)
                ? pulls.EnumerateArray().Select(pull => pull.GetProperty("number").GetInt32()).ToList()
                : []);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body)
    {
        if (accounts.AccessToken is not { } token)
        {
            throw new InvalidOperationException("Sign in to GitHub first.");
        }

        using var http = new HttpClient { BaseAddress = new Uri("https://api.github.com/") };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{GitHubAppInfo.ProductName}/1.0");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new HttpRequestException("GitHub turned the sign-in down", null, HttpStatusCode.Unauthorized);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new PullRequestException($"GitHub didn't link the stack: {Message(text) ?? $"{(int)response.StatusCode} {response.ReasonPhrase}"}");
        }

        return JsonDocument.Parse(text.Length == 0 ? "{}" : text);
    }

    // GitHub's error text: "message", plus the first detail under "errors" when there is one.
    private static string? Message(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            var message = json.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
            if (json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
                && errors.EnumerateArray().FirstOrDefault() is { ValueKind: not JsonValueKind.Undefined } first)
            {
                var detail = first.ValueKind == JsonValueKind.String ? first.GetString()
                    : first.TryGetProperty("message", out var d) ? d.GetString() : null;
                return detail is null ? message : $"{message} ({detail})";
            }

            return message;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
