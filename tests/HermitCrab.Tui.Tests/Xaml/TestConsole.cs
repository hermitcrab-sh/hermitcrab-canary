using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using Consolonia.Core.Dummy;
using Consolonia.Core.Infrastructure;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// A Consolonia console with no terminal behind it: Consolonia lays out and renders into it exactly as it would a
/// real one, and it keeps each finished frame (<see cref="Screen"/>) so a test can read the cells back — text and
/// colours. Keys pressed here go through Consolonia's own input path to the window, as a terminal's would.
/// </summary>
internal sealed class TestConsole(ushort width, ushort height) : ConsoleBase(new DummyConsoleOutput(width, height))
{
    private readonly Lock _gate = new();
    private Screen? _screen;
    private ulong _timestamp;

    /// <summary>The last frame Consolonia finished, or null before the first.</summary>
    public Screen? Latest
    {
        get
        {
            lock (_gate)
            {
                return _screen;
            }
        }
    }

    /// <summary>Forget the last frame, so a new window's first frame isn't confused with the last one's.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _screen = null;
        }
    }

    public override void StartInputLoop()
    {
    }

    /// <summary>Consolonia ends each frame here with every cell as the terminal should now show it.</summary>
    public override void EndUpdate(PixelBuffer screen)
    {
        base.EndUpdate(screen);
        var grab = Screen.From(screen);
        lock (_gate)
        {
            _screen = grab;
        }
    }

    /// <summary>Resize as a terminal would. Consolonia's <c>Size</c> raises its resize event, and only when the size
    /// changes: each one swaps in a blank buffer that only dirty regions repaint, so one more, or one for the same
    /// size, would leave later frames partly blank (docs/consolonia-findings.md, finding 5).</summary>
    public void Resize(ushort columns, ushort rows) => Size = new PixelBufferSize(columns, rows);

    /// <summary>Press and release a key. Call on the UI thread.</summary>
    public void Press(Key key, char character = '\0', RawInputModifiers modifiers = RawInputModifiers.None)
    {
        RaiseKeyPress(key, character, modifiers, true, ++_timestamp);
        RaiseKeyPress(key, character, modifiers, false, ++_timestamp);
    }

    /// <summary>Paste text: one text input with no keys behind it, as Consolonia raises a paste. Call on the UI thread.</summary>
    public void Paste(string text) => RaiseTextInput(text, ++_timestamp);

    /// <summary>Click the left button at a cell, as a terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Click(int x, int y)
    {
        RaiseMouseEvent(RawPointerEventType.LeftButtonDown, new Point(x, y), null, RawInputModifiers.LeftMouseButton);
        RaiseMouseEvent(RawPointerEventType.LeftButtonUp, new Point(x, y), null, RawInputModifiers.None);
    }

    /// <summary>Turn the mouse wheel over a cell: <paramref name="notches"/> up (positive) or down (negative), as a
    /// terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Wheel(int x, int y, int notches) =>
        RaiseMouseEvent(RawPointerEventType.Wheel, new Point(x, y), new Vector(0, notches), RawInputModifiers.None);

    /// <summary>Type a printable character, as a terminal sends it.</summary>
    public void Type(char c) => Press(c is >= 'a' and <= 'z' ? Key.A + (c - 'a') : c is >= 'A' and <= 'Z' ? Key.A + (c - 'A') : Key.None, c,
        char.IsUpper(c) ? RawInputModifiers.Shift : RawInputModifiers.None);
}

/// <summary>
/// One rendered frame: each cell's text (its glyph, combining marks and all), foreground and background colour, all
/// indexed by terminal cell. <see cref="Row"/> is one character per cell, for reading a column: a glyph two cells
/// wide whose text is one character (中) is followed by <see cref="Continuation"/>, one that is a surrogate pair
/// (🐚) takes its two characters, and a letter with a combining mark (e + U+0301) is its letter. <see cref="Find"/>,
/// <see cref="Rows"/> and <see cref="Dump"/> read every cell's whole glyph, as the terminal shows it, and
/// <see cref="Find"/> still answers in cell columns.
/// </summary>
internal sealed class Screen
{
    /// <summary>Stands in a row for the second cell of a wide glyph whose text is one character.</summary>
    public const char Continuation = '\uFFFF';

    private readonly string[] _cells;
    private readonly string[][] _glyphs;
    private readonly Color[][] _fg;
    private readonly Color[][] _bg;

    private Screen(string[] cells, string[][] glyphs, Color[][] fg, Color[][] bg)
    {
        _cells = cells;
        _glyphs = glyphs;
        _fg = fg;
        _bg = bg;
    }

    public int Height => _cells.Length;

    /// <summary>The frame's width in cells.</summary>
    public int Width { get; private init; }

    /// <summary>A row, one character per cell: <c>Row(y)[x]</c> is cell x, and a wide glyph's second cell is
    /// <see cref="Continuation"/> (or its low surrogate).</summary>
    public string Row(int y) => _cells[y];

    /// <summary>Each row's text as the terminal shows it, for searching.</summary>
    public IEnumerable<string> Rows => _glyphs.Select(g => string.Concat(g));

    public string Dump() => string.Join('\n', Rows.Select(r => r.TrimEnd()));

    /// <summary>Where <paramref name="text"/> first appears, as (cell column, row), or null.</summary>
    public (int X, int Y)? Find(string text)
    {
        for (var y = 0; y < _cells.Length; y++)
        {
            if (FindIn(y, text) is { } x)
            {
                return (x, y);
            }
        }

        return null;
    }

    /// <summary>The cell column where <paramref name="text"/> first starts in row <paramref name="y"/> at or after
    /// cell <paramref name="from"/>, or null.</summary>
    public int? FindIn(int y, string text, int from = 0)
    {
        var row = _glyphs[y];
        var shown = new System.Text.StringBuilder(row.Length);
        var columns = new List<int>(row.Length);
        for (var x = from; x < row.Length; x++)
        {
            shown.Append(row[x]);
            columns.AddRange(Enumerable.Repeat(x, row[x].Length));
        }

        var at = shown.ToString().IndexOf(text, StringComparison.Ordinal);
        return at >= 0 ? columns[at] : null;
    }

    /// <summary>The foreground colour of cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public Color Fg(int x, int y) => _fg[y][x];

    /// <summary>The background colour of cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public Color Bg(int x, int y) => _bg[y][x];

    public static Screen From(PixelBuffer buffer)
    {
        var rows = new string[buffer.Height];
        var glyphs = new string[buffer.Height][];
        var fg = new Color[buffer.Height][];
        var bg = new Color[buffer.Height][];
        for (ushort y = 0; y < buffer.Height; y++)
        {
            var text = new System.Text.StringBuilder(buffer.Width);
            var cells = new string[buffer.Width];
            var fgs = new Color[buffer.Width];
            var bgs = new Color[buffer.Width];
            for (ushort x = 0; x < buffer.Width;)
            {
                var pixel = buffer[x, y];
                if (pixel.Width == 0)
                {
                    // Covered by the wide glyph before it, which already filled this cell.
                    x++;
                    continue;
                }

                var symbol = pixel.Foreground.Symbol;
                var glyph = symbol.IsEmpty ? " " : symbol.GetText();
                // A glyph with a presentation selector (☑ + U+FE0E for text, 🐚 + U+FE0F for emoji, which Consolonia
                // appends) reads as the glyph alone.
                glyph = glyph.Replace("\uFE0E", "", StringComparison.Ordinal).Replace("\uFE0F", "", StringComparison.Ordinal);
                var width = Math.Min((int)pixel.Width, buffer.Width - x);
                // One character per cell for Row: pad a glyph shorter than its cells; a longer one (a letter and its
                // combining mark) shows its first. The whole glyph is kept for the text.
                text.Append(glyph.Length >= width ? glyph[..width] : glyph.PadRight(width, Continuation));
                for (var i = 0; i < width; i++)
                {
                    cells[x + i] = i == 0 ? glyph : "";
                    fgs[x + i] = pixel.Foreground.Color;
                    bgs[x + i] = pixel.EffectiveBackgroundColor;
                }

                x += pixel.Width;
            }

            rows[y] = text.ToString();
            glyphs[y] = [.. cells.Select(c => c ?? "")];
            fg[y] = fgs;
            bg[y] = bgs;
        }

        return new Screen(rows, glyphs, fg, bg) { Width = buffer.Width };
    }
}
