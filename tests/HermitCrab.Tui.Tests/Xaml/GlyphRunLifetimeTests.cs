using Avalonia.Controls;
using Avalonia.Media.TextFormatting;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Text already drawn stays on screen after its shaped glyphs are freed. A <c>TextBlock</c> frees its
/// shaped runs when its text changes, but the compositor keeps the old draw commands and replays them when something
/// behind the text repaints. Consolonia's <c>GlyphRunImpl</c> keeps Avalonia's pooled <c>ShapedBuffer</c> rather than
/// a copy, so a replayed run had no glyphs, which is how a fast-scrolling virtualized list drew blank frames.
/// </summary>
[TestClass]
public sealed class GlyphRunLifetimeTests
{
    [TestMethod]
    public async Task Text_survives_a_repaint_after_its_shaped_glyphs_are_freed()
    {
        Border behind = null!;
        TextBlock text = null!;
        await using var window = await XamlHost.OpenContent(() =>
        {
            behind = new Border { Background = Theme.Brush(Tokens.Bg) };
            text = new TextBlock { Text = "still here" };
            return new Panel { Children = { behind, text } };
        }, new object(), 20, 3);
        await window.WaitFor("still here");

        await XamlHost.Ui(() =>
        {
            // What setting new text does to the old text's runs, before the new text's draw is recorded.
            foreach (var run in text.TextLayout.TextLines.SelectMany(l => l.TextRuns).OfType<ShapedTextRun>())
            {
                run.ShapedBuffer.Dispose();
            }

            // Repaints the same cells; the text's retained draw commands replay, unchanged.
            behind.Background = Theme.Brush(Tokens.Surface);
        });

        var colors = await WideStatusViewTests.Colors();
        var screen = await window.WaitFor(s => s.Bg(15, 2) == colors[Tokens.Surface], "the repaint behind the text");
        screen.Find("still here").Should().NotBeNull($"the text was drawn before its glyphs were freed:\n{screen.Dump()}");
    }
}
