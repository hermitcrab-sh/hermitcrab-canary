using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Whether the GitHub CLI can create a repo here, and who it's signed in as.</summary>
/// <param name="Installed"><c>gh</c> is on this machine.</param>
/// <param name="Login">The account it's signed in to, or null when it isn't.</param>
public sealed record GitHubAccount(bool Installed, string? Login)
{
    /// <summary>The <c>gh</c> that answered, as it was started (a name on PATH or a full path); null when none did.</summary>
    public string? Gh { get; init; }

    /// <summary>The account's numeric id, for its noreply address.</summary>
    public long? Id { get; init; }

    /// <summary>The account's name, as its profile gives it; null when it has none.</summary>
    public string? Name { get; init; }

    /// <summary>The account's public email; null when it keeps its email private.</summary>
    public string? Email { get; init; }

    /// <summary>GitHub's noreply address for the account (<c>ID+login@users.noreply.github.com</c>), which links commits
    /// to it without showing an email: what to offer when <see cref="Email"/> is private.</summary>
    public string? NoreplyEmail => Login is { } login && Id is { } id ? $"{id}+{login}@users.noreply.github.com" : null;
}

/// <summary>
/// HermitCrab's GitHub, through the GitHub CLI: who's signed in, signing in, and git's credentials for github.com.
///
/// <para>Nothing here writes <c>~/.gitconfig</c>. <c>gh auth login</c> offers to set itself up as git's credential helper,
/// which is <c>gh auth setup-git</c>: <c>git config --global</c> for <c>credential.https://github.com.helper</c>. On a
/// machine whose spec repo manages <c>.gitconfig</c>, that file would then be one "here before chezmoi managed it", which
/// setup asks before replacing and which stops <c>--yes</c>. So HermitCrab's own git, chezmoi and gh get the helper
/// through their environment (<see cref="Credentials"/>), and the sign-in too, which makes gh see its helper already
/// there and skip that question and the write (cli/cli's <c>gitcredentials/helper_config.go</c>, <c>IsOurs</c>, read
/// 2026-12-26).</para>
///
/// <para>The token is never read: gh keeps it, and gives it to git itself through <c>gh auth git-credential</c>.</para>
/// </summary>
public static class GitHub
{
    /// <summary>The key gh's own setup-git writes.</summary>
    public const string HelperKey = "credential.https://github.com.helper";

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);

    // Long enough to read a code off the screen, open github.com on another device and approve it.
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(15);

    // gh asks nothing and fails instead: none of these has a terminal to ask in.
    private static readonly Dictionary<string, string> NoPrompts = new() { ["GIT_TERMINAL_PROMPT"] = "0", ["GH_PROMPT_DISABLED"] = "1" };

    /// <summary>The account <c>gh</c> is signed in to, from <c>gh api user</c>. Not signed in (or offline) when that
    /// fails; not installed when no <c>gh</c> starts.</summary>
    public static async Task<GitHubAccount> AccountAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        string? started = null;
        var run = await ToolLocator.RunAsync(transport, ToolLocator.Gh(target), exe =>
        {
            started = exe;
            return new CommandRequest(exe, ["api", "user"]) { Timeout = ApiTimeout, Environment = NoPrompts };
        }, ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            return new GitHubAccount(false, null);
        }

        return run.Ok ? Parse(run.Stdout) with { Gh = started } : new GitHubAccount(true, null) { Gh = started };
    }

    /// <summary><c>gh api user</c>'s JSON: its login, id, name and public email.</summary>
    internal static GitHubAccount Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new GitHubAccount(true, null);
            }

            return new GitHubAccount(true, Text(root, "login"))
            {
                Id = root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var n) ? n : null,
                Name = Text(root, "name"),
                Email = Text(root, "email"),
            };
        }
        catch (JsonException)
        {
            return new GitHubAccount(true, null);
        }

        static string? Text(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;
    }

    /// <summary>git's credential helper for github.com, as gh's setup-git would write it, for one command's environment:
    /// the helpers git already has for it emptied first (<c>helper =</c>), so nothing else, Git Credential Manager or the
    /// macOS keychain, asks first; then <c>gh auth git-credential</c>. Through <c>GIT_CONFIG_COUNT</c> (git 2.31 and later),
    /// which git reads after every config file, so it wins for that command only and is written nowhere.</summary>
    public static IReadOnlyDictionary<string, string> HelperEnvironment(string gh) => new Dictionary<string, string>
    {
        ["GIT_CONFIG_COUNT"] = "2",
        ["GIT_CONFIG_KEY_0"] = HelperKey,
        ["GIT_CONFIG_VALUE_0"] = "",
        ["GIT_CONFIG_KEY_1"] = HelperKey,
        ["GIT_CONFIG_VALUE_1"] = Helper(gh),
    };

    /// <summary><see cref="HelperEnvironment"/> for a signed-in <paramref name="account"/>; null when it isn't, and git
    /// keeps whatever helper it has.</summary>
    public static IReadOnlyDictionary<string, string>? Credentials(GitHubAccount account) =>
        account is { Login: not null, Gh: { } gh } ? HelperEnvironment(gh) : null;

    /// <summary>The helper's value, in gh's own form (<c>ConfigureOurs</c>): <c>!</c>, gh's path in single quotes when it
    /// has a space, <c>$</c> or backslash, then <c>auth git-credential</c>. git runs a <c>!</c> helper through its shell.</summary>
    internal static string Helper(string gh) =>
        $"!{(gh.IndexOfAny([' ', '$', '\\']) >= 0 ? $"'{gh}'" : gh)} auth git-credential";

    /// <summary><c>gh auth login</c> with the terminal, for github.com over HTTPS, through the browser: gh shows a
    /// one-time code and opens github.com/login/device. Its output is the person's to read and goes nowhere else: not
    /// collected, not logged. With <see cref="HelperEnvironment"/>, so it doesn't offer to write <c>~/.gitconfig</c>.</summary>
    public static CommandRequest SignIn(string gh) =>
        new(gh, ["auth", "login", "--hostname", "github.com", "--git-protocol", "https", "--web"])
        {
            Interactive = true,
            Timeout = SignInTimeout,
            Environment = HelperEnvironment(gh),
        };

    /// <summary>Whether <paramref name="repo"/>, as chezmoi init takes it, is fetched from github.com over HTTPS: a
    /// GitHub username or <c>user/repo</c> (chezmoi's shorthand for github.com), or an <c>https://github.com/</c> URL. An
    /// SSH URL or another host never uses this helper.</summary>
    public static bool IsHttps(string repo)
    {
        repo = repo.Trim();
        if (repo.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(repo, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);
        }

        // git@github.com:user/repo is SSH; a path or another host (gitlab.com/user, which chezmoi reads as that host's
        // user/dotfiles) isn't GitHub.
        return !repo.Contains('@') && !repo.Contains(':') && !repo.StartsWith('.') && !repo.StartsWith('/') && !repo.StartsWith('~')
            && (repo.Split('/') is { Length: 1 or 2 } parts && !parts[0].Contains('.')
                || repo.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><paramref name="extra"/> layered over <paramref name="environment"/>; either may be null.</summary>
    internal static IReadOnlyDictionary<string, string>? With(IReadOnlyDictionary<string, string>? environment, IReadOnlyDictionary<string, string>? extra)
    {
        if (extra is null)
        {
            return environment;
        }

        var merged = new Dictionary<string, string>(environment ?? new Dictionary<string, string>());
        foreach (var (key, value) in extra)
        {
            merged[key] = value;
        }

        return merged;
    }
}
