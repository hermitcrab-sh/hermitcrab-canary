using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>GitHub through gh: the account, the sign-in command and git's helper for one command. Nothing here signs
/// in or touches a token.</summary>
[TestClass]
public sealed class GitHubTests
{
    [TestMethod]
    public void The_account_is_read_from_gh_api_user()
    {
        var account = GitHub.Parse("""{"login":"octo","id":583231,"name":"The Octocat","email":"octo@github.com","bio":null}""");

        account.Should().Be(new GitHubAccount(true, "octo") { Id = 583231, Name = "The Octocat", Email = "octo@github.com" });
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("[]")]
    [DataRow("""{"message":"Bad credentials"}""")]
    public void Anything_else_is_signed_out(string json)
    {
        GitHub.Parse(json).Login.Should().BeNull();
    }

    [TestMethod]
    public void A_private_email_offers_the_noreply_address_and_without_an_id_none()
    {
        GitHub.Parse("""{"login":"octo","id":1,"email":null}""").NoreplyEmail.Should().Be("1+octo@users.noreply.github.com");
        GitHub.Parse("""{"login":"octo"}""").NoreplyEmail.Should().BeNull();
    }

    /// <summary>The value gh's own setup-git writes (cli/cli, ConfigureOurs), so gh's IsOurs recognises it.</summary>
    [TestMethod]
    [DataRow("gh", "!gh auth git-credential")]
    [DataRow("/opt/homebrew/bin/gh", "!/opt/homebrew/bin/gh auth git-credential")]
    [DataRow(@"C:\Program Files\GitHub CLI\gh.exe", @"!'C:\Program Files\GitHub CLI\gh.exe' auth git-credential")]
    public void The_helper_is_written_as_gh_writes_it(string gh, string helper)
    {
        GitHub.Helper(gh).Should().Be(helper);
    }

    [TestMethod]
    public void The_helper_empties_gits_other_helpers_first_and_only_for_that_command()
    {
        GitHub.HelperEnvironment("gh").Should().Equal(new Dictionary<string, string>
        {
            ["GIT_CONFIG_COUNT"] = "2",
            ["GIT_CONFIG_KEY_0"] = "credential.https://github.com.helper",
            ["GIT_CONFIG_VALUE_0"] = "",
            ["GIT_CONFIG_KEY_1"] = "credential.https://github.com.helper",
            ["GIT_CONFIG_VALUE_1"] = "!gh auth git-credential",
        });
    }

    [TestMethod]
    public void Credentials_only_come_from_a_signed_in_gh()
    {
        GitHub.Credentials(new GitHubAccount(true, "octo") { Gh = "gh" }).Should().NotBeNull();
        GitHub.Credentials(new GitHubAccount(true, null) { Gh = "gh" }).Should().BeNull();
        GitHub.Credentials(new GitHubAccount(false, null)).Should().BeNull();
    }

    /// <summary>gh's own sign-in with the terminal, over HTTPS in the browser. Its helper is already there through the
    /// environment, so gh skips "Authenticate Git with your GitHub credentials?" and doesn't write ~/.gitconfig.</summary>
    [TestMethod]
    public void Signing_in_is_ghs_own_browser_sign_in_with_the_terminal()
    {
        var sign = GitHub.SignIn("gh");

        sign.ToString().Should().Be("gh auth login --hostname github.com --git-protocol https --web");
        sign.Interactive.Should().BeTrue("the person reads the one-time code and presses Enter; nothing collects its output");
        sign.OnOutputLine.Should().BeNull();
        sign.Environment.Should().Equal(GitHub.HelperEnvironment("gh"));
    }

    [TestMethod]
    [DataRow("octocat", true)]
    [DataRow("octocat/dotfiles", true)]
    [DataRow("github.com/octocat/dotfiles", true)]
    [DataRow("https://github.com/octocat/dotfiles.git", true)]
    [DataRow("https://GitHub.com/octocat/dotfiles", true)]
    [DataRow("git@github.com:octocat/dotfiles.git", false)]
    [DataRow("ssh://git@github.com/octocat/dotfiles.git", false)]
    [DataRow("http://github.com/octocat/dotfiles.git", false)]
    [DataRow("https://gitlab.com/octocat/dotfiles.git", false)]
    [DataRow("gitlab.com/octocat/dotfiles", false)]
    [DataRow("gitlab.com/octocat", false)]
    [DataRow("github.com/octocat", true)]
    [DataRow("/Users/tester/dotfiles", false)]
    [DataRow("./dotfiles", false)]
    [DataRow("~/dotfiles", false)]
    [DataRow(@"C:\dotfiles", false)]
    public void Only_github_over_https_uses_the_helper(string repo, bool https)
    {
        GitHub.IsHttps(repo).Should().Be(https);
    }
}
