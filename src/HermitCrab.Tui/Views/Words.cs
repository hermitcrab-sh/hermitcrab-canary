using System.Globalization;
using Consolonia.Controls;

namespace HermitCrab.Tui.Views;

/// <summary>Text shaped to a width in cells, for the few strings a view builds before a control lays them out:
/// the startup box's lines, the Settings file path, the fix confirmation's height. Widths are measured as Consolonia
/// measures them (<see cref="ControlUtils.MeasureText"/>: 中 and 🐚 take two cells), and text is cut only between
/// text elements, never inside a surrogate pair or between a letter and its combining mark. Consolonia measures
/// against its running console, so these are for views, once the app has started; a measure taken before then
/// leaves Consolonia's measuring without a console (seen in the tests, which start the host first).</summary>
public static class Words
{
    /// <summary>How many cells <paramref name="text"/> takes.</summary>
    public static int Width(string text) => ControlUtils.MeasureText(text);

    /// <summary>Cut <paramref name="text"/> to <paramref name="width"/> cells, ending in … when cut.</summary>
    public static string Fit(string text, int width)
    {
        if (width <= 0)
        {
            return "";
        }

        if (Width(text) <= width)
        {
            return text;
        }

        var (head, _) = Take(text, width - 1);
        return head + "…";
    }

    /// <summary>Cut <paramref name="text"/> to <paramref name="width"/> cells by taking out its middle, so its start and its
    /// end both stay visible: <c>brew uninstall --cask …/homebrew/cask/ghostty</c>.</summary>
    public static string Middle(string text, int width)
    {
        if (width <= 0)
        {
            return "";
        }

        if (Width(text) <= width)
        {
            return text;
        }

        var elements = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            elements.Add(e.GetTextElement());
        }

        var tailCells = (width - 1) / 2;
        var tail = "";
        var used = 0;
        for (var i = elements.Count - 1; i >= 0 && used + Width(elements[i]) <= tailCells; i--)
        {
            tail = elements[i] + tail;
            used += Width(elements[i]);
        }

        var (head, _) = Take(text, width - 1 - used);
        return head + "…" + tail;
    }

    /// <summary>Word-wrap to <paramref name="width"/> cells; a word longer than a line is broken.</summary>
    public static IReadOnlyList<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        if (width <= 0)
        {
            return lines;
        }

        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            var used = 0;
            foreach (var word in paragraph.Split(' '))
            {
                var w = word;
                var cells = Width(w);
                while (cells > width)
                {
                    if (line.Length > 0)
                    {
                        lines.Add(line);
                        line = "";
                        used = 0;
                    }

                    var (head, rest) = Take(w, width);
                    if (head.Length == 0)
                    {
                        // One text element wider than the whole line: it goes on a line of its own.
                        (head, rest) = Take(w, Width(StringInfo.GetNextTextElement(w)));
                    }

                    lines.Add(head);
                    w = rest;
                    cells = Width(w);
                }

                if (line.Length == 0)
                {
                    line = w;
                    used = cells;
                }
                else if (used + 1 + cells <= width)
                {
                    line += " " + w;
                    used += 1 + cells;
                }
                else
                {
                    lines.Add(line);
                    line = w;
                    used = cells;
                }
            }

            lines.Add(line);
        }

        return lines;
    }

    /// <summary>The longest start of <paramref name="text"/> that fits in <paramref name="cells"/>, whole text elements
    /// only, and what's left.</summary>
    private static (string Head, string Tail) Take(string text, int cells)
    {
        var used = 0;
        var at = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var w = Width(element);
            if (used + w > cells)
            {
                break;
            }

            used += w;
            at = elements.ElementIndex + element.Length;
        }

        return (text[..at], text[at..]);
    }

    /// <summary><paramref name="path"/> with the home folder written <c>~</c>.</summary>
    public static string Home(string path) => Home(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary><paramref name="path"/> with <paramref name="home"/> written <c>~</c>: only the folder itself or what's
    /// inside it, not a sibling whose name starts the same (<c>/home/alex-backup</c>).</summary>
    public static string Home(string path, string home)
    {
        return home.Length > 0
            && (string.Equals(path, home, StringComparison.Ordinal)
                || path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            ? "~" + path[home.Length..] : path;
    }
}
