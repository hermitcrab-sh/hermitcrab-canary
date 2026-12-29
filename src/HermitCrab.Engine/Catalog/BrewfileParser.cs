using System.Text.RegularExpressions;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Catalog;

/// <summary>
/// Reads the entries out of a Brewfile. A Brewfile is Ruby, but in practice it is a list of
/// <c>brew "name"</c> lines, so this reads those lines and ignores the rest: conditionals (<c>if OS.mac?</c>)
/// and options (<c>args:</c>, <c>restart_service:</c>) don't change what is listed. Pass the RENDERED file —
/// when the Brewfile is a chezmoi template, render it with chezmoi first.
/// </summary>
public static partial class BrewfileParser
{
    // `tap` is deliberately absent: a tap is where packages come from, not something the machine "has".
    private static readonly HashSet<string> PackageWords = ["brew", "cask", "mas", "vscode", "whalebrew"];

    [GeneratedRegex("""^\s*(?<word>[a-z_]+)\s*\(?\s*(?<q>["'])(?<name>(?:(?!\k<q>).)+)\k<q>""")]
    private static partial Regex Entry();

    /// <summary>Where a declaration's name ends on <paramref name="line"/> (after its closing quote), so what follows is
    /// options and a comment; 0 for a line that isn't one.</summary>
    internal static int NameEnd(string line) => Entry().Match(line) is { Success: true } match ? match.Index + match.Length : 0;

    /// <summary>The word a declaration on <paramref name="line"/> starts with (<c>brew</c>, <c>tap</c>, <c>uv</c>), or null
    /// for a line that isn't one.</summary>
    internal static string? Word(string line) => Entry().Match(line) is { Success: true } match ? match.Groups["word"].Value : null;

    public static NativeSource Parse(string brewfile, string name = "Brewfile") =>
        new(NativeSourceKind.Brewfile, name, [.. Declarations(brewfile).DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase)]);

    // The catalog groups entries by name, but a stage needs each original declaration, including
    // a formula and cask that share a name.
    internal static IEnumerable<NativeEntry> Declarations(string brewfile)
    {
        var lines = brewfile.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var match = Entry().Match(lines[i]);
            if (!match.Success || !PackageWords.Contains(match.Groups["word"].Value))
            {
                continue;
            }

            var word = match.Groups["word"].Value;
            var id = match.Groups["name"].Value.Trim();
            if (id.Length == 0)
            {
                continue;
            }

            yield return new NativeEntry(id)
            {
                Subtype = word,
                Location = new SourceLocation(i + 1, match.Groups["word"].Index + 1),
                // Mac App Store installs need a logged-in desktop session (the spec's macOS caveat).
                Session = word == "mas" ? SessionRequirement.Local : SessionRequirement.Any,
                Link = word is "brew" or "cask" ? PackageLinks.Read(lines[i].TrimEnd('\r'), match.Index + match.Length) : null,
                AppStoreId = word == "mas" ? AppStoreNumber(lines[i], match.Index + match.Length) : null,
            };
        }
    }

    // The `id: 497799835` among a mas line's options, before any comment.
    private static long? AppStoreNumber(string line, int from)
    {
        var options = line[from..];
        var hash = options.IndexOf('#', StringComparison.Ordinal);
        return MasId().Match(hash < 0 ? options : options[..hash]) is { Success: true } id
            && long.TryParse(id.Groups["id"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && number > 0 ? number : null;
    }

    [GeneratedRegex(@"(?:^|[\s,(])id:\s*(?<id>\d+)")]
    private static partial Regex MasId();
}
