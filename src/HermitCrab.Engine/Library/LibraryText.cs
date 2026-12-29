using System.Globalization;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Library;

/// <summary>One line of a library entry as a screen shows it: a short label (empty to go on from the line above) and its
/// text.</summary>
public sealed record LibraryLine(string Key, string Value);

/// <summary>
/// A library entry in words, for a person to read before they accept it: a recipe's commands, and what changes from one
/// version to the next. Everything from the library goes through <see cref="Plain"/>, so an entry can't move the cursor,
/// change colours or clear the screen: it's shown, never interpreted.
/// </summary>
public static class LibraryText
{
    private static readonly string[] OsOrder = ["macos", "windows", "linux"];

    /// <summary><paramref name="text"/> as plain text: escape sequences gone, and every other control or format character
    /// a <c>?</c> (<see cref="ToolText.Printable"/>), line breaks kept.</summary>
    public static string Plain(string? text) => text is null ? "" : ToolText.Printable(text);

    /// <summary>One line of <paramref name="text"/>: <see cref="Plain"/>, with line breaks as spaces.</summary>
    public static string Line(string? text) => Plain(text).Replace('\n', ' ').Trim();

    /// <summary><c>Tailscale recipe, version 1 (tailscale@1)</c>.</summary>
    public static string Heading(Recipe recipe) =>
        string.Create(CultureInfo.InvariantCulture, $"{Line(recipe.Title)} recipe, version {recipe.Version} ({recipe.Ref})");

    /// <summary>What <paramref name="recipe"/> runs: its description, then for each package it's for (macOS first), its
    /// check, what opens the app, and what a person does to finish, each command a line as the library writes it.</summary>
    public static IReadOnlyList<LibraryLine> Lines(Recipe recipe)
    {
        var lines = new List<LibraryLine> { new("", Line(recipe.Description)) };
        foreach (var package in Ordered(recipe.Packages))
        {
            lines.Add(new("", ""));
            lines.Add(new(OsDisplay(package.Os), $"{Line(package.Id)} · {BackendDisplay(package.Backend)}"));
            Add(lines, "check", package.Check);
            Add(lines, "open", package.Launch ?? []);
            if (package.Instructions is { } instructions)
            {
                lines.Add(new("to finish", Line(instructions)));
            }
        }

        return lines;

        static void Add(List<LibraryLine> lines, string key, IReadOnlyList<string> commands)
        {
            for (var i = 0; i < commands.Count; i++)
            {
                lines.Add(new(i == 0 ? key : "", Line(commands[i])));
            }
        }
    }

    /// <summary>The OSes <paramref name="recipe"/> has packages for, as a person names them: <c>macOS and Windows</c>.</summary>
    public static string Oses(Recipe recipe) => Join([.. OsOrder.Where(o => recipe.Packages.Any(p => p.Os == o)).Select(OsDisplay)]);

    /// <summary>What changes from <paramref name="from"/> to <paramref name="to"/>, package by package (macOS first):
    /// each one's check and what opens it as a line diff (<c>- </c> taken out, <c>+ </c> put in, a line either side as it
    /// was and a longer stretch as it was folded into one line), and
    /// what to do to finish, before and after. A package only one version has says so.</summary>
    public static IReadOnlyList<string> Changes(Recipe from, Recipe to)
    {
        var lines = new List<string>();
        var keys = Ordered([.. from.Packages, .. to.Packages]).Select(p => (p.Os, p.Backend, p.Id)).Distinct().ToList();
        foreach (var key in keys)
        {
            var before = from.Packages.FirstOrDefault(p => (p.Os, p.Backend, p.Id) == key);
            var after = to.Packages.FirstOrDefault(p => (p.Os, p.Backend, p.Id) == key);
            var name = $"{OsDisplay(key.Os)} · {Line(key.Id)} ({BackendDisplay(key.Backend)})";
            if (before is null || after is null)
            {
                lines.Add(before is null
                    ? string.Create(CultureInfo.InvariantCulture, $"{name}: new in version {to.Version}.")
                    : string.Create(CultureInfo.InvariantCulture, $"{name}: version {to.Version} has nothing for it."));
                continue;
            }

            lines.Add(name);
            Compare(lines, "check", before.Check, after.Check);
            Compare(lines, "open", before.Launch ?? [], after.Launch ?? []);
            CompareText(lines, "to finish", before.Instructions, after.Instructions);
        }

        return lines;
    }

    /// <summary>What changes from one version of a setting to the next: its title, its check, and what sets it, as
    /// <see cref="Changes(Recipe, Recipe)"/> shows a recipe's.</summary>
    public static IReadOnlyList<string> Changes(Tweak from, Tweak to)
    {
        var lines = new List<string>();
        CompareText(lines, "title", from.Title, to.Title);
        Compare(lines, "check", Split(from.Check), Split(to.Check));
        if (from.Set.Length > 0 || to.Set.Length > 0)
        {
            Compare(lines, "set", Split(from.Set), Split(to.Set));
        }

        if (from.ByHand is not null || to.ByHand is not null)
        {
            CompareText(lines, "open", from.ByHand?.Page, to.ByHand?.Page);
            CompareText(lines, "to finish", from.ByHand?.Instructions, to.ByHand?.Instructions);
        }

        return lines;

        static IReadOnlyList<string> Split(string command) => command.Replace("\r", "", StringComparison.Ordinal).Split('\n');
    }

    // "  check: the same", or "  check:" and the lines that change, each marked as taken out or put in, with the line
    // either side of them as it was; a longer stretch as it was is one "… 4 lines as before". A line keeps its indent.
    private static void Compare(List<string> lines, string what, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        if (before.SequenceEqual(after, StringComparer.Ordinal))
        {
            lines.Add(before.Count == 0 ? $"  {what}: none, as before" : $"  {what}: the same");
            return;
        }

        lines.Add(after.Count == 0 ? $"  {what}: taken out" : before.Count == 0 ? $"  {what}: new" : $"  {what}:");
        var diff = Diff(before, after);
        var shown = diff.Select((_, i) => Enumerable.Range(i - Context, 2 * Context + 1).Any(n => n >= 0 && n < diff.Count && diff[n].Mark != ' ')).ToList();
        for (var i = 0; i < diff.Count;)
        {
            if (shown[i])
            {
                lines.Add($"    {diff[i].Mark} {Plain(diff[i].Line).TrimEnd()}");
                i++;
                continue;
            }

            var run = shown.Skip(i).TakeWhile(s => !s).Count();
            lines.Add(run == 1 ? "      … 1 line as before" : string.Create(CultureInfo.InvariantCulture, $"      … {run} lines as before"));
            i += run;
        }
    }

    // How many unchanged lines show either side of a change.
    private const int Context = 1;

    private static void CompareText(List<string> lines, string what, string? before, string? after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
        {
            lines.Add(before is null ? $"  {what}: none, as before" : $"  {what}: the same");
            return;
        }

        lines.Add($"  {what}:");
        lines.Add($"    was: {(before is null ? "none" : Line(before))}");
        lines.Add($"    now: {(after is null ? "none" : Line(after))}");
    }

    /// <summary>A line diff: each line of <paramref name="before"/> and <paramref name="after"/> in order, marked
    /// <c>' '</c> when both have it, <c>'-'</c> when only before does and <c>'+'</c> when only after does, by their
    /// longest common run of lines.</summary>
    internal static IReadOnlyList<(char Mark, string Line)> Diff(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var common = new int[before.Count + 1, after.Count + 1];
        for (var i = before.Count - 1; i >= 0; i--)
        {
            for (var j = after.Count - 1; j >= 0; j--)
            {
                common[i, j] = string.Equals(before[i], after[j], StringComparison.Ordinal)
                    ? common[i + 1, j + 1] + 1
                    : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var lines = new List<(char, string)>();
        int b = 0, a = 0;
        while (b < before.Count || a < after.Count)
        {
            if (b < before.Count && a < after.Count && string.Equals(before[b], after[a], StringComparison.Ordinal))
            {
                lines.Add((' ', before[b++]));
                a++;
            }
            else if (a < after.Count && (b == before.Count || common[b, a + 1] >= common[b + 1, a]))
            {
                lines.Add(('+', after[a++]));
            }
            else
            {
                lines.Add(('-', before[b++]));
            }
        }

        // Taken out before put in, within each run of changes, as a unified diff reads.
        for (var start = 0; start < lines.Count; start++)
        {
            if (lines[start].Item1 == ' ')
            {
                continue;
            }

            var end = start;
            while (end < lines.Count && lines[end].Item1 != ' ')
            {
                end++;
            }

            var run = lines.GetRange(start, end - start).OrderBy(l => l.Item1 == '+').ToList();
            lines.RemoveRange(start, end - start);
            lines.InsertRange(start, run);
            start = end;
        }

        return lines;
    }

    private static IEnumerable<RecipePackage> Ordered(IEnumerable<RecipePackage> packages) =>
        packages.OrderBy(p => Array.IndexOf(OsOrder, p.Os));

    /// <summary><c>macOS</c>, <c>Windows</c>, <c>Linux</c>.</summary>
    public static string OsDisplay(string os) => os switch
    {
        "macos" => "macOS",
        "windows" => "Windows",
        "linux" => "Linux",
        _ => Line(os),
    };

    /// <summary><c>Homebrew</c>, <c>WinGet</c>, <c>mise</c>.</summary>
    public static string BackendDisplay(string backend) => backend switch
    {
        "brew" => "Homebrew",
        "winget" => "WinGet",
        _ => Line(backend),
    };

    /// <summary>"a", "a and b", "a, b and c".</summary>
    internal static string Join(IReadOnlyList<string> words) =>
        words.Count <= 1 ? string.Join("", words) : $"{string.Join(", ", words.SkipLast(1))} and {words[^1]}";
}
