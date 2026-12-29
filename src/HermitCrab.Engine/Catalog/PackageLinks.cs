using System.Text.RegularExpressions;
using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Catalog;

/// <summary>
/// The link between a Homebrew package and the WinGet package for the same app: a comment on the Brewfile line,
/// <c>brew "awscli" # winget: Amazon.AWSCLI</c>, so every machine that reads the repo sees it without looking anything up.
/// A comment, because Homebrew and every version of HermitCrab before this one ignore it, where a new key in
/// <c>hermitcrab.yaml</c> would stop older versions loading the file. A comment already on the line stays:
/// <c># pinned for work</c> becomes <c># pinned for work; winget: Amazon.AWSCLI</c>.
/// <para>The file is the person's, and anyone could have written it, so only a plain WinGet id counts
/// (<see cref="PackageRef.IsWritable"/>), and a link whose WinGet package the repo doesn't list counts as none (the
/// catalog's to decide). Edits change the one line and are read back before they're returned: every other line, and
/// each line's CRLF, stays as it was.</para>
/// </summary>
public static partial class PackageLinks
{
    /// <summary>The word a link starts with in the comment.</summary>
    public const string Word = "winget:";

    // Longer than any WinGet id there is; a longer one is someone's text, not a link.
    private const int MaxId = 128;

    // winget: Amazon.AWSCLI, as a word of its own (not part of somethingwinget:), with or without a space after the colon.
    [GeneratedRegex(@"(?<![A-Za-z0-9_.\-])winget:[ \t]*(?<id>[^\s;,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Token();

    /// <summary>The WinGet id the comment on <paramref name="line"/> links to; null for none, or for anything but a plain
    /// WinGet id. <paramref name="from"/> is where the declaration's name ends, so a <c>#</c> inside it isn't a
    /// comment.</summary>
    public static string? Read(string line, int from)
    {
        if (CommentStart(line, from) is not { } hash || Token().Match(line, hash + 1) is not { Success: true } match)
        {
            return null;
        }

        var id = Clean(match.Groups["id"].Value);
        return id.Length is > 0 and <= MaxId && new PackageRef(PackageSourceKind.Winget, id).IsWritable ? id : null;
    }

    /// <summary>The comment's text as it'll read once linked, for a confirmation: <c># winget: Amazon.AWSCLI</c>.</summary>
    public static string Comment(string wingetId) => $"# {Word} {wingetId}";

    /// <summary>
    /// <paramref name="brewfile"/> with the line that declares <paramref name="brew"/> linked to <paramref name="wingetId"/>:
    /// a comment added, or the link added to the comment the line has, or an older link's id replaced. Null text and a
    /// problem when the file has no such line, the id isn't a plain WinGet id, or the result doesn't read back as exactly
    /// that change.
    /// </summary>
    /// <param name="brewfile">The file's text as it is.</param>
    /// <param name="brew">The formula or cask; its line is found by its name, or by one of <paramref name="otherNames"/>
    /// (an alias the search knows it by), a tap's name by its short one.</param>
    /// <param name="wingetId">What it links to.</param>
    /// <param name="file">The file's name, for the problem.</param>
    /// <param name="otherNames">Other names the Brewfile may list it by.</param>
    public static (string? Text, string? Problem) WithLink(string brewfile, PackageRef brew, string wingetId, string file, IReadOnlyList<string>? otherNames = null)
    {
        if (wingetId.Length > MaxId || !new PackageRef(PackageSourceKind.Winget, wingetId).IsWritable)
        {
            return (null, $"{wingetId} isn't written like a WinGet id, so it isn't linked.");
        }

        return Edit(brewfile, brew, file, otherNames, wingetId, body =>
        {
            var hash = CommentStart(body, BrewfileParser.NameEnd(body));
            if (hash is not { } at)
            {
                return $"{body.TrimEnd()} {Comment(wingetId)}";
            }

            if (Token().Match(body, at + 1) is { Success: true } match)
            {
                var old = match.Groups["id"];
                return body[..old.Index] + wingetId + body[(old.Index + Clean(old.Value).Length)..];
            }

            return body[(at + 1)..].Trim().Length == 0
                ? $"{body.TrimEnd()} {Word} {wingetId}"
                : $"{body.TrimEnd()}; {Word} {wingetId}";
        });
    }

    /// <summary><paramref name="brewfile"/> with the link taken off <paramref name="brew"/>'s line: the comment goes when
    /// the link was all it held, else only the link and the separator before it. The text as it was when the line has
    /// no link.</summary>
    public static (string? Text, string? Problem) WithoutLink(string brewfile, PackageRef brew, string file, IReadOnlyList<string>? otherNames = null) =>
        Edit(brewfile, brew, file, otherNames, null, body =>
        {
            if (CommentStart(body, BrewfileParser.NameEnd(body)) is not { } at || Token().Match(body, at + 1) is not { Success: true } match)
            {
                return body;
            }

            var end = match.Groups["id"].Index + Clean(match.Groups["id"].Value).Length;
            var before = body[(at + 1)..match.Index];
            var after = body[end..];
            if (before.Trim().Length == 0 && after.Trim().Length == 0)
            {
                return body[..at].TrimEnd();
            }

            // "# pinned; winget: X" loses "; winget: X"; "# winget: X; pinned" loses "winget: X; ".
            var kept = before.TrimEnd().TrimEnd(';', ',').TrimEnd();
            var rest = after.TrimStart().TrimStart(';', ',').TrimStart();
            var comment = kept.Trim().Length == 0 ? " " + rest : rest.Length == 0 ? kept : $"{kept}; {rest}";
            return body[..(at + 1)] + comment.TrimEnd();
        });

    // Finds the line, changes it, and reads the file back: the same declarations in the same places, and only this line's
    // link changed, to `linked`.
    private static (string? Text, string? Problem) Edit(
        string brewfile, PackageRef brew, string file, IReadOnlyList<string>? otherNames, string? linked, Func<string, string> change)
    {
        var before = BrewfileParser.Declarations(brewfile).ToList();
        var names = new[] { brew.Id }.Concat(otherNames ?? []).Select(ShortName).ToList();
        var word = brew.BrewfileWord;
        var entry = before.FirstOrDefault(e => e.Subtype == word && names.Contains(ShortName(e.Id), StringComparer.OrdinalIgnoreCase))
            ?? before.FirstOrDefault(e => e.Subtype is "brew" or "cask" && names.Contains(ShortName(e.Id), StringComparer.OrdinalIgnoreCase));
        if (entry?.Location is not { } location)
        {
            return (null, $"{file} has no line for {brew.Id}, so it isn't linked.");
        }

        var lines = brewfile.Split('\n');
        var line = lines[location.Line - 1];
        var cr = line.EndsWith('\r');
        var body = cr ? line[..^1] : line;
        var changed = change(body);
        if (changed.Contains('\n') || changed.Contains('\r'))
        {
            return (null, $"{brew.Id}'s line in {file} can't be linked.");
        }

        lines[location.Line - 1] = cr ? changed + "\r" : changed;
        var text = string.Join('\n', lines);
        var after = BrewfileParser.Declarations(text).ToList();
        var same = after.Count == before.Count
            && after.Zip(before).All(p => p.First.Id == p.Second.Id && p.First.Subtype == p.Second.Subtype && p.First.Location == p.Second.Location
                && (ReferenceEquals(p.Second, entry)
                    ? string.Equals(p.First.Link, linked, StringComparison.OrdinalIgnoreCase)
                    : p.First.Link == p.Second.Link));
        return same ? (text, null) : (null, $"{brew.Id}'s line in {file} didn't read back as linked, so nothing was written.");
    }

    // Where the line's comment starts: the first # after `from` that isn't inside a string. Null for none.
    internal static int? CommentStart(string line, int from)
    {
        char? quote = null;
        for (var i = Math.Max(0, from); i < line.Length; i++)
        {
            var c = line[i];
            if (quote is { } q)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == q)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '#')
            {
                return i;
            }
        }

        return null;
    }

    // A sentence's full stop or a bracket after the id isn't part of it.
    private static string Clean(string id) => id.TrimEnd('.', ')', ']');

    private static string ShortName(string id) => id[(id.LastIndexOf('/') + 1)..];
}
