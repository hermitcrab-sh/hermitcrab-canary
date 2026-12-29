using System.Text;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Plain;

/// <summary>How many colours a terminal shows.</summary>
public enum ColorDepth
{
    /// <summary>None: not a terminal, NO_COLOR is set, or neither TERM nor COLORTERM says it has more than 16 colours.</summary>
    None,

    /// <summary>xterm's 256-colour palette, where TERM says the terminal has it (<c>xterm-256color</c>, Terminal.app's
    /// and iTerm's default, <c>tmux-256color</c>).</summary>
    Palette256,

    /// <summary>24-bit colour, where COLORTERM says so.</summary>
    TrueColor,
}

/// <summary>
/// What the plain terminal before the TUI can show, so the prerequisite screen draws what it can and nothing it can't.
/// </summary>
/// <param name="Live">Output is a terminal that takes escape sequences, so a block of lines can be drawn again in place;
/// otherwise each change is a new line.</param>
/// <param name="Colors">See <see cref="ColorDepth"/>.</param>
/// <param name="Unicode">It shows Unicode (a UTF-8 locale, or the UTF-8 code page in effect on Windows); otherwise ASCII
/// marks.</param>
/// <param name="Width">Its width in columns now; 80 when it can't say.</param>
public sealed record TerminalLook(bool Live, ColorDepth Colors, bool Unicode, Func<int> Width)
{
    /// <summary>Output is a terminal, so a long line is wrapped to its width (<see cref="Wrap"/>); false when it's piped
    /// or redirected, where every line is left whole for whatever reads it.</summary>
    public bool IsTerminal { get; init; } = true;

    /// <summary>A terminal of fixed <paramref name="width"/>, for a test.</summary>
    public static TerminalLook Fixed(int width, bool live = true, ColorDepth colors = ColorDepth.None, bool unicode = true) =>
        new(live, colors, unicode, () => width);

    /// <summary>This process's terminal.</summary>
    public static TerminalLook Detect() => Detect(
        Environment.GetEnvironmentVariable, outputIsTerminal: !Console.IsOutputRedirected, OperatingSystem.IsWindows(),
        utf8CodePage: Console.OutputEncoding.CodePage == 65001, ConsoleWidth);

    /// <summary>Decided from the environment: NO_COLOR (https://no-color.org: set and not empty turns colour off),
    /// TERM, COLORTERM, the locale, and on Windows whether it's Windows Terminal (WT_SESSION), whose escape sequences
    /// a plain console host may not take, and the output code page (<paramref name="utf8CodePage"/>).</summary>
    public static TerminalLook Detect(Func<string, string?> env, bool outputIsTerminal, bool windows, bool utf8CodePage, Func<int> width)
    {
        var term = env("TERM");
        var escapes = outputIsTerminal && term != "dumb" && (!windows || env("WT_SESSION") is { Length: > 0 } || term is { Length: > 0 });
        // Windows Terminal has 24-bit colour and sets no TERM.
        var colors = !escapes || env("NO_COLOR") is { Length: > 0 } ? ColorDepth.None
            : env("COLORTERM") is "truecolor" or "24bit" || (windows && env("WT_SESSION") is { Length: > 0 }) ? ColorDepth.TrueColor
            : term is not null && term.Contains("256color", StringComparison.Ordinal) ? ColorDepth.Palette256
            : ColorDepth.None;
        // The first of these that's set decides, as it does for the C library.
        var locale = new[] { env("LC_ALL"), env("LC_CTYPE"), env("LANG") }.FirstOrDefault(v => v is { Length: > 0 }) ?? "";
        // On Windows, the code page in effect, which ConsoleCodePage makes UTF-8 where it can: Windows Terminal draws
        // Unicode, but on the OEM code page the marks never reach it (best fit makes ○ a tab).
        var unicode = windows ? utf8CodePage
            : locale.Contains("UTF-8", StringComparison.OrdinalIgnoreCase) || locale.Contains("utf8", StringComparison.OrdinalIgnoreCase);
        return new(escapes, colors, unicode, () => outputIsTerminal && width() is > 0 and var w ? w : 80) { IsTerminal = outputIsTerminal };
    }

    /// <summary><paramref name="text"/> as this terminal should be given it: each of its lines wrapped between words to
    /// fit <see cref="Width"/> with a column to spare, a line's indent kept on the lines it wraps onto. The terminal
    /// would otherwise break a long line at its edge, in the middle of a word. A line that fits is left exactly as it
    /// is, and so is everything when output isn't a terminal. Not for a line someone may copy, such as a command: a
    /// break would make it two.</summary>
    public string Wrap(string text)
    {
        if (!IsTerminal)
        {
            return text;
        }

        var room = Width() - 1;
        return string.Join('\n', text.Split('\n').Select(line =>
        {
            if (line.Length <= room)
            {
                return line;
            }

            var indent = new string(' ', line.Length - line.TrimStart(' ').Length);
            return string.Join('\n', Words(line, room - indent.Length).Select(l => indent + l));
        }));
    }

    /// <summary><paramref name="text"/>'s words in lines of up to <paramref name="width"/> characters (at least 20); a
    /// word longer than that has a line to itself, whole. The spaces between two words on the same line are kept as they
    /// were; only those at a break, and at either end, are dropped.</summary>
    internal static IEnumerable<string> Words(string text, int width)
    {
        width = Math.Max(20, width);
        var line = new StringBuilder();
        for (var at = 0; at < text.Length;)
        {
            var gapStart = at;
            while (at < text.Length && text[at] == ' ')
            {
                at++;
            }

            var wordStart = at;
            while (at < text.Length && text[at] != ' ')
            {
                at++;
            }

            if (at == wordStart)
            {
                break;
            }

            var gap = wordStart - gapStart;
            if (line.Length > 0 && line.Length + gap + (at - wordStart) > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            var from = line.Length > 0 ? gapStart : wordStart;
            line.Append(text, from, at - from);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }

    /// <summary><paramref name="text"/> in <paramref name="token"/>'s colour, when there's colour.
    /// <para>The plain terminal doesn't paint its background, so the theme's text roles (<see cref="Tokens.Text"/> and the
    /// neutrals), near-white for Nocturne's dark background, would all but vanish on a light one (Terminal.app's default).
    /// They keep the terminal's own foreground instead, the dimmer neutrals drawn dim; only the marks, the state words
    /// and the crab take their token's colour, which reads on either.</para></summary>
    public string Paint(string token, string text, bool bold = false)
    {
        if (Colors == ColorDepth.None || text.Length == 0)
        {
            return text;
        }

        string? style = token switch
        {
            Tokens.Neutral500 or Tokens.Neutral600 or Tokens.Neutral700 or Tokens.Neutral800 or Tokens.Neutral900 => "2",
            Tokens.Text or Tokens.Neutral100 or Tokens.Neutral200 or Tokens.Neutral300 or Tokens.Neutral400 => null,
            _ when ThemeColors.Of(token) is var (r, g, b) => Colors == ColorDepth.TrueColor ? $"38;2;{r};{g};{b}" : $"38;5;{Palette(r, g, b)}",
            _ => null,
        };
        var codes = string.Join(';', new[] { bold ? "1" : null, style }.Where(c => c is not null));
        return codes.Length == 0 ? text : $"\e[{codes}m{text}\e[0m";
    }

    // The nearest of xterm's 256 colours: the 6x6x6 cube or the grey ramp, whichever is closer.
    internal static int Palette(byte r, byte g, byte b)
    {
        static int Level(byte c) => c < 48 ? 0 : c < 115 ? 1 : (c - 35) / 40;
        int[] steps = [0, 95, 135, 175, 215, 255];
        var (cr, cg, cb) = (Level(r), Level(g), Level(b));
        var cube = 16 + 36 * cr + 6 * cg + cb;
        var mean = (r + g + b) / 3;
        var grey = Math.Clamp(mean > 238 ? 23 : (mean - 3) / 10, 0, 23);
        var greyValue = 8 + 10 * grey;
        static int Distance(int r1, int g1, int b1, int r2, int g2, int b2) => (r1 - r2) * (r1 - r2) + (g1 - g2) * (g1 - g2) + (b1 - b2) * (b1 - b2);
        return Distance(r, g, b, steps[cr], steps[cg], steps[cb]) <= Distance(r, g, b, greyValue, greyValue, greyValue) ? cube : 232 + grey;
    }

    private static int ConsoleWidth()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
