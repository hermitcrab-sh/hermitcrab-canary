using System.Globalization;
using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Library;

/// <summary>One published version of a library entry, as a spec names it: <c>tailscale@1</c>. A published version never
/// changes, so naming one pins exactly what runs.</summary>
/// <param name="Id">The entry's id.</param>
/// <param name="Version">Its version, from 1.</param>
public readonly partial record struct LibraryRef(string Id, int Version)
{
    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Id}@{Version}");

    /// <summary>Reads <c>id@version</c>. With <paramref name="bareIsFirst"/> a bare <c>id</c> is version 1, which is what
    /// a <c>tweak:</c> written before settings had versions means. Null when it isn't one.</summary>
    public static LibraryRef? Parse(string? text, bool bareIsFirst = false)
    {
        if (text is null || Pattern().Match(text) is not { Success: true } match)
        {
            return null;
        }

        if (!match.Groups["version"].Success)
        {
            return bareIsFirst ? new LibraryRef(match.Groups["id"].Value, 1) : null;
        }

        return int.TryParse(match.Groups["version"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? new LibraryRef(match.Groups["id"].Value, version)
            : null;
    }

    /// <summary>What an entry id is written with: lower-case letters, digits, dots and dashes.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    [GeneratedRegex(@"^(?<id>[a-z0-9][a-z0-9.-]*)(@(?<version>[1-9][0-9]{0,8}))?$")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9.-]*$")]
    private static partial Regex IdPattern();
}
