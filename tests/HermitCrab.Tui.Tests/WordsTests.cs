using HermitCrab.Tui.Tests.Xaml;
using HermitCrab.Tui.Views;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// <see cref="Words"/> measures in terminal cells, as Consolonia does (中 and 🐚 take two), and cuts only between
/// text elements: never inside a surrogate pair, never between a letter and its combining mark. Consolonia measures
/// against its running console, so each measuring call runs on the test host's UI thread (<see cref="Measured{T}"/>):
/// one made before Consolonia starts leaves its measurement without a console for the rest of the process.
/// </summary>
[TestClass]
public sealed class WordsTests
{
    [TestMethod]
    public void Widths_are_terminal_cells()
    {
        Measured(() => Words.Width("abc")).Should().Be(3);
        Measured(() => Words.Width("中")).Should().Be(2);
        Measured(() => Words.Width("🐚")).Should().Be(2);
    }

    [TestMethod]
    [DataRow("中中中", 5, "中中…")]
    [DataRow("ab中cd", 4, "ab…")]
    [DataRow("🐚🐚🐚", 4, "🐚…")]
    [DataRow("🐚🐚", 4, "🐚🐚")]
    [DataRow("ééé", 2, "é…")]
    [DataRow("plain text", 6, "plain…")]
    public void Fit_cuts_to_cells_at_text_element_boundaries(string text, int width, string expected)
    {
        var fitted = Measured(() => Words.Fit(text, width));

        fitted.Should().Be(expected);
        Measured(() => Words.Width(fitted)).Should().BeLessThanOrEqualTo(width);
    }

    [TestMethod]
    public void Wrap_breaks_by_cells_and_never_inside_a_wide_character_or_emoji()
    {
        Measured(() => Words.Wrap("中中中 abc", 4)).Should().Equal("中中", "中", "abc");
        Measured(() => Words.Wrap("🐚🐚🐚", 3)).Should().Equal("🐚", "🐚", "🐚");
        Measured(() => Words.Wrap("ab 中中 cd", 7)).Should().Equal("ab 中中", "cd");
        Measured(() => Words.Wrap("ab 中中 cd", 6)).Should().Equal("ab", "中中", "cd");
        Measured(() => Words.Wrap("one two three", 7)).Should().Equal("one two", "three");
    }

    [TestMethod]
    public void Home_shortens_the_home_folder_and_what_is_inside_it_only()
    {
        // Built with this platform's separator, which is what Home checks for (`\` on Windows).
        var home = Path.Combine("home", "alex");
        var inside = Path.Combine(home, ".config", "hermitcrab");
        Words.Home(inside, home).Should().Be(Path.Combine("~", ".config", "hermitcrab"));
        Words.Home(home, home).Should().Be("~");
        var sibling = Path.Combine("home", "alex-backup", "prefs.json");
        Words.Home(sibling, home).Should().Be(sibling, "a sibling whose name starts the same isn't inside the home folder");
        var outside = Path.Combine("etc", "hermitcrab");
        Words.Home(outside, "").Should().Be(outside);
    }

    private static T Measured<T>(Func<T> measure) => XamlHost.Ui(measure).GetAwaiter().GetResult();
}
