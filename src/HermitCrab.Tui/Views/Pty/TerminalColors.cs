using Avalonia;
using Avalonia.Media;
using HermitCrab.Tui.Styles;
using XTerm.Buffer;
using XTerm.Common;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// A cell's colours as theme tokens: the default foreground and background are <c>Hc.Text</c> and <c>Hc.Bg</c>, the
/// 16 ANSI colours are <c>Hc.Ansi0</c>–<c>Hc.Ansi15</c>, and a program's 256-colour or RGB colour is drawn as the
/// nearest of those 16, by the theme's own values. So no colour on screen is one the theme didn't name, whatever the
/// program asked for. The tokens are read from the application's resources, and read again whenever those change, so a
/// theme switched while a command runs reaches its output too.
/// </summary>
internal static class TerminalColors
{
    /// <summary>The foreground and background tokens for <paramref name="attributes"/>; a null background is the
    /// pane's own.</summary>
    public static (string Fg, string? Bg) Of(in AttributeData attributes)
    {
        var fg = Token(attributes.GetFgColorKind(), attributes.GetFgColor(), attributes.IsBold()) ?? Tokens.Text;
        var bg = Token(attributes.GetBgColorKind(), attributes.GetBgColor(), bold: false);
        return attributes.IsInverse() ? (bg ?? Tokens.Bg, fg) : (fg, bg);
    }

    private static string? Token(ColorMode kind, int color, bool bold) => kind switch
    {
        // Bold brightens the first eight, as xterm does by default.
        ColorMode.Palette16 => Tokens.Ansi[bold && color < 8 ? color + 8 : color],
        ColorMode.Palette256 when color < 16 => Tokens.Ansi[color],
        ColorMode.Palette256 => Nearest(Xterm256(color)),
        ColorMode.RGB => Nearest(((color >> 16) & 0xFF, (color >> 8) & 0xFF, color & 0xFF)),
        _ => null,
    };

    /// <summary>xterm's 256-colour cube (16–231) and grey ramp (232–255).</summary>
    private static (int R, int G, int B) Xterm256(int index)
    {
        if (index >= 232)
        {
            var grey = 8 + (index - 232) * 10;
            return (grey, grey, grey);
        }

        index -= 16;
        static int Level(int v) => v == 0 ? 0 : 55 + v * 40;
        return (Level(index / 36), Level(index / 6 % 6), Level(index % 6));
    }

    private static readonly Dictionary<int, string> NearestCache = [];

    private static string Nearest((int R, int G, int B) rgb)
    {
        var key = (rgb.R << 16) | (rgb.G << 8) | rgb.B;
        if (NearestCache.TryGetValue(key, out var token))
        {
            return token;
        }

        Watch();
        var best = Tokens.Text;
        var bestDistance = int.MaxValue;
        foreach (var candidate in Tokens.Ansi)
        {
            if (Brush(candidate) is not ISolidColorBrush { Color: var c })
            {
                continue;
            }

            int dr = c.R - rgb.R, dg = c.G - rgb.G, db = c.B - rgb.B;
            var distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                (best, bestDistance) = (candidate, distance);
            }
        }

        return NearestCache[key] = best;
    }

    private static readonly Dictionary<string, IBrush> Brushes = [];

    /// <summary>The token's brush, from the application's resources (<see cref="Theme.Brush"/>), cached until they change.</summary>
    public static IBrush Brush(string token)
    {
        Watch();
        return Brushes.TryGetValue(token, out var brush) ? brush : Brushes[token] = Theme.Brush(token);
    }

    private static Application? _watched;

    /// <summary>Forget the cached brushes and nearest colours whenever the application's resources change: a theme
    /// applied anew sets every token again.</summary>
    private static void Watch()
    {
        if (Application.Current is not { } app || ReferenceEquals(app, _watched))
        {
            return;
        }

        _watched = app;
        Forget();
        app.ResourcesChanged += (_, _) => Forget();
    }

    /// <summary>Drop the caches, so the next draw reads the tokens afresh.</summary>
    internal static void Forget()
    {
        Brushes.Clear();
        NearestCache.Clear();
    }
}
