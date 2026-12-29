using System.Globalization;
using System.Text.Json;

namespace HermitCrab.Tui.Styles;

/// <summary>
/// The theme preset's colours by token, for what draws outside Avalonia: the plain terminal before the TUI starts
/// (<see cref="Plain.PrerequisiteScreen"/>). Read from the same embedded preset the TUI applies, so that screen names
/// only <see cref="Tokens"/> and no colour value, as the TUI's views do.
/// </summary>
public static class ThemeColors
{
    private const string Preset = $"HermitCrab.Tui.Themes.{TuiApp.ThemeName}.json";

    private static readonly Lazy<IReadOnlyDictionary<string, (byte R, byte G, byte B)>> Colors = new(Load);

    /// <summary><paramref name="token"/>'s colour; null when the preset doesn't have it.</summary>
    public static (byte R, byte G, byte B)? Of(string token) => Colors.Value.TryGetValue(token, out var rgb) ? rgb : null;

    private static IReadOnlyDictionary<string, (byte R, byte G, byte B)> Load()
    {
        using var stream = typeof(ThemeColors).Assembly.GetManifestResourceStream(Preset)
            ?? throw new InvalidOperationException($"{Preset} isn't embedded.");
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var colors = new Dictionary<string, (byte, byte, byte)>(StringComparer.Ordinal);
        foreach (var token in json.RootElement.GetProperty("tokens").EnumerateObject())
        {
            if (token.Value.GetString() is ['#', .. var hex] && hex.Length == 6
                && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                colors[token.Name] = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
        }

        return colors;
    }
}
