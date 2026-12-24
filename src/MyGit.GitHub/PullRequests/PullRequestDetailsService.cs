using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MyGit.GitHub.Accounts;

namespace MyGit.GitHub.PullRequests;

/// <summary>
/// A pull request with its checks, reviews and conversations, in one request (GitHub's GraphQL API: the REST one, which
/// Octokit uses, needs five, and doesn't say which conversations are resolved).
/// </summary>
public sealed class PullRequestDetailsService(AccountManager accounts)
{
    // Kept for the app's life, as HttpClient is meant to be used. The sign-in goes with each request: it can change.
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>Throws <see cref="PullRequestException"/> with GitHub's reason, e.g. when there's no such pull request.</summary>
    public async Task<PullRequestDetails> GetAsync(GitHubRepositoryId repository, int number, CancellationToken cancellationToken = default)
    {
        using var json = await QueryAsync(PullRequestDetails.Query, new { owner = repository.Owner, name = repository.Name, number }, cancellationToken);
        return PullRequestDetails.Parse(json.RootElement.GetProperty("data").GetProperty("repository").GetProperty("pullRequest"));
    }

    /// <summary>How the checks of each open pull request stand, by its number (the 50 most recently updated).</summary>
    public async Task<IReadOnlyDictionary<int, CheckState>> GetOpenChecksAsync(GitHubRepositoryId repository, CancellationToken cancellationToken = default)
    {
        using var json = await QueryAsync(PullRequestDetails.OpenChecksQuery, new { owner = repository.Owner, name = repository.Name }, cancellationToken);
        return json.RootElement.GetProperty("data").GetProperty("repository").GetProperty("pullRequests").GetProperty("nodes").EnumerateArray()
            .ToDictionary(
                pullRequest => pullRequest.GetProperty("number").GetInt32(),
                pullRequest => PullRequestDetails.Summarize(PullRequestDetails.ParseChecks(pullRequest)));
    }

    private async Task<JsonDocument> QueryAsync(string query, object variables, CancellationToken cancellationToken)
    {
        if (accounts.AccessToken is not { } token)
        {
            throw new InvalidOperationException("Sign in to GitHub first.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json");

        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new HttpRequestException("GitHub turned the sign-in down", null, HttpStatusCode.Unauthorized);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new PullRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}");
        }

        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

        // GraphQL says what went wrong in a normal answer, under "errors".
        if (json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var reason = errors[0].TryGetProperty("message", out var message) ? message.GetString() : null;
            json.Dispose();
            throw new PullRequestException(reason ?? "GitHub couldn't answer.");
        }

        return json;
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{GitHubAppInfo.ProductName}/1.0");
        return http;
    }
}
