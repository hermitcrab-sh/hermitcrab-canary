using System.Text;
using HermitCrab.Tui.Plain;

namespace HermitCrab.Tui.Tests.Plain;

/// <summary>
/// What Console.Out writes on a Windows console it couldn't switch to UTF-8: the code page's own characters as they are,
/// and a ? for the rest, never the best fit that makes ○ a tab and • a bell in code page 437.
/// </summary>
[TestClass]
public sealed class ConsoleCodePageTests
{
    private const string Marks = "✓○•✗→↵╲▁";

    [TestMethod]
    public void Best_fit_in_437_makes_control_characters()
    {
        var bestFit = CodePagesEncodingProvider.Instance.GetEncoding(437)!.GetBytes("○•✓");

        bestFit.Should().Equal(new byte[] { 0x09, 0x07, 0xFB }, "○ is a tab, • a bell and ✓ √: what this guards against");
    }

    [TestMethod]
    public void Without_best_fit_what_437_lacks_is_a_question_mark()
    {
        var encoding = ConsoleCodePage.WithoutBestFit(437);

        encoding.GetBytes(Marks).Should().Equal(Encoding.ASCII.GetBytes(new string('?', Marks.Length)));
        encoding.GetBytes("· ─ é").Should().Equal(new byte[] { 0xFA, 0x20, 0xC4, 0x20, 0x82 }, "437's own characters are kept");
    }

    [TestMethod]
    public void Without_best_fit_no_code_page_makes_a_control_character()
    {
        foreach (var codePage in new[] { 437, 850, 852, 866, 932, 936, 1252 })
        {
            ConsoleCodePage.WithoutBestFit(codePage).GetBytes(Marks + "·").Should().OnlyContain(b => b >= 0x20, $"code page {codePage}");
        }
    }

    [TestMethod]
    public void An_unknown_code_page_is_ascii()
    {
        ConsoleCodePage.WithoutBestFit(12345).GetBytes("a✓").Should().Equal((byte)'a', (byte)'?');
    }

    [TestMethod]
    public void On_any_other_os_nothing_changes()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Windows switches the code page; this is about the other OSes.");
        }

        var output = Console.Out;
        using (ConsoleCodePage.UseUtf8())
        {
            Console.Out.Should().BeSameAs(output);
        }
    }
}
