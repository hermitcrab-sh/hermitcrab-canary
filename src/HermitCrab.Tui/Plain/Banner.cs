using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Plain;

/// <summary>
/// What the plain terminal shows first, before HermitCrab's prerequisites: a small crab beside the name, the version and
/// a welcome. Four lines; the whole look of it is here, to swap.
/// </summary>
public static class Banner
{
    private static readonly string[] Crab =
    [
        @" (\/)    (\/)",
        @"   ╲ •  • ╱",
        @"   (▁▁▁▁▁▁)",
        @"   ╱╱    ╲╲",
    ];

    private static readonly string[] AsciiCrab =
    [
        @" (\/)    (\/)",
        @"   \ o  o /",
        @"   (______)",
        @"   //    \\",
    ];

    /// <summary>The welcome for <paramref name="os"/>.</summary>
    public static string Welcome(TargetOs os) => os switch
    {
        TargetOs.MacOS => "Let's get this Mac set up.",
        TargetOs.Windows => "Let's get this PC set up.",
        _ => "Let's get this machine set up.",
    };

    /// <summary>The banner's lines, painted as <paramref name="look"/> allows. A terminal too narrow for the crab gets
    /// the words alone.</summary>
    public static IReadOnlyList<string> Lines(TerminalLook look, string version, TargetOs os)
    {
        var crab = look.Unicode ? Crab : AsciiCrab;
        var width = crab.Max(l => l.Length) + 3;
        string[] words = ["", $"{look.Paint(Tokens.Text, "HermitCrab", bold: true)} {look.Paint(Tokens.Neutral500, version)}", look.Paint(Tokens.Neutral300, Welcome(os)), ""];
        // Each line must fit with a column to spare: one that reaches the edge wraps in some terminals.
        var wordsWidth = Math.Max("HermitCrab ".Length + version.Length, Welcome(os).Length);
        if (look.Width() <= width + wordsWidth)
        {
            return [.. words.Where(w => w.Length > 0)];
        }

        return [.. crab.Select((art, i) => (look.Paint(Tokens.Brand, art.PadRight(width)) + words[i]).TrimEnd())];
    }
}
