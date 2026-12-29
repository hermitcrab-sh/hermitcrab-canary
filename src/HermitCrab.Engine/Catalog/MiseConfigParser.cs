using System.Text;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Catalog;

/// <summary>
/// Reads the tools out of mise's config. A config is TOML, but only its <c>[tools]</c> table says what the machine
/// should have, so this reads that table and ignores the rest (<c>[env]</c>, <c>[settings]</c>, tasks). A tool is
/// one key of it, in any of the forms mise takes:
/// <code>
/// node = "22"
/// python = ["3.14", "3.13"]
/// ripgrep = { version = "15", os = ["linux", "macos"] }
/// [tools."npm:prettier"]
/// version = "latest"
/// </code>
/// Pass the RENDERED file — when the config is a chezmoi template, <c>chezmoi cat</c> it first. In a template's
/// source the <c>{{ … }}</c> lines aren't keys, so they're skipped, which is what leaving a tool out relies on.
/// </summary>
public static class MiseConfigParser
{
    /// <summary>The config's path under the home directory, on every OS (mise's own default).</summary>
    public const string TargetPath = ".config/mise/config.toml";

    public const string Name = "mise config";

    public static NativeSource Parse(string config, string name = Name) =>
        new(NativeSourceKind.MiseConfig, name, [.. ReadTools(config).Select(t => t.Entry)]);

    /// <summary>Each tool with the lines it takes up, 0-based and end-exclusive: what leaving one out removes.</summary>
    internal static IReadOnlyList<(NativeEntry Entry, int FirstLine, int EndLine)> ReadTools(string config)
    {
        var lines = config.Split('\n');
        var tools = new List<(NativeEntry, int, int)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inTools = false;
        string? subTable = null;   // inside [tools.<name>]
        var subStart = 0;
        var subFields = new Dictionary<string, object>(StringComparer.Ordinal);

        void EndSubTable(int end)
        {
            if (subTable is not null && seen.Add(subTable))
            {
                tools.Add((Entry(subTable, subFields, subStart), subStart, end));
            }

            subTable = null;
            subFields = new Dictionary<string, object>(StringComparer.Ordinal);
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('['))
            {
                EndSubTable(LastContent(lines, subStart, i));
                var header = Header(trimmed);
                inTools = header is ["tools"];
                if (header is ["tools", var tool])
                {
                    subTable = tool;
                    subStart = i;
                }

                continue;
            }

            if (!inTools && subTable is null)
            {
                continue;
            }

            var at = 0;
            if (Key(line, ref at) is not { Count: > 0 } key || !Skip(line, ref at, '='))
            {
                continue;
            }

            // A value may run over several lines (an array or inline table broken up): gather it until it closes.
            var text = new StringBuilder(line[at..]);
            var end = i;
            while (!Balanced(text.ToString()) && end + 1 < lines.Length)
            {
                text.Append('\n').Append(lines[++end].TrimEnd('\r'));
            }

            var position = 0;
            var value = Value(text.ToString(), ref position);
            if (subTable is not null)
            {
                subFields[string.Join('.', key)] = value ?? "";
                i = end;
                continue;
            }

            // [tools] node.version = "22" is node's table, written as dotted keys.
            var name = key[0];
            if (value is not null && seen.Add(name))
            {
                var fields = key.Count == 1
                    ? value
                    : new Dictionary<string, object>(StringComparer.Ordinal) { [string.Join('.', key.Skip(1))] = value };
                tools.Add((Entry(name, fields, i), i, end + 1));
            }

            i = end;
        }

        EndSubTable(LastContent(lines, subStart, lines.Length));
        return tools;
    }

    // A sub-table ends at the next header; blank lines and comments before it belong to whatever follows.
    private static int LastContent(string[] lines, int start, int end)
    {
        while (end > start + 1 && (lines[end - 1].Trim().Length == 0 || lines[end - 1].TrimStart().StartsWith('#')))
        {
            end--;
        }

        return end;
    }

    private static NativeEntry Entry(string name, object value, int line) => new(name)
    {
        Location = new SourceLocation(line + 1, 1),
        Requested = Requested(value),
        Os = value is Dictionary<string, object> table && table.TryGetValue("os", out var os) ? OsList(os) : [],
    };

    // As mise reports a request back in `requested_version`: the version itself, or a prefix:, ref: or path: one.
    private static IReadOnlyList<string> Requested(object value) => value switch
    {
        string version => [version],
        List<object> versions => [.. versions.OfType<string>()],
        Dictionary<string, object> table => table.TryGetValue("version", out var v) ? Requested(v)
            : new[] { "prefix", "ref", "path" }.FirstOrDefault(table.ContainsKey) is { } kind && table[kind] is string s ? [$"{kind}:{s}"]
            : [],
        _ => [],
    };

    // mise's names: linux, macos or darwin, windows or win, unix for both of the first two; an architecture may
    // follow a slash (macos/arm64), which HermitCrab doesn't tell apart.
    private static IReadOnlyList<TargetOs> OsList(object value)
    {
        List<string> names = value switch
        {
            string one => [one],
            List<object> many => [.. many.OfType<string>()],
            _ => [],
        };

        return [.. names
            .SelectMany(n => n.Split('/')[0].Trim().ToLowerInvariant() switch
            {
                "linux" => new[] { TargetOs.Linux },
                "macos" or "darwin" => new[] { TargetOs.MacOS },
                "windows" or "win" => new[] { TargetOs.Windows },
                "unix" => new[] { TargetOs.MacOS, TargetOs.Linux },
                _ => Array.Empty<TargetOs>(),
            })
            .Distinct()];
    }

    // [tools], [tools.node], [ tools . "npm:prettier" ]; an array of tables ([[x]]) is never tools.
    private static IReadOnlyList<string> Header(string line)
    {
        if (line.StartsWith("[[", StringComparison.Ordinal))
        {
            return [];
        }

        var at = 1;
        var key = Key(line, ref at);
        return key is not null && Skip(line, ref at, ']') ? key : [];
    }

    // A dotted key: bare (A-Za-z0-9_-) or quoted parts, joined by dots. Null when the line doesn't start with one.
    private static List<string>? Key(string line, ref int at)
    {
        var parts = new List<string>();
        while (true)
        {
            SkipSpace(line, ref at);
            if (at < line.Length && line[at] is '"' or '\'')
            {
                if (String(line, ref at) is not { } quoted)
                {
                    return null;
                }

                parts.Add(quoted);
            }
            else
            {
                var start = at;
                while (at < line.Length && (char.IsAsciiLetterOrDigit(line[at]) || line[at] is '_' or '-'))
                {
                    at++;
                }

                if (at == start)
                {
                    return null;
                }

                parts.Add(line[start..at]);
            }

            SkipSpace(line, ref at);
            if (at < line.Length && line[at] == '.')
            {
                at++;
                continue;
            }

            return parts;
        }
    }

    // A string, an array, an inline table, or a bare word (a number, true); null for what isn't a value.
    private static object? Value(string text, ref int at)
    {
        SkipSpace(text, ref at);
        if (at >= text.Length)
        {
            return null;
        }

        switch (text[at])
        {
            case '"' or '\'':
                return String(text, ref at);

            case '[':
                at++;
                var items = new List<object>();
                while (true)
                {
                    SkipBlank(text, ref at);
                    if (at >= text.Length)
                    {
                        return null;
                    }

                    if (text[at] == ']')
                    {
                        at++;
                        return items;
                    }

                    if (Value(text, ref at) is not { } item)
                    {
                        return null;
                    }

                    items.Add(item);
                    SkipBlank(text, ref at);
                    if (at < text.Length && text[at] == ',')
                    {
                        at++;
                    }
                }

            case '{':
                at++;
                var table = new Dictionary<string, object>(StringComparer.Ordinal);
                while (true)
                {
                    SkipBlank(text, ref at);
                    if (at >= text.Length)
                    {
                        return null;
                    }

                    if (text[at] == '}')
                    {
                        at++;
                        return table;
                    }

                    if (Key(text, ref at) is not { } key || !Skip(text, ref at, '=') || Value(text, ref at) is not { } value)
                    {
                        return null;
                    }

                    table[string.Join('.', key)] = value;
                    SkipBlank(text, ref at);
                    if (at < text.Length && text[at] == ',')
                    {
                        at++;
                    }
                }

            default:
                var start = at;
                while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not (',' or ']' or '}' or '#'))
                {
                    at++;
                }

                return at > start ? text[start..at] : null;
        }
    }

    // A basic ("…", with escapes) or literal ('…') string on one line.
    private static string? String(string text, ref int at)
    {
        var quote = text[at++];
        var value = new StringBuilder();
        while (at < text.Length && text[at] != '\n')
        {
            var c = text[at++];
            if (c == quote)
            {
                return value.ToString();
            }

            if (c == '\\' && quote == '"' && at < text.Length)
            {
                var escaped = text[at++];
                value.Append(escaped switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => escaped });
                continue;
            }

            value.Append(c);
        }

        return null;
    }

    // Whether every bracket and brace a value opens is closed, outside strings and comments.
    private static bool Balanced(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    var quote = text[i];
                    for (i++; i < text.Length && text[i] != quote && text[i] != '\n'; i++)
                    {
                        if (text[i] == '\\' && quote == '"')
                        {
                            i++;
                        }
                    }

                    break;
                case '#':
                    while (i < text.Length && text[i] != '\n')
                    {
                        i++;
                    }

                    break;
                case '[' or '{':
                    depth++;
                    break;
                case ']' or '}':
                    depth--;
                    break;
            }
        }

        return depth <= 0;
    }

    private static bool Skip(string text, ref int at, char expected)
    {
        SkipSpace(text, ref at);
        if (at < text.Length && text[at] == expected)
        {
            at++;
            return true;
        }

        return false;
    }

    private static void SkipSpace(string text, ref int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }
    }

    // Inside an array or inline table: spaces, line breaks and comments.
    private static void SkipBlank(string text, ref int at)
    {
        while (at < text.Length)
        {
            if (char.IsWhiteSpace(text[at]))
            {
                at++;
            }
            else if (text[at] == '#')
            {
                while (at < text.Length && text[at] != '\n')
                {
                    at++;
                }
            }
            else
            {
                return;
            }
        }
    }
}
