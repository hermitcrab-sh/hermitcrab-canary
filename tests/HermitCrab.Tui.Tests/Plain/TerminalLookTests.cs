using HermitCrab.Tui.Plain;

namespace HermitCrab.Tui.Tests.Plain;

/// <summary>How the plain terminal before the TUI is given a long line: wrapped between words at its width, or whole when
/// output isn't a terminal.</summary>
[TestClass]
public sealed class TerminalLookTests
{
    // The first run's GitHub question, as setup asks it on a machine without the GitHub CLI.
    private const string GitHubQuestion =
        "Keep your setup on GitHub? HermitCrab installs the GitHub CLI and signs you in with it, in your browser, so it can make a private "
        + "repo for your setup and clone it on your next machine. Say no to skip it: HermitCrab offers the sign-in again if a clone needs "
        + "it, and when you save your repo. [y/N]";

    [TestMethod]
    public void A_long_question_wraps_between_words_at_the_terminals_width()
    {
        var lines = TerminalLook.Fixed(110).Wrap(GitHubQuestion).Split('\n');

        lines.Should().HaveCountGreaterThan(1);
        lines.Should().OnlyContain(l => l.Length <= 109, "a column is left to spare, so no line reaches the edge");
        string.Join(' ', lines).Should().Be(GitHubQuestion, "every break is at a space, so no word is cut");
        lines.Should().Contain(l => l.Contains("offers the sign-in again", StringComparison.Ordinal),
            "at 110 columns the terminal itself broke this as \"offer / s the sign-in again\"");
    }

    [TestMethod]
    public void A_wrapped_line_keeps_its_indent_and_its_own_line_breaks()
    {
        var text = "first\n  left: " + string.Join(' ', Enumerable.Repeat("word", 12));

        TerminalLook.Fixed(30).Wrap(text).Split('\n').Should().Equal(
            "first",
            "  left: word word word word",
            "  word word word word word",
            "  word word word");
    }

    [TestMethod]
    [DataRow("  ok       git: found", "PrerequisiteLines' columns")]
    [DataRow(@"Copy C:\Program Files\My  App\app.exe  --flag ", "two spaces in a path, and one at the end")]
    public void A_line_that_fits_comes_out_exactly_as_it_went_in(string line, string because) =>
        TerminalLook.Fixed(80).Wrap(line).Should().Be(line, because);

    [TestMethod]
    public void A_wrapped_line_keeps_its_spacing_and_drops_spaces_only_at_the_breaks()
    {
        var text = @"  copy  this:   C:\Program Files\My  App   then    the rest of a sentence";

        TerminalLook.Fixed(30).Wrap(text).Split('\n').Should().Equal(
            @"  copy  this:   C:\Program",
            @"  Files\My  App   then    the",
            "  rest of a sentence");
    }

    [TestMethod]
    public void Output_that_isnt_a_terminal_is_left_whole()
    {
        var piped = TerminalLook.Detect(_ => null, outputIsTerminal: false, windows: false, utf8CodePage: false, () => 110);

        piped.IsTerminal.Should().BeFalse();
        piped.Wrap(GitHubQuestion).Should().Be(GitHubQuestion);
        TerminalLook.Detect(_ => null, outputIsTerminal: true, windows: false, utf8CodePage: false, () => 110).IsTerminal.Should().BeTrue();
    }
}
