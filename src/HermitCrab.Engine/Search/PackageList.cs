using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Search;

/// <summary>
/// A list of names someone pasted or typed (<c>chrome, vscode, ripgrep, node</c>), as the names to search for. Names
/// are separated by commas or line breaks, never spaces, since a name can have them (<c>visual studio code</c>). A line
/// with a comma is read as a sentence would list them: its last name may follow a separate <c>and</c> or <c>&amp;</c>
/// (<c>chrome, ripgrep, node and task</c>, or <c>…, node, and task</c>), and a full stop may end it. A name on a line
/// of its own is kept whole, as an app's name may have <c>and</c> in it. Blank entries, list bullets (<c>-</c>,
/// <c>*</c>, <c>•</c>, <c>1.</c>, <c>[ ]</c>), quotes and repeats are dropped. The text is untrusted: escape sequences
/// and control characters are taken out, and a leading <c>-</c> too, so no name reads as an option where a source
/// passes it to a command.
/// </summary>
public static partial class PackageList
{
    /// <summary>The most names one list searches for: each can start a <c>winget search</c>.</summary>
    public const int MaxNames = 100;

    /// <summary>Longer than any package name, or any way of saying one.</summary>
    public const int MaxNameLength = 80;

    public static IReadOnlyList<string> Parse(string text)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var piece in text.Split(['\n', '\r', '\u2028', '\u2029']).SelectMany(Pieces))
        {
            if (Clean(piece) is { } name && seen.Add(Normalize(name)))
            {
                names.Add(name);
            }
        }

        return names;
    }

    // A line's names: the line itself, or with a comma, its names as a sentence lists them. Only the full stop that
    // ends the line goes, so Google.Chrome keeps its dot; only a separate "and" or "&" counts, so pandoc keeps its own.
    private static IEnumerable<string> Pieces(string line)
    {
        if (!line.Contains(','))
        {
            return [line];
        }

        var text = line.TrimEnd();
        var pieces = (text.EndsWith('.') ? text[..^1] : text).Split(',');
        return pieces[..^1].Concat(SeparateAnd().Split(LeadingAnd().Replace(pieces[^1], "")));
    }

    /// <summary>The text has more than one name in it, or the start of a list: a comma or a line break.</summary>
    public static bool IsList(string text) => text.IndexOfAny([',', '\n', '\r', '\u2028', '\u2029']) >= 0;

    /// <summary>One entry of a list as the name to search for, or null when nothing's left of it.</summary>
    public static string? Clean(string entry)
    {
        // Control characters go, but escape sequences whole (Printable), not leaving "[31m" behind.
        var text = string.Concat(entry.Where(c => c is '\u001b' or '\t' || !(char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)));
        var name = Spaces().Replace(ToolText.Printable(text).Replace('\n', ' '), " ").Trim();
        name = Checkbox().Replace(Bullet().Replace(name, ""), "");
        // However many dashes, quotes and spaces it starts with ("- - -x"), so it can't read as an option.
        name = new string([.. name.SkipWhile(c => c is '-' or ' ' or '"' or '\'' or '`' or '“' or '”' or '‘' or '’')]);
        name = name.TrimEnd().TrimEnd('"', '\'', '`', '“', '”', '‘', '’').TrimEnd();
        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength].TrimEnd();
        }

        return name.Length > 0 ? name : null;
    }

    /// <summary>A name compared loosely: case, and runs of spaces, hyphens and underscores, don't count, so
    /// <c>Visual Studio Code</c> is <c>visual-studio-code</c>.</summary>
    public static string Normalize(string name) => Separators().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-');

    // ", and task": the last name's own "and" (an Oxford comma's).
    [GeneratedRegex(@"^\s*(?:and|&)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingAnd();

    // "node and task", "node & task": a separate word, never one inside a name.
    [GeneratedRegex(@"\s+(?:and|&)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex SeparateAnd();

    // "- ", "* ", "• ", "+ ", "1. ", "2) " at the start of an entry.
    [GeneratedRegex(@"^(?:[-*•·+–—>]|\d{1,3}[.)])\s+")]
    private static partial Regex Bullet();

    // A Markdown task's box: "[ ] ", "[x] ".
    [GeneratedRegex(@"^\[[ xX]?\]\s*")]
    private static partial Regex Checkbox();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\s_-]+")]
    private static partial Regex Separators();
}

/// <summary>What the search found for one name of a list.</summary>
/// <param name="Name">The name, as the list had it.</param>
/// <param name="Candidates">Every source's results, the ones the name matches exactly first, then in the sources'
/// order, with any from a WinGet source other than <c>winget</c>'s (<see cref="PackageRef.FromOtherWingetSource"/>)
/// after all the rest, since none of those can be added; at most <see cref="PackageMatcher.MaxCandidates"/>.</param>
/// <param name="Clear">The one result the name clearly means (<see cref="PackageMatcher.ClearMatch"/>), to preselect;
/// null when there's none, or more than one could be it.</param>
/// <param name="Note">Why the results may be short (a source that failed or timed out, a name too short to search), or
/// why nothing was chosen when one result looked likely.</param>
/// <param name="Complete">Every source that matters answered: false when one failed or timed out, when this OS's
/// package manager isn't here (mise's absence doesn't count), or when the name was too short to search, so finding
/// nothing isn't proof there's nothing.</param>
public sealed record PackageMatch(string Name, IReadOnlyList<PackageHit> Candidates, PackageHit? Clear, string? Note = null, bool Complete = true);

/// <summary>
/// Looks up each name of a list in this machine's sources, and says which result a name clearly means. A clear match
/// is preselected; anything doubtful is left for the person to choose, because a wrong pick installs the wrong
/// software.
/// </summary>
public static class PackageMatcher
{
    /// <summary>How many names are searched at once. Each search asks every source, and <c>winget search</c> is a
    /// process per query.</summary>
    public const int Parallel = 3;

    /// <summary>The most results a name offers to choose from.</summary>
    public const int MaxCandidates = 20;

    /// <summary>Search for <paramref name="name"/> in every source, and wait for them all.</summary>
    public static async Task<PackageMatch> MatchAsync(PackageSearch search, string name, CancellationToken ct = default)
    {
        // Nothing was searched, so finding nothing proves nothing.
        if (name.Trim().Length < PackageSearch.MinimumQuery)
        {
            return new PackageMatch(name, [], null, $"Too short to search: at least {PackageSearch.MinimumQuery} letters.", Complete: false);
        }

        var answers = new Dictionary<string, SourceResult>(StringComparer.Ordinal);
        await foreach (var answer in search.SearchAsync(name, ct).ConfigureAwait(false))
        {
            answers[answer.Source] = answer;
        }

        var hits = search.Sources.SelectMany(s => answers.GetValueOrDefault(s.Name)?.Hits ?? []).ToList();
        var troubled = search.Sources.Select(s => answers.GetValueOrDefault(s.Name))
            .Where(a => a?.Outcome is SearchOutcome.Failed or SearchOutcome.TimedOut)
            .ToList();
        var trouble = troubled.Select(a => a!.Outcome == SearchOutcome.TimedOut ? $"{a.Source} timed out" : $"{a.Source} failed").ToList();
        var answered = Classify(name, hits);
        var match = trouble.Count == 0 ? answered
            // A Homebrew match outranks the App Store's (ClearMatch), so the App Store alone not answering doesn't stop
            // a clear formula or cask; anything else it might have made a choice.
            : troubled.All(a => a!.Source == MasSearchSource.SourceName) && answered.Clear?.Ref.Kind is PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask
                ? answered with { Note = $"{string.Join(", ", trouble)}, so its apps aren't among these." }
            : Classify(name, hits, $"{string.Join(", ", trouble)}, so this may not be all and nothing was chosen.", complete: false);

        // This OS's package manager not being here doesn't stop a clear match from mise, but nothing found is no proof
        // there's nothing. mise or mas not being here says nothing about Homebrew's or WinGet's packages, so neither counts.
        var missing = search.Sources.Select(s => answers.GetValueOrDefault(s.Name))
            .Where(a => a is { Outcome: SearchOutcome.Unavailable } && a.Source is not ("mise" or MasSearchSource.SourceName))
            .Select(a => a!.Message ?? $"{a.Source} isn't on this machine.")
            .ToList();
        return missing.Count == 0 ? match
            : match with { Note = string.Join(" ", new[] { match.Note }.Concat(missing).OfType<string>()), Complete = false };
    }

    /// <summary>Every name's match, as each comes in, with at most <paramref name="parallel"/> searching at once.
    /// Cancelling <paramref name="ct"/> stops the ones still waiting or running.</summary>
    public static async IAsyncEnumerable<(int Index, PackageMatch Match)> MatchAllAsync(
        PackageSearch search, IReadOnlyList<string> names, [EnumeratorCancellation] CancellationToken ct = default, int parallel = Parallel)
    {
        // Not disposed: a search cancelled while waiting for its turn may still be leaving it.
        var turns = new SemaphoreSlim(Math.Max(1, parallel));
        var running = names.Select((name, index) => OneAsync(index, name)).ToList();
        await foreach (var done in Task.WhenEach(running).WithCancellation(ct).ConfigureAwait(false))
        {
            yield return await done.ConfigureAwait(false);
        }

        async Task<(int, PackageMatch)> OneAsync(int index, string name)
        {
            await turns.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // A turn can come free as the searches are cancelled: never start one then.
                ct.ThrowIfCancellationRequested();
                return (index, await MatchAsync(search, name, ct).ConfigureAwait(false));
            }
            finally
            {
                turns.Release();
            }
        }
    }

    /// <summary>The match for <paramref name="name"/> from what the sources found. When they didn't all answer
    /// (<paramref name="complete"/> false), nothing is clear: the one that didn't may have had another match.</summary>
    public static PackageMatch Classify(string name, IReadOnlyList<PackageHit> hits, string? note = null, bool complete = true)
    {
        // OrderBy keeps the sources' order within each group.
        var candidates = hits.OrderBy(h => h.Ref.FromOtherWingetSource).ThenBy(h => !IsExact(name, h)).Take(MaxCandidates).ToList();
        var clear = complete ? ClearMatch(name, hits) : null;
        if (complete && clear is null && Unproven(name, hits) is { } unproven)
        {
            note = note is null ? unproven : $"{note} {unproven}";
        }

        return new PackageMatch(name, candidates, clear, note, complete);
    }

    /// <summary>
    /// The result <paramref name="name"/> clearly means, or null. A result is an exact match when the name is its id,
    /// its own name or one of its other names (an alias, an old name), compared loosely
    /// (<see cref="PackageList.Normalize"/>); a tap's formula by its short name, and a WinGet id by what follows the
    /// publisher (<c>Google.Chrome</c> for <c>chrome</c>). Then:
    /// <list type="bullet">
    /// <item>exactly one exact match from this OS's package manager (Homebrew, WinGet) and none from mise's is
    /// clear;</item>
    /// <item>exactly one from this OS's package manager and one from mise's is clear only when something shows
    /// they're the same project (<see cref="SameProject"/>): a shared name isn't enough, since Homebrew's
    /// <c>task</c> is Taskwarrior and mise's is go-task. Then this OS's is the one chosen, and mise's stays
    /// offered;</item>
    /// <item>with none from this OS's package manager, exactly one from mise's is clear;</item>
    /// <item>an App Store app counts after Homebrew's: a formula or cask of the same name is chosen over it, as many apps
    /// ship both ways, and the app stays offered. With nothing from Homebrew or mise, exactly one app is clear;</item>
    /// <item>a WinGet result from a source other than <c>winget</c>'s (the Microsoft Store's
    /// <c>XPDM1ZW6815MQM</c> for <c>vlc</c>) can't be added, so it doesn't count against one that can: <c>vlc</c> is
    /// <c>VideoLAN.VLC</c>. Only when nothing that can be added matches is exactly one of those clear, so the name
    /// says why it can't be added rather than offering a choice of nothing that can;</item>
    /// <item>anything else isn't: no exact match (<c>chrome</c> for the <c>google-chrome</c> cask), two (a formula
    /// and a cask both called <c>docker</c>), or two that may be different projects are left to the person.</item>
    /// </list>
    /// </summary>
    public static PackageHit? ClearMatch(string name, IReadOnlyList<PackageHit> hits)
    {
        var (native, mise, otherSource, apps) = Exact(name, hits);
        return native.Count == 1 ? mise.All(m => SameProject(native[0], m)) ? native[0] : null
            : native.Count == 0 && mise.Count == 1 && apps.Count == 0 ? mise[0]
            : native.Count == 0 && mise.Count == 0 && apps.Count == 1 ? apps[0]
            : native.Count == 0 && mise.Count == 0 && apps.Count == 0 && otherSource.Count == 1 ? otherSource[0]
            : null;
    }

    // Why a likely match wasn't chosen: one from this OS's package manager and one from mise's that may differ.
    private static string? Unproven(string name, IReadOnlyList<PackageHit> hits) =>
        Exact(name, hits) is ([var native], { Count: > 0 } mise, _, _) && mise.FirstOrDefault(m => !SameProject(native, m)) is { } other
            ? $"{native.Ref.SourceLabel} {native.Id} and mise's {other.Id} may be different projects: nothing shows they're the same."
            : null;

    // The exact matches: this OS's package manager's that can be added (a formula, a cask, a WinGet package), mise's,
    // WinGet's from another source, and App Store apps.
    private static (List<PackageHit> Native, List<PackageHit> Mise, List<PackageHit> OtherSource, List<PackageHit> Apps) Exact(string name, IReadOnlyList<PackageHit> hits)
    {
        var exact = hits.Where(h => IsExact(name, h)).DistinctBy(h => (h.Ref.Kind, h.Id.ToLowerInvariant())).ToList();
        return ([.. exact.Where(h => h.Ref.Backend != PackageBackend.Mise && !h.Ref.FromOtherWingetSource && h.Ref.Kind != PackageSourceKind.MasApp)],
            [.. exact.Where(h => h.Ref.Backend == PackageBackend.Mise)],
            [.. exact.Where(h => h.Ref.FromOtherWingetSource)],
            [.. exact.Where(h => h.Ref.Kind == PackageSourceKind.MasApp)]);
    }

    /// <summary>
    /// Whether something shows two results that share a name are the same project, so either can stand for it. Their
    /// descriptions don't count: two different tools can be described alike. What does:
    /// <list type="bullet">
    /// <item>a repository both name (<see cref="Repositories"/>): a formula's homepage or source download, a cask's,
    /// mise's backends (<c>aqua:BurntSushi/ripgrep</c>);</item>
    /// <item>a WinGet id's publisher being the owner of a repository the other names (<c>sharkdp.bat</c> and
    /// <c>github.com/sharkdp/bat</c>). WinGet's search says nothing more about a package;</item>
    /// <item>a mise tool with a <c>core:</c> backend: mise's own support for a language (<c>node</c>, <c>python</c>,
    /// <c>go</c>), which goes by the language's name.</item>
    /// </list>
    /// It doesn't check the names: that's for the caller.
    /// </summary>
    public static bool SameProject(PackageHit a, PackageHit b)
    {
        if (IsCore(a) || IsCore(b))
        {
            return true;
        }

        var (ofA, ofB) = (Repositories(a), Repositories(b));
        return ofA.Intersect(ofB, StringComparer.OrdinalIgnoreCase).Any()
            || (Publisher(a) is { } publisherA && ofB.Any(r => Owner(r).Equals(publisherA, StringComparison.OrdinalIgnoreCase)))
            || (Publisher(b) is { } publisherB && ofA.Any(r => Owner(r).Equals(publisherB, StringComparison.OrdinalIgnoreCase)));

        static bool IsCore(PackageHit hit) =>
            hit.Ref.Kind == PackageSourceKind.Mise && hit.OtherIds.Any(o => o.StartsWith("core:", StringComparison.OrdinalIgnoreCase));

        static string? Publisher(PackageHit hit) =>
            hit.Ref.Kind == PackageSourceKind.Winget && hit.Id.IndexOf('.') is > 0 and var dot ? hit.Id[..dot] : null;

        static string Owner(string repository) => repository.Split('/')[1];
    }

    /// <summary>
    /// The code repositories a result names, as <c>github.com/owner/repo</c> or <c>gitlab.com/owner/repo</c>: from its
    /// homepage and source download (<c>https://github.com/BurntSushi/ripgrep/archive/…</c>, and
    /// <c>owner.github.io/repo</c>), and a mise tool's backends: <c>aqua:</c>, <c>ubi:</c> and <c>github:</c> name a
    /// GitHub repository, <c>gitlab:</c> a GitLab one, <c>go:</c> a module path. An asdf or vfox plugin's repository
    /// is the plugin's, not the tool's, so it isn't one.
    /// </summary>
    public static IReadOnlyList<string> Repositories(PackageHit hit)
    {
        IEnumerable<string?> found = [FromUrl(hit.Homepage), FromUrl(hit.SourceUrl)];
        if (hit.Ref.Kind == PackageSourceKind.Mise)
        {
            found = found.Concat(hit.OtherIds.Select(FromBackend));
        }

        return [.. found.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

        static string? FromBackend(string backend)
        {
            var colon = backend.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            // Options and a version may follow: ubi:owner/repo[exe=x], aqua:owner/repo@1.2.
            var path = backend[(colon + 1)..].Split('[', '@')[0];
            return backend[..colon].ToLowerInvariant() switch
            {
                "aqua" or "ubi" or "github" => Repository("github.com", path),
                "gitlab" => Repository("gitlab.com", path),
                "go" => FromUrl("https://" + path),
                _ => null,
            };
        }
    }

    /// <summary>The code repository one address is in, read as <see cref="Repositories"/> reads a homepage: for
    /// addresses that aren't a search result's, such as a WinGet manifest's.</summary>
    public static string? Repository(string? url) => FromUrl(url);

    private static string? FromUrl(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        return host switch
        {
            "github.com" or "www.github.com" => Repository("github.com", uri.AbsolutePath),
            "gitlab.com" or "www.gitlab.com" => Repository("gitlab.com", uri.AbsolutePath),
            "raw.githubusercontent.com" => Repository("github.com", uri.AbsolutePath),
            _ when host.EndsWith(".github.io", StringComparison.Ordinal) =>
                Repository("github.com", $"{host[..^".github.io".Length]}/{uri.AbsolutePath.Trim('/').Split('/')[0]}"),
            _ => null,
        };
    }

    // host/owner/repo from a path's first two segments, without a .git; null when it hasn't two.
    private static string? Repository(string host, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return repo.Length > 0 && parts[0].Length > 0 ? $"{host}/{parts[0]}/{repo}".ToLowerInvariant() : null;
    }

    /// <summary>Whether <paramref name="name"/> is one of <paramref name="hit"/>'s names (<see cref="ClearMatch"/>).</summary>
    public static bool IsExact(string name, PackageHit hit)
    {
        var wanted = PackageList.Normalize(name);
        if (wanted.Length == 0)
        {
            return false;
        }

        IEnumerable<string> names = [hit.Id, hit.Name, .. hit.OtherIds];
        if (hit.Ref.Backend == PackageBackend.Brew && hit.Id.Contains('/'))
        {
            names = names.Append(hit.Id[(hit.Id.LastIndexOf('/') + 1)..]);
        }

        if (hit.Ref.Kind == PackageSourceKind.Winget && hit.Id.IndexOf('.') is > 0 and var dot && dot < hit.Id.Length - 1)
        {
            names = names.Append(hit.Id[(dot + 1)..]);
        }

        return names.Any(n => PackageList.Normalize(n) == wanted);
    }
}
