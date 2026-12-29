using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Spec;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Setup;

/// <summary>
/// Entries written on one line, in braces, as the docs and examples write them:
/// <c>  - { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 10 } # mine</c>. The spec's writers
/// edit an entry line by line as a block, so a one-line entry is opened into block lines first (<see cref="OpenFlow"/>),
/// edited as any block is, then put back on one line (<see cref="CloseFlow"/>) when that reads exactly as the block does,
/// keys in the order the person wrote them and the comment after the brace kept. When it doesn't (a script on several
/// lines, a value that would need other quoting in braces) the entry stays a block, and only that entry changes style.
/// </summary>
public sealed partial class RepoActions
{
    /// <summary>A one-line entry opened into block lines: the order its keys were in, and what followed its closing brace.</summary>
    private sealed record FlowEntry(IReadOnlyList<string> Keys, string? Comment);

    /// <summary><paramref name="entry"/>'s line, when it's a one-line <c>{ … }</c> entry, replaced with the same keys
    /// as block lines (its <c>id</c> on the dash line), so a line-by-line writer can edit it. (null, null) for an entry
    /// that isn't written in braces; (null, problem) for one that is but can't be opened safely, such as braces that go
    /// on past their line.</summary>
    private static (FlowEntry? Flow, string? Problem) OpenFlow(List<string> lines, SpecItem entry)
    {
        var start = entry.Location.Line - 1;
        var column = entry.Location.Column - 1;
        if (start < 0 || start >= lines.Count || column >= lines[start].Length || lines[start][column] != '{')
        {
            return (null, null);
        }

        var cr = lines[start].EndsWith('\r') ? "\r" : "";
        var line = lines[start].TrimEnd('\r');
        var prefix = line[..column];
        if (prefix.Trim() != "-" || FlowPairs(line, column) is not var (pairs, close))
        {
            return (null, OnePastItsLine(entry));
        }

        var rest = line[(close + 1)..].Trim();
        if (rest.Length > 0 && !rest.StartsWith('#'))
        {
            return (null, OnePastItsLine(entry));
        }

        var pad = new string(' ', column);
        var ordered = pairs.Where(p => p.Key == "id").Concat(pairs.Where(p => p.Key != "id")).ToList();
        if (ordered.Count == 0 || ordered[0].Key != "id")
        {
            return (null, OnePastItsLine(entry));
        }

        lines.RemoveAt(start);
        lines.InsertRange(start, ordered.Select((p, i) => $"{(i == 0 ? prefix : pad)}{p.Key}:{(p.Value.Length > 0 ? " " + p.Value : "")}{cr}"));
        return (new FlowEntry([.. pairs.Select(p => p.Key)], rest.Length > 0 ? rest : null), null);
    }

    /// <summary>The block lines <see cref="OpenFlow"/> made, as a writer left them, back on one line in braces when that
    /// reads exactly as the block does; otherwise left a block, with the comment that followed the brace kept on its dash
    /// line.</summary>
    private static void CloseFlow(List<string> lines, SpecItem entry, FlowEntry flow)
    {
        var (start, end, _) = Block(lines, entry);
        if (start < 0)
        {
            return;
        }

        var column = entry.Location.Column - 1;
        var cr = lines[start].EndsWith('\r') ? "\r" : "";
        var block = lines.GetRange(start, end - start);
        var one = OneLine(block, column, flow);
        if (one is not null && Reads(block) is { } wanted && Reads([one + cr]) == wanted)
        {
            lines.RemoveRange(start, end - start);
            lines.Insert(start, one + cr);
        }
        else if (flow.Comment is { } comment)
        {
            lines[start] = $"{lines[start].TrimEnd('\r')} {comment}{cr}";
        }
    }

    // The block's keys in braces, in the order the entry had them (new ones last), or null when one doesn't go on a line.
    private static string? OneLine(List<string> block, int column, FlowEntry flow)
    {
        var pairs = new List<(string Key, string Value)>();
        for (var i = 0; i < block.Count; i++)
        {
            var line = block[i].TrimEnd('\r');
            if (line.Length <= column || (i > 0 && line[..column].Trim().Length > 0) || BlockKey().Match(line[column..]) is not { Success: true } key)
            {
                return null;
            }

            var value = key.Groups["value"].Value.Trim();
            if (value.Length == 0 || value[0] is '|' or '>' || TrailingComment(" " + value) is not null)
            {
                return null;
            }

            pairs.Add((key.Groups["key"].Value, value));
        }

        var order = flow.Keys.ToList();
        var sorted = pairs.OrderBy(p => order.IndexOf(p.Key) is var at and >= 0 ? at : int.MaxValue).ToList();
        var text = new StringBuilder(block[0][..column]).Append("{ ").AppendJoin(", ", sorted.Select(p => $"{p.Key}: {p.Value}")).Append(" }");
        if (flow.Comment is { } comment)
        {
            text.Append(' ').Append(comment);
        }

        return text.ToString();
    }

    // An entry's lines as YAML reads them, keys and values (and their tags) without style: equal when the two say the same.
    private static string? Reads(IReadOnlyList<string> entry)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader("items:\n" + string.Join('\n', entry.Select(l => l.TrimEnd('\r'))) + "\n"));
            return stream.Documents is [{ RootNode: YamlMappingNode { Children: [{ Value: YamlSequenceNode { Children: [var item] } }] } }] ? Canonical(item) : null;
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return null;
        }

        static string Canonical(YamlNode node) => node switch
        {
            YamlScalarNode scalar => $"{(scalar.Style is YamlDotNet.Core.ScalarStyle.Plain ? "p" : "q")}{scalar.Tag}:{scalar.Value}",
            YamlSequenceNode sequence => $"[{string.Join("\u001f", sequence.Children.Select(Canonical))}]",
            YamlMappingNode mapping => $"{{{string.Join("\u001e", mapping.Children.Select(c => Canonical(c.Key) + "=" + Canonical(c.Value)))}}}",
            _ => "?",
        };
    }

    // The key-value pairs between the brace at `open` and the one that closes it, as written, and where it closes; null
    // when it doesn't close on this line or a pair isn't a plain key and its value.
    private static (List<(string Key, string Value)> Pairs, int Close)? FlowPairs(string line, int open)
    {
        var pairs = new List<(string Key, string Value)>();
        var depth = 0;
        var from = open + 1;
        var tokenStart = true;
        for (var at = open + 1; at < line.Length; at++)
        {
            var c = line[at];
            if (c is '"' or '\'' && tokenStart)
            {
                at = QuoteEnd(line, at);
                if (at < 0)
                {
                    return null;
                }

                tokenStart = false;
                continue;
            }

            if (c == '#' && line[at - 1] is ' ' or '\t')
            {
                return null;   // a comment inside the braces: the rest of them is on the next line
            }

            if (c is '[' or '{')
            {
                depth++;
            }
            else if (c is ']')
            {
                depth--;
            }
            else if (c == '}' && depth > 0)
            {
                depth--;
            }
            else if (c is ',' or '}' && depth == 0)
            {
                if (Pair(line[from..at]) is not { } pair)
                {
                    return null;
                }

                if (pair.Key.Length > 0)
                {
                    pairs.Add(pair);
                }

                if (c == '}')
                {
                    return (pairs, at);
                }

                from = at + 1;
            }

            tokenStart = c is ' ' or '\t' or ',' or ':' or '[' or '{';
        }

        return null;

        // `key: value` as written, or ("", "") for the nothing after a last comma.
        static (string Key, string Value)? Pair(string text) =>
            text.Trim().Length == 0 ? ("", "")
            : FlowKey().Match(text.Trim()) is { Success: true } match ? (match.Groups["key"].Value, match.Groups["value"].Value.Trim()) : null;
    }

    // Where the quoted scalar starting at `at` ends (its closing quote), or -1 when it doesn't on this line.
    private static int QuoteEnd(string line, int at)
    {
        var quote = line[at];
        for (var i = at + 1; i < line.Length; i++)
        {
            if (quote == '"' && line[i] == '\\')
            {
                i++;
            }
            else if (line[i] == quote)
            {
                if (quote == '\'' && i + 1 < line.Length && line[i + 1] == '\'')
                {
                    i++;
                    continue;
                }

                return i;
            }
        }

        return -1;
    }

    /// <summary>What's wrong with the spec a writer made, for its refusal: the loader's own words when they're about what
    /// the spec says (two fnm defaults, an unknown kind), or <paramref name="unreadable"/> when the text isn't YAML at all,
    /// since the parser's words ("did not find expected '-' indicator") would be about text HermitCrab made.</summary>
    internal static string RefusalFor(string text, SpecLoadResult parsed, string doing, string unreadable)
    {
        try
        {
            new YamlStream().Load(new StringReader(text));
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return unreadable;
        }

        return parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error
            ? $"{doing} would leave {SpecLoader.FileName} with an error ({error.Message}); edit it by hand."
            : unreadable;
    }

    private static string OnePastItsLine(SpecItem entry) =>
        $"{entry.Id} is written in braces in a way HermitCrab can't change safely (over several lines, or with a comment inside them), so nothing was written; edit it in {SpecLoader.FileName} by hand, or write it as a block.";

    [GeneratedRegex(@"^(?<key>[A-Za-z][A-Za-z0-9_-]*)[ \t]*:(?:[ \t]+(?<value>.*))?$", RegexOptions.Singleline)]
    private static partial Regex FlowKey();

    [GeneratedRegex(@"^(?<key>[A-Za-z][A-Za-z0-9_-]*):(?:[ \t]+(?<value>.*))?$")]
    private static partial Regex BlockKey();
}
