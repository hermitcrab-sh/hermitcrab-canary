using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>Reads <c>winget configure test</c> output: one verdict per resource, keyed by the resource's id.
/// Real output is in tests/…/Fixtures/winget.</summary>
public static partial class WingetConfigureTest
{
    private const string InState = "System is in the described configuration state.";
    private const string NotInState = "System is not in the described configuration state.";

    // "WinGetPackage [git]" at the start of a line: a resource header. The output names each resource twice,
    // once with its details and once with its verdict; only the second is followed by a verdict line.
    [GeneratedRegex(@"^\S+ \[(?<id>[^\]]+)\]\s*$")]
    private static partial Regex Header();

    /// <summary>Resource id → whether the system is in that resource's described state.</summary>
    public static IReadOnlyDictionary<string, bool> Parse(string output)
    {
        var verdicts = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string? current = null;

        foreach (var raw in output.Split('\n'))
        {
            if (Header().Match(raw.TrimEnd('\r')) is { Success: true } header)
            {
                current = header.Groups["id"].Value;
                continue;
            }

            // The final summary line is the same text unindented, after the last resource. Only indented
            // verdicts belong to a resource.
            if (current is null || raw.Length == 0 || !char.IsWhiteSpace(raw[0]))
            {
                continue;
            }

            switch (raw.Trim())
            {
                case InState:
                    verdicts[current] = true;
                    break;
                case NotInState:
                    verdicts[current] = false;
                    break;
            }
        }

        return verdicts;
    }

    /// <summary>What WinGet says about every package when it can't check them while nobody is signed in to the PC
    /// (0x8000401A, "the configured identity is incorrect", seen on a machine reached with nobody at its desktop).</summary>
    public const string NeedsSignedInDesktop = "WinGet can only check packages while someone is signed in to this PC's desktop.";

    // Under a resource's header in the verdicts: the unit's generic failure, before the line that says why, and the
    // pointer to WinGet's log after it. Neither says what went wrong.
    private const string UnitFailed = "The configuration unit failed";
    private const string SeeLog = "<See the log file";

    // The paragraph between the resources' details and their verdicts.
    private const string Agreement = "You are responsible for understanding the configuration settings";

    /// <summary>Why <paramref name="output"/> has no verdicts, in a line: <see cref="NeedsSignedInDesktop"/> for
    /// 0x8000401A, otherwise the first line that carries the error. Every resource is named first with its Module and
    /// Settings, then the agreement paragraph, then each resource with what happened to it; only that last part is read,
    /// past the headers, the unit's generic failure and the log pointer; without the agreement, every line but the details'
    /// indented ones. The generic failure when nothing follows it; null when there's nothing at all.</summary>
    public static string? Failure(string output)
    {
        if (output.Contains("0x8000401A", StringComparison.OrdinalIgnoreCase))
        {
            return NeedsSignedInDesktop;
        }

        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var agreement = lines.FindIndex(l => l.StartsWith(Agreement, StringComparison.Ordinal));
        string? generic = null;
        foreach (var raw in lines.Skip(agreement + 1))
        {
            var line = raw.Trim();
            if (line.Length == 0 || Header().IsMatch(line) || line.StartsWith(SeeLog, StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith(UnitFailed, StringComparison.Ordinal))
            {
                generic ??= line;
                continue;
            }

            // No agreement found (worded differently, or in another language): a resource's details, its Module and
            // Settings, are the indented lines under its header, and the error that says why isn't indented.
            if (agreement < 0 && char.IsWhiteSpace(raw[0]))
            {
                continue;
            }

            return line;
        }

        return generic;
    }
}

/// <summary>Reads the JSON file <c>winget export --include-versions</c> writes: what's installed, at which version.
/// Versions are text, not always numbers ("&gt; 1.8.10").</summary>
public static class WingetExport
{
    /// <summary>Package id → installed version (empty when the export has none). Null when the JSON isn't an export.</summary>
    public static IReadOnlyDictionary<string, string>? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources.EnumerateArray())
            {
                if (!source.TryGetProperty("Packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var package in packages.EnumerateArray())
                {
                    if (package.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } packageId)
                    {
                        installed[packageId] = package.TryGetProperty("Version", out var v) ? v.GetString() ?? "" : "";
                    }
                }
            }

            return installed;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>One package <c>winget list</c> printed.</summary>
/// <param name="Version">The installed version, as winget writes it (not always a number: <c>&gt; 1.8.10</c>).</param>
/// <param name="Available">The newer version winget's sources have, or null when there's none.</param>
/// <param name="Source">The source winget matched it to (<c>winget</c>, <c>msstore</c>), or null for a package no
/// source knows, whose newest version is unknown.</param>
public sealed record WingetListed(string Version, string? Available, string? Source);

/// <summary>
/// Reads the table <c>winget list</c> prints: Name, Id, Version, then Available and Source. winget 1.29 has no
/// structured output for it, so this reads the text, as recorded on a real box (tests/…/Fixtures/winget):
/// <list type="bullet">
/// <item>Column positions come from the header line, the one above the line of dashes. Redirected, as HermitCrab
/// always runs it, winget sizes each column to its longest cell and truncates nothing; a cell cut short with
/// <c>…</c> (a console's width) is skipped rather than guessed at.</item>
/// <item>The Available column is left out altogether when nothing has an update.</item>
/// <item>Names can hold spaces and Ids can too (<c>ARP\Machine\X86\Microsoft Copilot</c>), so cells are cut by
/// position, never split on spaces. winget pads by display width, so a double-width character in a name counts
/// as two columns.</item>
/// <item>The header is in the box's display language. Only English headers are read; any other gives null, and
/// the packages simply show no versions.</item>
/// </list>
/// </summary>
public static class WingetList
{
    /// <summary>Package id → what was listed for it, the first row for an id listed twice. Null when there's no
    /// table this can read.</summary>
    public static IReadOnlyDictionary<string, WingetListed>? Parse(string output)
    {
        if (WingetTable.Read(output, "Id", "Version") is not { } table)
        {
            return null;
        }

        var listed = new Dictionary<string, WingetListed>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in table.Rows)
        {
            if (table.Cell(row, "Id") is not { } packageId || table.Cell(row, "Version") is not { } installed)
            {
                continue;
            }

            var available = table.Cell(row, "Available");
            var source = table.Cell(row, "Source");
            if (new[] { packageId, installed, available, source }.Any(WingetTable.IsCut))
            {
                continue;   // a cut-off update or source would read as a version, or as "up to date"
            }

            listed.TryAdd(packageId, new WingetListed(installed, available, source));
        }

        return listed;
    }
}

/// <summary>
/// One of the text tables winget prints (<c>winget list</c>, <c>winget search</c>): a header line, a line of dashes,
/// then a row per package, each column starting where its heading does. The rules are in <see cref="WingetList"/>.
/// </summary>
internal sealed partial class WingetTable
{
    private readonly Dictionary<string, int> _columns;
    private readonly List<int> _starts;

    private WingetTable(Dictionary<string, int> columns, IReadOnlyList<string> rows)
    {
        _columns = columns;
        _starts = [.. columns.Values.Order()];
        Rows = rows;
    }

    public IReadOnlyList<string> Rows { get; }

    /// <summary>The table in <paramref name="output"/>, when its header starts with Name and has every one of
    /// <paramref name="required"/>; null otherwise (no table, or a header in another language).</summary>
    public static WingetTable? Read(string output, params string[] required)
    {
        // A progress spinner is drawn with carriage returns; what stays on screen is what follows the last one.
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var rule = lines.FindIndex(1, l => l.Length > 0 && l.All(c => c == '-'));
        if (rule < 1)
        {
            return null;
        }

        var columns = Word().Matches(lines[rule - 1]).ToDictionary(m => m.Value, m => m.Index, StringComparer.Ordinal);
        return columns.TryGetValue("Name", out var name) && name == 0 && required.All(columns.ContainsKey)
            ? new WingetTable(columns, [.. lines.Skip(rule + 1)])
            : null;
    }

    /// <summary>The row's cell in <paramref name="column"/>, made printable; null when it's empty or the table has no
    /// such column.</summary>
    public string? Cell(string row, string column)
    {
        if (!_columns.TryGetValue(column, out var start))
        {
            return null;
        }

        var end = _starts.FirstOrDefault(s => s > start, int.MaxValue);
        return Slice(row, start, end).Trim() is { Length: > 0 } text ? PackageVersion.Printable(text) : null;
    }

    /// <summary>A cell a narrow console cut short with <c>…</c>, which mustn't be read as what it says.</summary>
    public static bool IsCut(string? cell) => cell?.EndsWith('…') == true;

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    // The characters of `row` whose display columns start in [from, to).
    private static string Slice(string row, int from, int to)
    {
        var text = new System.Text.StringBuilder();
        var column = 0;
        var taking = false;
        foreach (var c in row)
        {
            if (char.IsLowSurrogate(c))
            {
                if (taking)
                {
                    text.Append(c);   // the rest of the character before it
                }

                continue;
            }

            if (column >= to)
            {
                break;
            }

            taking = column >= from;
            if (taking)
            {
                text.Append(c);
            }

            column += Width(c);
        }

        return text.ToString();
    }

    // Zero for marks and joiners that sit on the character before them (a decomposed é, ZWJ, a variation selector),
    // two for East Asian wide characters and a surrogate pair's first half, one otherwise.
    private static int Width(char c) => CharUnicodeInfo.GetUnicodeCategory(c) switch
    {
        UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format => 0,
        _ when char.IsHighSurrogate(c) || IsWide(c) => 2,
        _ => 1,
    };

    // East Asian wide and fullwidth ranges: what a terminal, and winget's padding, draw two columns wide.
    private static bool IsWide(char c) => c is >= 'ᄀ' and <= 'ᅟ'
        or >= '⺀' and <= '꓏' and not '〿'
        or >= '가' and <= '힣'
        or >= '豈' and <= '﫿'
        or >= '︰' and <= '﹏'
        or >= '＀' and <= '｠'
        or >= '￠' and <= '￦';
}
