using MyGit.GitHub.Accounts;
using Octokit;

namespace MyGit.GitHub.PullRequests;

public enum PullRequestState
{
    Open,
    Draft,
    Merged,
    Closed,
}

/// <summary>A pull request, as the toolbar and branch list show it.</summary>
public sealed record PullRequestInfo(
    int Number,
    string Title,
    PullRequestState State,
    string Url,
    string HeadBranch,
    string BaseBranch,
    DateTimeOffset UpdatedAt,
    string? HeadSha = null)
{
    public bool IsActive => State is PullRequestState.Open or PullRequestState.Draft;

    /// <summary>How its checks (CI) stand; <see cref="CheckState.None"/> until GitHub was asked, and once it's merged or closed.</summary>
    public CheckState Checks { get; init; }

    public bool HasPassedChecks => Checks == CheckState.Passed;

    public bool HasFailedChecks => Checks == CheckState.Failed;

    public bool HasPendingChecks => Checks == CheckState.Pending;

    /// <summary>e.g. "checks passed"; empty when there's nothing to say.</summary>
    public string ChecksText => Checks switch
    {
        CheckState.Passed => "checks passed",
        CheckState.Failed => "checks failed",
        CheckState.Pending => "checks running",
        _ => string.Empty,
    };

    /// <summary>e.g. "#12 open", "#9 merged".</summary>
    public string Badge => $"#{Number} {State.ToString().ToLowerInvariant()}";
}

/// <summary>A GitHub repository by owner and name, e.g. Horothenic/my-git.</summary>
public sealed record GitHubRepositoryId(string Owner, string Name)
{
    /// <summary>From a normalized remote like "github.com/owner/repo" (see RepositoryService.NormalizeRemoteUrl); null for other hosts.</summary>
    public static GitHubRepositoryId? FromNormalizedRemote(string? remote)
    {
        var parts = remote?.Split('/');
        return parts is ["github.com", { Length: > 0 } owner, { Length: > 0 } name] ? new GitHubRepositoryId(owner, name) : null;
    }

    public override string ToString() => $"{Owner}/{Name}";
}

/// <summary>The repository's default branch and its branches (for the PR's base).</summary>
public sealed record RepositoryBranches(string DefaultBranch, IReadOnlyList<string> Branches);

/// <summary>GitHub refused to create the pull request; <see cref="Exception.Message"/> says why, in GitHub's words.</summary>
public sealed class PullRequestException(string message) : Exception(message);

/// <summary>Someone (or a team) who can be asked to review.</summary>
/// <param name="Login">A user's login, or a team's slug.</param>
/// <param name="Name">Their display name, when GitHub gives one.</param>
public sealed record ReviewerCandidate(string Login, string? Name, bool IsTeam);

/// <summary>
/// Pull requests on GitHub for the signed-in account: finding a branch's PR, and creating one.
/// </summary>
public sealed class PullRequestService
{
    private readonly AccountManager _accounts;

    public PullRequestService(AccountManager accounts)
    {
        _accounts = accounts;
    }

    public bool IsSignedIn => _accounts.HasToken;

    /// <summary>See <see cref="AccountManager.HandleRejected"/>: signs out when GitHub turned the token down.</summary>
    public bool HandleRejected(Exception exception) => _accounts.HandleRejected(exception);

    /// <summary>The 100 most recently updated pull requests opened from branches of this repository (not forks).</summary>
    public async Task<IReadOnlyList<PullRequestInfo>> ListAsync(GitHubRepositoryId repository)
    {
        var client = Client();
        var request = new PullRequestRequest
        {
            State = ItemStateFilter.All,
            SortProperty = PullRequestSort.Updated,
            SortDirection = SortDirection.Descending,
        };

        var pullRequests = await client.PullRequest.GetAllForRepository(
            repository.Owner, repository.Name, request, new ApiOptions { PageSize = 100, PageCount = 1, StartPage = 1 });

        return pullRequests
            .Where(pullRequest => string.Equals(pullRequest.Head.Repository?.FullName, repository.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(ToInfo)
            .ToList();
    }

    /// <summary>
    /// Each branch's pull request: the open (or draft) one if there is one, else the most recently updated.
    /// </summary>
    public static IReadOnlyDictionary<string, PullRequestInfo> ByBranch(IEnumerable<PullRequestInfo> pullRequests) =>
        pullRequests
            .GroupBy(pullRequest => pullRequest.HeadBranch, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(pullRequest => pullRequest.IsActive).ThenByDescending(pullRequest => pullRequest.UpdatedAt).First(),
                StringComparer.Ordinal);

    public async Task<RepositoryBranches> GetBranchesAsync(GitHubRepositoryId repository)
    {
        var client = Client();
        var details = await client.Repository.Get(repository.Owner, repository.Name);
        var branches = await client.Repository.Branch.GetAll(repository.Owner, repository.Name, new ApiOptions { PageSize = 100, PageCount = 1, StartPage = 1 });

        return new RepositoryBranches(details.DefaultBranch, branches.Select(branch => branch.Name).Order(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Creates the pull request. Throws <see cref="PullRequestException"/> with GitHub's reason when refused.</summary>
    public async Task<PullRequestInfo> CreateAsync(GitHubRepositoryId repository, string head, string @base, string title, string body, bool draft)
    {
        var client = Client();
        try
        {
            var created = await client.PullRequest.Create(repository.Owner, repository.Name, new NewPullRequest(title, head, @base) { Body = body, Draft = draft });
            return ToInfo(created);
        }
        catch (ApiValidationException exception)
        {
            var reason = exception.ApiError?.Errors?.FirstOrDefault(error => !string.IsNullOrWhiteSpace(error.Message))?.Message
                         ?? exception.ApiError?.Message
                         ?? exception.Message;
            throw new PullRequestException(reason);
        }
    }

    /// <summary>The signed-in login, e.g. "Horothenic" (for "Assign to me"), or null.</summary>
    public string? CurrentLogin => _accounts.Account?.Login;

    /// <summary>
    /// Who can review: the people who can be assigned in the repository (GitHub's own picker list, you left out), then
    /// the repository's teams when GitHub lets this sign-in see them.
    /// </summary>
    public async Task<IReadOnlyList<ReviewerCandidate>> GetReviewerCandidatesAsync(GitHubRepositoryId repository)
    {
        var client = Client();

        // With their names ("Sam" finds Esildor): the REST list only has logins, GraphQL has both.
        var named = await AssignableUsersWithNamesAsync(repository);
        var people = named ?? (await client.Issue.Assignee.GetAllForRepository(repository.Owner, repository.Name, new ApiOptions { PageSize = 100, PageCount = 10 }))
            .Select(user => (user.Login, (string?)user.Name))
            .ToList();
        var candidates = people
            .Where(user => !string.Equals(user.Login, CurrentLogin, StringComparison.OrdinalIgnoreCase))
            .Select(user => new ReviewerCandidate(user.Login, string.IsNullOrWhiteSpace(user.Name) ? null : user.Name, IsTeam: false))
            .ToList();

        try
        {
            var teams = await client.Repository.GetAllTeams(repository.Owner, repository.Name);
            candidates.AddRange(teams.Select(team => new ReviewerCandidate(team.Slug, team.Name, IsTeam: true)));
        }
        catch (ApiException)
        {
            // No access to the teams (a personal repository, or the sign-in can't read the organization): people only.
        }

        return candidates;
    }

    // GitHub's GraphQL API: the same people (assignableUsers) with their display names. Null when it can't be asked.
    private async Task<List<(string Login, string? Name)>?> AssignableUsersWithNamesAsync(GitHubRepositoryId repository)
    {
        if (_accounts.AccessToken is not { } token)
        {
            return null;
        }

        const string Query = "query($owner:String!,$name:String!,$after:String){repository(owner:$owner,name:$name){assignableUsers(first:100,after:$after){nodes{login name} pageInfo{hasNextPage endCursor}}}}";
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{GitHubAppInfo.ProductName}/1.0");
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        var people = new List<(string Login, string? Name)>();
        string? after = null;
        for (var page = 0; page < 20; page++)
        {
            var body = System.Text.Json.JsonSerializer.Serialize(new { query = Query, variables = new { owner = repository.Owner, name = repository.Name, after } });
            using var response = await http.PostAsync("https://api.github.com/graphql", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
            {
                // A rejected sign-in is said like everywhere else ("sign in again"); anything else falls back to logins only.
                return response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? throw new HttpRequestException("GitHub turned the sign-in down", null, System.Net.HttpStatusCode.Unauthorized)
                    : null;
            }

            using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!json.RootElement.TryGetProperty("data", out var data) || data.GetProperty("repository").ValueKind == System.Text.Json.JsonValueKind.Null)
            {
                return null;
            }

            var users = data.GetProperty("repository").GetProperty("assignableUsers");
            foreach (var node in users.GetProperty("nodes").EnumerateArray())
            {
                people.Add((node.GetProperty("login").GetString()!, node.TryGetProperty("name", out var name) ? name.GetString() : null));
            }

            var info = users.GetProperty("pageInfo");
            if (!info.GetProperty("hasNextPage").GetBoolean())
            {
                return people;
            }

            after = info.GetProperty("endCursor").GetString();
        }

        return people;
    }

    /// <summary>
    /// After creating: assigns <paramref name="assignees"/> and asks <paramref name="reviewers"/> for a review.
    /// Returns what couldn't be done ("ana-dev: not a collaborator"); the PR exists either way.
    /// </summary>
    public async Task<IReadOnlyList<string>> AssignAndRequestReviewsAsync(
        GitHubRepositoryId repository,
        int number,
        IReadOnlyList<string> assignees,
        IReadOnlyList<ReviewerCandidate> reviewers)
    {
        var client = Client();
        var problems = new List<string>();

        if (assignees.Count > 0)
        {
            try
            {
                await client.Issue.Assignee.AddAssignees(repository.Owner, repository.Name, number, new AssigneesUpdate(assignees.ToList()));
            }
            catch (ApiException exception)
            {
                problems.Add($"assigning {string.Join(", ", assignees)}: {exception.Message}");
            }
        }

        if (reviewers.Count > 0)
        {
            var people = reviewers.Where(reviewer => !reviewer.IsTeam).Select(reviewer => reviewer.Login).ToList();
            var teams = reviewers.Where(reviewer => reviewer.IsTeam).Select(reviewer => reviewer.Login).ToList();
            try
            {
                await client.PullRequest.ReviewRequest.Create(repository.Owner, repository.Name, number, new PullRequestReviewRequest(people, teams));
            }
            catch (ApiException exception)
            {
                var reason = exception is ApiValidationException validation
                    ? validation.ApiError?.Errors?.FirstOrDefault(error => !string.IsNullOrWhiteSpace(error.Message))?.Message ?? validation.ApiError?.Message ?? exception.Message
                    : exception.Message;
                problems.Add($"requesting reviews from {string.Join(", ", reviewers.Select(reviewer => reviewer.Login))}: {reason}");
            }
        }

        return problems;
    }

    /// <summary>The pull request's description (null when empty).</summary>
    public async Task<string?> GetBodyAsync(GitHubRepositoryId repository, int number) =>
        (await Client().PullRequest.Get(repository.Owner, repository.Name, number)).Body;

    /// <summary>Points the pull request at another base branch (after the one below it in a stack was merged).</summary>
    public Task UpdateBaseAsync(GitHubRepositoryId repository, int number, string @base) =>
        Client().PullRequest.Update(repository.Owner, repository.Name, number, new PullRequestUpdate { Base = @base });

    /// <summary>
    /// Merges the pull request ("merge", "squash" or "rebase"). Throws <see cref="PullRequestException"/> with GitHub's
    /// reason when it can't be merged (conflicts, required checks or reviews).
    /// </summary>
    /// <param name="expectedHead">Only merge while this is the head's last commit (null: whatever is there).</param>
    public async Task MergeAsync(GitHubRepositoryId repository, int number, string method, string? expectedHead = null)
    {
        var mergeMethod = method switch
        {
            "squash" => PullRequestMergeMethod.Squash,
            "rebase" => PullRequestMergeMethod.Rebase,
            _ => PullRequestMergeMethod.Merge,
        };

        try
        {
            var result = await Client().PullRequest.Merge(repository.Owner, repository.Name, number, new MergePullRequest { MergeMethod = mergeMethod, Sha = expectedHead });
            if (!result.Merged)
            {
                throw new PullRequestException(result.Message);
            }
        }
        catch (ApiException exception) when (exception is not AuthorizationException)
        {
            throw new PullRequestException(exception.ApiError?.Message ?? exception.Message);
        }
    }

    public Task UpdateBodyAsync(GitHubRepositoryId repository, int number, string body) =>
        Client().PullRequest.Update(repository.Owner, repository.Name, number, new PullRequestUpdate { Body = body });

    private GitHubClient Client() => _accounts.CreateClient() ?? throw new InvalidOperationException("Sign in to GitHub first.");

    private static PullRequestInfo ToInfo(PullRequest pullRequest)
    {
        var state = pullRequest.Merged ? PullRequestState.Merged
            : pullRequest.State.Value == ItemState.Closed ? PullRequestState.Closed
            : pullRequest.Draft ? PullRequestState.Draft
            : PullRequestState.Open;

        return new PullRequestInfo(
            pullRequest.Number,
            pullRequest.Title,
            state,
            pullRequest.HtmlUrl,
            pullRequest.Head.Ref,
            pullRequest.Base.Ref,
            pullRequest.UpdatedAt,
            pullRequest.Head.Sha);
    }
}
