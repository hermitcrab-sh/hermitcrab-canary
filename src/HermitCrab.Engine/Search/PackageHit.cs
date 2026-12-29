using System.Text.RegularExpressions;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Search;

/// <summary>Which package manager, and which of its kinds of package, a search result comes from.</summary>
public enum PackageSourceKind
{
    BrewFormula,
    BrewCask,
    Winget,
    Mise,

    /// <summary>A Mac App Store app, which a Brewfile lists as <c>mas "Xcode", id: 497799835</c> and Homebrew installs
    /// with mas.</summary>
    MasApp,
}

/// <summary>
/// A package as a repo file lists it: what to write, and what to find it by again. One of these is one line in one
/// file for one package manager. Pairing a package across OSes (the cask <c>firefox</c> with WinGet's
/// <c>Mozilla.Firefox</c>) is a list of these added as one item, so nothing here assumes there's only one.
/// </summary>
/// <param name="Kind">The package manager and kind.</param>
/// <param name="Id">The name its file uses: <c>ripgrep</c>, <c>firefox</c>, <c>Mozilla.Firefox</c>, <c>npm:prettier</c>,
/// an App Store app's name (<c>Xcode</c>).</param>
public sealed partial record PackageRef(PackageSourceKind Kind, string Id)
{
    /// <summary>WinGet's source for the package (<c>winget</c>, <c>msstore</c>); null for the others.</summary>
    public string? Channel { get; init; }

    /// <summary>An App Store app's number in the store (<c>497799835</c> for Xcode), which its Brewfile line installs it
    /// by; null for the others.</summary>
    public long? AppStoreId { get; init; }

    /// <summary>A WinGet package from a source other than <c>winget</c>'s: the Microsoft Store, or one a company adds.
    /// The WinGet configuration installs from <c>winget</c>'s only, so none of these can be added
    /// (<c>RepoActions.WingetRefusal</c>), and a search ranks them after the ones that can.</summary>
    public bool FromOtherWingetSource =>
        Kind == PackageSourceKind.Winget && Channel is not null && !string.Equals(Channel, "winget", StringComparison.OrdinalIgnoreCase);

    public PackageBackend Backend => Kind switch
    {
        PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask or PackageSourceKind.MasApp => PackageBackend.Brew,
        PackageSourceKind.Winget => PackageBackend.Winget,
        _ => PackageBackend.Mise,
    };

    /// <summary>The Brewfile's word for it (<c>brew</c>, <c>cask</c> or <c>mas</c>); null for the others.</summary>
    public string? BrewfileWord => Kind switch
    {
        PackageSourceKind.BrewFormula => "brew",
        PackageSourceKind.BrewCask => "cask",
        PackageSourceKind.MasApp => "mas",
        _ => null,
    };

    /// <summary>What follows the name on its Brewfile line: <c>, id: 497799835</c> for an App Store app, which is
    /// installed by its number; empty for the others.</summary>
    public string BrewfileOptions => Kind == PackageSourceKind.MasApp && AppStoreId is { } id
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $", id: {id}")
        : "";

    /// <summary>The source in a word, for a column of results: formula, cask, mas, winget or msstore, mise.</summary>
    public string KindLabel => Kind switch
    {
        PackageSourceKind.BrewFormula => "formula",
        PackageSourceKind.BrewCask => "cask",
        PackageSourceKind.MasApp => "mas",
        PackageSourceKind.Winget => Channel ?? "winget",
        _ => "mise",
    };

    /// <summary>How the results name the source: "Homebrew formula", "Mac App Store", "WinGet", "mise".</summary>
    public string SourceLabel => Describe(Kind);

    public static string Describe(PackageSourceKind kind) => kind switch
    {
        PackageSourceKind.BrewFormula => "Homebrew formula",
        PackageSourceKind.BrewCask => "Homebrew cask",
        PackageSourceKind.MasApp => "Mac App Store",
        PackageSourceKind.Winget => "WinGet",
        _ => "mise",
    };

    /// <summary>The id can be written into its file as it is. A Brewfile is Ruby and the WinGet configuration YAML, so a
    /// name from an index that isn't a plain package name (a quote, a space, a line break) is refused rather than
    /// quoted: no package manager names its packages that way. An App Store app is the exception, named as a person
    /// names it ("Microsoft Word"): its name goes in a Ruby string as it is, so one that would end the string or start
    /// code in it (a quote, a backslash, a <c>#</c>) is refused, and so is one with no store number to install it by.</summary>
    public bool IsWritable => Kind switch
    {
        PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask => BrewName().IsMatch(Id),
        PackageSourceKind.MasApp => AppStoreId is > 0 && AppName().IsMatch(Id),
        PackageSourceKind.Winget => WingetId().IsMatch(Id) && (Channel is null || WingetId().IsMatch(Channel)),
        _ => MiseName().IsMatch(Id),
    };

    // Homebrew: core names and tap names (user/tap/name), with @ for versions and + for c++ and the like.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9@+._-]*(/[A-Za-z0-9][A-Za-z0-9@+._-]*){0,2}$")]
    private static partial Regex BrewName();

    // An App Store app's name: printable, not starting or ending with a space, and nothing that ends a Ruby double-quoted
    // string or interpolates in it.
    [GeneratedRegex(@"^[^\s""\\#\p{C}](?:[^""\\#\p{C}\r\n\t]*[^\s""\\#\p{C}])?$")]
    private static partial Regex AppName();

    // WinGet: Publisher.Package and msstore's product ids.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]*$")]
    private static partial Regex WingetId();

    // mise: a registry name or a backend's (npm:prettier, aqua:BurntSushi/ripgrep, ubi:owner/repo).
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9@:/._+-]*$")]
    private static partial Regex MiseName();
}

/// <summary>One package a search found.</summary>
/// <param name="Ref">What adding it writes.</param>
/// <param name="Name">What it's called, for display: the formula's name, a cask's or WinGet package's own name.</param>
public sealed record PackageHit(PackageRef Ref, string Name)
{
    /// <summary>A line about what it is, in its index's words.</summary>
    public string? Description { get; init; }

    /// <summary>The newest version its index knows of; null when the index doesn't say (mise's registry).</summary>
    public string? Version { get; init; }

    public string? Homepage { get; init; }

    /// <summary>Where its package manager downloads it from, when its index says: a formula's source release, a cask's
    /// download. Like <see cref="Homepage"/>, it can name the project's repository.</summary>
    public string? SourceUrl { get; init; }

    /// <summary>Its package manager has deprecated it: it still installs, but won't for ever.</summary>
    public bool Deprecated { get; init; }

    /// <summary>Other names a repo file may list it by: a formula's aliases and old names, a cask's old tokens, a mise
    /// tool's backends (<c>aqua:BurntSushi/ripgrep</c>).</summary>
    public IReadOnlyList<string> OtherIds { get; init; } = [];

    /// <summary>The file in the repo that already lists it (<c>Brewfile</c>, <c>Brewfile.work</c>, "mise's config"), or
    /// null when nothing does.</summary>
    public string? ListedIn { get; init; }

    /// <summary>It's installed on this machine; null when that couldn't be found out.</summary>
    public bool? Installed { get; init; }

    /// <summary>How many times it was installed in the last 30 days, by Homebrew's public analytics: 0 when they don't
    /// list it (new, or rarely installed); null when its source publishes none (WinGet, mise) or they couldn't be
    /// downloaded.</summary>
    public long? Installs { get; init; }

    public string Id => Ref.Id;

    /// <summary>Where it stands, for the results' last column: in the repo, installed, both or neither.</summary>
    public string? State => (ListedIn, Installed) switch
    {
        ({ }, true) => "in repo, installed",
        ({ }, _) => "in repo",
        (null, true) => "installed",
        _ => null,
    };
}

/// <summary>How one source's search went.</summary>
public enum SearchOutcome
{
    /// <summary>It answered; <see cref="SourceResult.Hits"/> may still be empty.</summary>
    Answered,

    /// <summary>Its package manager isn't on this machine, or doesn't run on this OS.</summary>
    Unavailable,

    /// <summary>It couldn't answer: offline, a failing command, output it couldn't read.</summary>
    Failed,

    /// <summary>It didn't answer in time and was stopped.</summary>
    TimedOut,
}

/// <summary>What one source said about one query.</summary>
/// <param name="Source">The source's name: "Homebrew", "WinGet", "mise".</param>
/// <param name="Outcome">Whether it answered.</param>
/// <param name="Hits">What it found, best first.</param>
/// <param name="Message">What to tell the user beside the results: why there are none, or how fresh they are.</param>
public sealed record SourceResult(string Source, SearchOutcome Outcome, IReadOnlyList<PackageHit> Hits, string? Message = null)
{
    public static SourceResult Unavailable(string source, string message) => new(source, SearchOutcome.Unavailable, [], message);

    public static SourceResult Failed(string source, string message) => new(source, SearchOutcome.Failed, [], message);
}

/// <summary>Search text from an index or a tool: printable, on one line, trimmed; null when nothing is left.</summary>
internal static class SearchText
{
    public static string? Clean(string? text) =>
        text is null ? null : ToolText.Printable(text).Replace('\n', ' ').Trim() is { Length: > 0 } clean ? clean : null;

    /// <summary>How well <paramref name="name"/>, its <paramref name="otherNames"/> and <paramref name="description"/>
    /// match <paramref name="query"/>, best first; null when they don't. Every word of the query has to appear
    /// somewhere. Then: the name is the query, another name is, the name starts with it, the name has it, another
    /// name has it, only the description has it.</summary>
    public static int? Rank(string query, string name, IEnumerable<string> otherNames, string? description)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return null;
        }

        var others = otherNames as IReadOnlyCollection<string> ?? [.. otherNames];
        var text = $"{name} {string.Join(' ', others)} {description}";
        if (!words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var whole = query.Trim();
        return name.Equals(whole, StringComparison.OrdinalIgnoreCase) ? 0
            : others.Any(o => o.Equals(whole, StringComparison.OrdinalIgnoreCase)) ? 1
            : name.StartsWith(whole, StringComparison.OrdinalIgnoreCase) ? 2
            : name.Contains(whole, StringComparison.OrdinalIgnoreCase) ? 3
            : others.Any(o => o.Contains(whole, StringComparison.OrdinalIgnoreCase)) ? 4
            : 5;
    }

    /// <summary>
    /// Where a match goes, lowest first: its <see cref="Rank"/> blended with how often it's installed, so that "chrome"
    /// finds the <c>google-chrome</c> cask (65,000 installs a month, but only containing the query) before
    /// <c>chrome-cli</c> (56, starting with it).
    /// <list type="bullet">
    /// <item>The name being the query (rank 0), or another name being it (rank 1), wins outright, however popular
    /// the rest: "git" is <c>git</c> first.</item>
    /// <item>Below that the score is <c>5 × rank − 3 × orders of magnitude of installs</c>, the orders of magnitude
    /// being ⌊log₁₀ installs⌋ (0 for 0 to 9, 4 for 10,000 to 99,999). So one step of match is worth just under two
    /// orders of magnitude: a package a hundred times as popular passes a slightly better name match, ten times as
    /// popular doesn't, and packages with the same order of magnitude keep the match order, then the shorter name,
    /// then the name.</item>
    /// </list>
    /// With no installs known (no analytics, or a source that has none) the score follows the rank alone, as it did
    /// before popularity counted.
    /// </summary>
    public static int Score(int rank, long installs) => rank <= 1 ? int.MinValue + rank : 5 * rank - 3 * Magnitude(installs);

    /// <summary>⌊log₁₀ <paramref name="installs"/>⌋, counted in whole numbers so 1,000 is exactly 3; 0 below 10.</summary>
    internal static int Magnitude(long installs)
    {
        var magnitude = 0;
        for (; installs >= 10; installs /= 10)
        {
            magnitude++;
        }

        return magnitude;
    }

    /// <summary>The best <paramref name="limit"/> of <paramref name="entries"/> for <paramref name="query"/>, in
    /// <see cref="Ranked"/>'s order.</summary>
    public static IReadOnlyList<T> Best<T>(
        IEnumerable<T> entries, string query, Func<T, (string Name, IEnumerable<string> Others, string? Description)> fields, int limit, Func<T, long>? installs = null) =>
        [.. Ranked(entries, query, fields, installs).Take(limit).Select(x => x.Entry)];

    /// <summary>The <paramref name="entries"/> that match <paramref name="query"/>, each with its <see cref="Score"/>,
    /// by score, then shorter names first (<c>git</c> before <c>git-lfs</c>), then by name. Without
    /// <paramref name="installs"/>, every entry counts as never installed, which orders them by <see cref="Rank"/>.</summary>
    public static IEnumerable<(T Entry, string Name, int Score)> Ranked<T>(
        IEnumerable<T> entries, string query, Func<T, (string Name, IEnumerable<string> Others, string? Description)> fields, Func<T, long>? installs = null) =>
        entries
            .Select(e => (Entry: e, Fields: fields(e)))
            .Select(x => (x.Entry, x.Fields.Name, Rank: Rank(query, x.Fields.Name, x.Fields.Others, x.Fields.Description)))
            .Where(x => x.Rank is not null)
            .Select(x => (x.Entry, x.Name, Score: Score(x.Rank!.Value, installs?.Invoke(x.Entry) ?? 0)))
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase);
}
