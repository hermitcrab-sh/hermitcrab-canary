using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class UrlOpenerTests
{
    [TestMethod]
    public void On_a_mac_open_takes_the_url()
    {
        var request = UrlOpener.For("https://formulae.brew.sh/formula/ripgrep", TargetOs.MacOS)!;

        request.Executable.Should().Be("open");
        request.Arguments.Should().Equal("https://formulae.brew.sh/formula/ripgrep");
    }

    [TestMethod]
    public void On_linux_xdg_open_takes_the_url()
    {
        var request = UrlOpener.For("http://example.com/a?b=1&c=2", TargetOs.Linux)!;

        request.Executable.Should().Be("xdg-open");
        request.Arguments.Should().Equal("http://example.com/a?b=1&c=2");
    }

    [TestMethod]
    public void On_windows_cmd_starts_it_with_an_empty_title()
    {
        var request = UrlOpener.For("https://nodejs.org/en/download", TargetOs.Windows)!;

        request.Executable.Should().Be("cmd");
        request.Arguments.Should().Equal("/c", "start", "", "https://nodejs.org/en/download");
    }

    [TestMethod]
    public void On_windows_cmds_own_characters_are_escaped_so_an_ampersand_doesnt_end_the_command()
    {
        var request = UrlOpener.For("https://example.com/s?q=a&b=(c)&d=%20e", TargetOs.Windows)!;

        request.Arguments.Should().Equal("/c", "start", "", "https://example.com/s?q=a^&b=^(c^)^&d=^%20e");
    }

    [TestMethod]
    public void A_space_is_escaped_into_the_url_so_nothing_needs_quoting() =>
        UrlOpener.For("https://example.com/a b", TargetOs.MacOS)!.Arguments.Should().Equal("https://example.com/a%20b");

    [TestMethod]
    [DataRow("file:///etc/passwd")]
    [DataRow("javascript:alert(1)")]
    [DataRow("ms-settings:display")]
    [DataRow("/usr/bin/open")]
    [DataRow("formulae.brew.sh/formula/git")]
    [DataRow("")]
    public void Anything_but_an_http_url_is_refused(string url)
    {
        UrlOpener.For(url, TargetOs.MacOS).Should().BeNull();
        UrlOpener.For(url, TargetOs.Windows).Should().BeNull();
        UrlOpener.For(url, TargetOs.Linux).Should().BeNull();
    }
}
