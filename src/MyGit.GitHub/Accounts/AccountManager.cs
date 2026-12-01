using System.Text;
using MyGit.Core.Git;
using Octokit;

namespace MyGit.GitHub.Accounts;

/// <summary>
/// The one GitHub account My Git uses. Also feeds the token to every git command
/// (as <see cref="IGitEnvironmentProvider"/>) so clone, fetch, pull and push are authenticated.
/// </summary>
public sealed class AccountManager : IGitEnvironmentProvider
{
    private static readonly IReadOnlyDictionary<string, string> NoEnvironment = new Dictionary<string, string>();

    private readonly ITokenStore _tokenStore;
    private string? _token;
    private string? _savedLogin;

    public AccountManager(ITokenStore tokenStore)
    {
        _tokenStore = tokenStore;

        var saved = tokenStore.Read();
        _token = saved?.Token;
        _savedLogin = saved?.Login;
    }

    /// <summary>Raised after signing in or out.</summary>
    public event Action? AccountChanged;

    /// <summary>What the app says when GitHub turns down the saved sign-in.</summary>
    public const string RejectedMessage =
        "GitHub no longer accepts your sign-in (it was revoked or replaced by a newer one). " +
        "Sign in again with the account button at the top right.";

    /// <summary>
    /// True when GitHub turned the token down (401 Unauthorized): it was revoked on GitHub, the app's access was
    /// removed, or GitHub dropped it for a newer sign-in. Not for "no access to this repository" (403/404).
    /// </summary>
    public static bool IsRejection(Exception exception) => exception switch
    {
        AuthorizationException => true,
        ApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => true,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => true,
        _ => false,
    };

    /// <summary>
    /// When <paramref name="exception"/> means GitHub turned the saved token down: signs out (the token is useless
    /// now, and the account button then offers to sign in) and returns true. Otherwise returns false.
    /// </summary>
    public bool HandleRejected(Exception exception)
    {
        if (!IsRejection(exception))
        {
            return false;
        }

        if (_token is not null)
        {
            SignOut();
        }

        return true;
    }

    public GitHubAccount? Account { get; private set; }

    public bool HasToken => _token is not null;

    /// <summary>
    /// Loads the saved account at startup. If the token was revoked on GitHub, signs out.
    /// </summary>
    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        if (_token is null)
        {
            return;
        }

        try
        {
            Account = await LoadAccountAsync(_token);
        }
        catch (AuthorizationException)
        {
            // The token was revoked on GitHub (or the OAuth App was removed).
            SignOut();
            return;
        }
        catch (Exception exception) when (exception is HttpRequestException or ApiException or TaskCanceledException)
        {
            // Offline or GitHub is down: stay signed in with what we saved.
            Account = OfflineAccount(_savedLogin ?? "github");
        }

        AccountChanged?.Invoke();
    }

    /// <summary>Saves a token from <see cref="DeviceFlowSignIn"/> and loads the account.</summary>
    public async Task SignInAsync(string token, CancellationToken cancellationToken = default)
    {
        var account = await LoadAccountAsync(token);

        _tokenStore.Write(account.Login, token);
        _token = token;
        _savedLogin = account.Login;
        Account = account;
        AccountChanged?.Invoke();
    }

    public void SignOut()
    {
        _tokenStore.Delete();
        _token = null;
        _savedLogin = null;
        Account = null;
        AccountChanged?.Invoke();
    }

    /// <summary>
    /// The signed-in token, for code that talks to GitHub without Octokit (the updater reading My Git's
    /// private releases). Null when signed out. Never log or show it.
    /// </summary>
    public string? AccessToken => _token;

    /// <summary>An API client for the signed-in user, or null when signed out.</summary>
    public GitHubClient? CreateClient() => _token is null ? null : CreateClient(_token);

    public IReadOnlyDictionary<string, string> GetEnvironment() =>
        _token is null ? NoEnvironment : CreateGitEnvironment(_token);

    /// <summary>
    /// Git settings that authenticate https://github.com requests with the token.
    /// - http.extraheader sends it as a Basic auth header (the same approach as actions/checkout).
    /// - Clearing credential.helper for github.com stops other helpers (like Git Credential Manager)
    ///   from popping up their own sign-in window if the token is ever rejected.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CreateGitEnvironment(string token)
    {
        var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"x-access-token:{token}"));

        return GitConfigEnvironment.Create(
        [
            new("http.https://github.com/.extraheader", $"AUTHORIZATION: basic {basic}"),
            new("credential.https://github.com.helper", ""),
        ]);
    }

    private static GitHubAccount OfflineAccount(string login) =>
        new(login, null, $"https://github.com/{login}.png", $"https://github.com/{login}");

    private static GitHubClient CreateClient(string token) =>
        new(new ProductHeaderValue(GitHubAppInfo.ProductName)) { Credentials = new Credentials(token) };

    private static async Task<GitHubAccount> LoadAccountAsync(string token)
    {
        var user = await CreateClient(token).User.Current();
        return new GitHubAccount(user.Login, user.Name, user.AvatarUrl, user.HtmlUrl);
    }
}
