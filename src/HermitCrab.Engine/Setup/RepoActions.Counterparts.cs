using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Finding this OS's packages for the repo's packages for another OS (<see cref="Counterparts"/>), and marking
/// the ones that have none.</summary>
public sealed partial class RepoActions
{
    /// <summary>The repo's packages for another OS's package manager, which can't install here, in the order the
    /// status list has its items.</summary>
    public IReadOnlyList<ForeignPackage> ForeignPackages => [.. workspace.Items.Select(i => Counterparts.Of(i, TargetOs)).OfType<ForeignPackage>()];

    /// <summary>What remembers the counterparts found here (<see cref="CounterpartCache"/>).</summary>
    public CounterpartCache CounterpartCache => new(Context.Transport, Context.Target);

    /// <summary>How many of <see cref="ForeignPackages"/> are still to look for: not marked as having no version for this
    /// OS, and with no counterpart the repo lists already, as far as this machine has found one
    /// (<see cref="CounterpartCache"/>). Nothing is looked up.</summary>
    public async Task<int> CounterpartsLeftAsync(CancellationToken ct = default)
    {
        var foreign = ForeignPackages.Where(f => !Counterparts.IsMarked(f.Item, TargetOs)).ToList();
        if (foreign.Count == 0)
        {
            return 0;
        }

        var known = await CounterpartCache.LoadAsync(ct).ConfigureAwait(false);
        return foreign.Count(f => !(known.GetValueOrDefault(f.Key) is { } counterpart && CounterpartListed(f, new PackageHit(counterpart, counterpart.Id)) is not null));
    }

    /// <summary>Why <paramref name="counterpart"/> needn't be added for <paramref name="original"/>, saying which file has
    /// it already; null when the repo doesn't list it for those machines.</summary>
    public string? CounterpartListed(ForeignPackage original, PackageHit counterpart)
    {
        var shared = new PackageDestination(counterpart.Ref.Backend switch
        {
            PackageBackend.Brew => Workspace.BrewfileName,
            PackageBackend.Winget => Workspace.WingetConfigurationName,
            _ => MiseConfigName,
        }, original.Where.Profile);
        return AlreadyListed(counterpart, shared);
    }

    /// <summary>Where this OS's <paramref name="counterpart"/> for <paramref name="original"/> goes, from
    /// <paramref name="options"/> (the counterpart's own <see cref="PackageDestinationsAsync"/>): its package manager's file
    /// for the same machines, as a pair's is (<see cref="PairDestination"/>), the shared file for the shared file's
    /// package and a profile's for that profile's. mise's config, which has no profile files, is every machine's. The
    /// original stays where it is.</summary>
    public static (PackageDestination? Destination, string? Problem) CounterpartDestination(PackageRef counterpart, ForeignPackage original, IReadOnlyList<PackageDestination> options)
    {
        if (counterpart.Backend == PackageBackend.Mise || options.Count == 0)
        {
            return (options.FirstOrDefault(), null);
        }

        // It's this OS's own package, so it's this machine's whenever its file is: PairDestination's is never. Only the
        // counterpart is added, so the refusal is for it alone, not for a package and its pair.
        var (where, _) = PairDestination(counterpart, original.Where, options);
        if (where is null)
        {
            var profile = original.Where.Profile!;
            var file = counterpart.Backend == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile);
            return (null, NoSharedFile(counterpart.Id, file, options[0].File));
        }

        return (options.First(o => o.File == where.File), null);
    }

    /// <summary>
    /// Mark each of <paramref name="packages"/> as having no version for this OS: this OS taken out of its <c>os</c> list
    /// in <c>hermitcrab.yaml</c> (<see cref="Counterparts.Marked"/>), and an entry written for one that has none
    /// (<c>id</c>, <c>kind: package</c>, <c>backend</c>, <c>os</c>). Everything else in the file stays as it is, comments
    /// too. Only OSes its package manager doesn't run on come out, so nothing changes on its own OS. Checked and read back
    /// before anything is written; nothing is committed.
    /// </summary>
    public async Task<SetupResult> MarkNoCounterpartAsync(IReadOnlyList<ForeignPackage> packages, CancellationToken ct = default)
    {
        if (packages.Count == 0)
        {
            return new SetupResult("There's nothing to mark.");
        }

        var (path, yaml) = await SpecTextAsync(ct).ConfigureAwait(false);
        var (text, problem) = WithMarks(yaml, packages, TargetOs);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        await Context.Transport.WriteFileAsync(path, text!, ct).ConfigureAwait(false);
        return new SetupResult(null, MarkedSummary(packages, TargetOs));
    }

    /// <summary>Take the mark off <paramref name="package"/>, so it's looked for again: the OSes marking took out go back
    /// in its <c>os</c> list, the list goes when that's every OS, and the entry goes too when the list was all it held
    /// beside its id, kind and backend. Where the mark wrote the entry, the file is as it was before, byte for byte.</summary>
    public async Task<SetupResult> UnmarkAsync(ForeignPackage package, CancellationToken ct = default)
    {
        var (path, yaml) = await SpecTextAsync(ct).ConfigureAwait(false);
        var (text, problem) = WithoutMark(yaml, package, TargetOs);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        await Context.Transport.WriteFileAsync(path, text!, ct).ConfigureAwait(false);
        return new SetupResult(null, $"Took {package.Item.Id}'s mark off in {SpecLoader.FileName}: it's looked for again.");
    }

    // "Marked tmux as having no Windows version, in hermitcrab.yaml." / "Marked 3 packages (tmux, xquartz and htop) ...".
    // Short enough for the status line: what changes and what doesn't was asked before.
    internal static string MarkedSummary(IReadOnlyList<ForeignPackage> packages, TargetOs os)
    {
        var ids = packages.Select(p => p.Item.Id).ToList();
        var who = ids.Count == 1 ? ids[0] : $"{ids.Count} packages ({Names(ids)})";
        return $"Marked {who} as having no {Counterparts.OsName(os)} version, in {SpecLoader.FileName}.";
    }

    private async Task<(string Path, string Text)> SpecTextAsync(CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        return (path, await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "items: []\n");
    }

    /// <summary><c>hermitcrab.yaml</c> with each of <paramref name="packages"/> marked for <paramref name="os"/>, or why it
    /// can't be.</summary>
    internal static (string? Text, string? Problem) WithMarks(string yaml, IReadOnlyList<ForeignPackage> packages, TargetOs os)
    {
        var text = yaml;
        foreach (var package in packages.DistinctBy(p => p.Item.Id, StringComparer.Ordinal))
        {
            var spec = SpecLoader.Parse(text).Spec;
            if (spec is null)
            {
                return (null, $"{SpecLoader.FileName} has errors, so {package.Item.Id} can't be marked in it safely; fix it first.");
            }

            var entry = spec.Items.FirstOrDefault(i => package.Item.InSpec && string.Equals(i.Id, package.Item.Id, StringComparison.Ordinal));
            if (entry is not null && !entry.AppliesTo(os))
            {
                continue;   // marked already, or written so by hand
            }

            if (Counterparts.Marked(entry?.Os ?? [], package.Package, os) is not { } marked)
            {
                return (null, $"{package.Item.Id}'s os list in {SpecLoader.FileName} names only OSes it doesn't install on; edit it by hand.");
            }

            var (next, problem) = entry is null ? WithNewMark(text, package, marked) : WithOs(text, entry, marked);
            if (problem is not null)
            {
                return (null, problem);
            }

            text = next!;
        }

        return (text, null);
    }

    /// <summary><c>hermitcrab.yaml</c> with <paramref name="package"/>'s mark for <paramref name="os"/> taken off.</summary>
    internal static (string? Text, string? Problem) WithoutMark(string yaml, ForeignPackage package, TargetOs os)
    {
        if (SpecLoader.Parse(yaml).Spec is not { } spec)
        {
            return (null, $"{SpecLoader.FileName} has errors, so {package.Item.Id}'s mark can't be taken off safely; fix it first.");
        }

        if (spec.Items.FirstOrDefault(i => string.Equals(i.Id, package.Item.Id, StringComparison.Ordinal)) is not { } entry || entry.AppliesTo(os))
        {
            return (null, $"{package.Item.Id} isn't marked as having no {Counterparts.OsName(os)} version.");
        }

        var unmarked = Counterparts.Unmarked(entry.Os, package.Package, os);
        if (unmarked.Count == 0 && OnlyIdentity(yaml, entry))
        {
            return WithoutSpecItem(yaml, entry.Id);
        }

        return WithOs(yaml, entry, unmarked);
    }

    // A file written with CRLF keeps it on the lines added.
    private static string LineEnd(string yaml) => yaml.Contains("\r\n", StringComparison.Ordinal) ? "\r" : "";

    private static string OsList(IReadOnlyList<TargetOs> os) => Counterparts.OsText(os);

    /// <summary>A new entry for <paramref name="package"/>, after the last item (or under <c>items:</c> when there's
    /// none), so the lines after the list (blank ones, comments, other keys) stay where they are and taking the entry out
    /// again leaves the file as it was.</summary>
    private static (string? Text, string? Problem) WithNewMark(string yaml, ForeignPackage package, IReadOnlyList<TargetOs> os)
    {
        var before = SpecLoader.Parse(yaml).Spec!;
        var (text, problem) = WithNewEntry(yaml, package.Item.Id,
            [("kind", "package"), ("backend", package.Package.Backend.ToString().ToLowerInvariant()), ("os", OsList(os))]);
        return problem is not null ? (null, problem) : ReadBack(text!, before, package.Item.Id, os, added: true);
    }

    /// <summary>A new entry <paramref name="id"/> with <paramref name="keys"/> (each value as YAML has it), written after
    /// the last item (or under <c>items:</c> when there's none) in the file's line endings, so the lines after the list
    /// stay where they are and taking the entry out again leaves the file as it was. Not read back: the caller knows
    /// what the entry should read as.</summary>
    internal static (string? Text, string? Problem) WithNewEntry(string yaml, string id, IReadOnlyList<(string Key, string Value)> keys)
    {
        var before = SpecLoader.Parse(yaml).Spec!;
        var lines = yaml.Split('\n').ToList();
        int at;
        var dash = 2;
        if (before.Items.Count > 0 && Block(lines, before.Items[^1]) is var (start, end, itemDash) && start >= 0)
        {
            (at, dash) = (end, itemDash);
        }
        else if (lines.FindIndex(l => l.StartsWith("items:", StringComparison.Ordinal)) is var key and >= 0)
        {
            // `items: []` takes a block list; a comment after it stays on the line.
            var rest = lines[key]["items:".Length..].TrimStart();
            if (rest.StartsWith('['))
            {
                var close = rest.IndexOf(']');
                if (close < 0 || rest[1..close].Trim().Length > 0)
                {
                    return (null, $"Couldn't find where to add {id} in {SpecLoader.FileName}; edit it by hand.");
                }

                var comment = rest[(close + 1)..];
                lines[key] = "items:" + comment;
            }

            at = key + 1;
        }
        else
        {
            // No list yet: one at the end, after the last line that has anything on it.
            at = lines.FindLastIndex(l => l.Trim().Length > 0) + 1;
            lines.Insert(at++, "items:" + LineEnd(yaml));
        }

        var pad = new string(' ', dash);
        var indent = new string(' ', dash + 2);
        var cr = LineEnd(yaml);
        lines.InsertRange(at, [$"{pad}- id: {Quote(id)}{cr}", .. keys.Select(k => $"{indent}{k.Key}: {k.Value}{cr}")]);
        var text = string.Join('\n', lines);
        if (!text.EndsWith('\n'))
        {
            text += LineEnd(yaml) + "\n";
        }

        return (text, null);
    }

    /// <summary><paramref name="entry"/>'s <c>os</c> set to <paramref name="os"/>, or taken out when it's empty: the key's
    /// line replaced (a comment after it kept), or one added under the entry's last line.</summary>
    private static (string? Text, string? Problem) WithOs(string yaml, SpecItem entry, IReadOnlyList<TargetOs> os)
    {
        var before = SpecLoader.Parse(yaml).Spec!;
        var lines = yaml.Split('\n').ToList();
        var (flow, unopened) = OpenFlow(lines, entry);
        if (unopened is not null)
        {
            return (null, unopened);
        }

        var (start, end, _) = Block(lines, entry);
        if (start < 0)
        {
            return (null, $"Couldn't find where {entry.Id} starts in {SpecLoader.FileName}; edit it by hand.");
        }

        var indent = entry.Location.Column - 1;
        var (osLine, osEnd) = OsLines(lines, start, end, indent);
        var cr = LineEnd(yaml);
        string? replacement = os.Count == 0 ? null : $"{new string(' ', indent)}os: {OsList(os)}";
        if (osLine < 0)
        {
            if (replacement is not null)
            {
                lines.Insert(end, replacement + cr);
            }
        }
        else if (osLine == start)
        {
            // `- os: [...]`: its line is the entry's dash too.
            return (null, $"{entry.Id}'s os is on its first line in {SpecLoader.FileName}; edit it by hand.");
        }
        else
        {
            var comment = osEnd == osLine + 1 ? Comment(lines[osLine][(indent + "os:".Length)..]) : null;
            lines.RemoveRange(osLine, osEnd - osLine);
            if (replacement is not null)
            {
                lines.Insert(osLine, replacement + (comment is null ? "" : " " + comment) + cr);
            }
        }

        if (flow is not null)
        {
            CloseFlow(lines, entry, flow);
        }

        return ReadBack(string.Join('\n', lines), before, entry.Id, os, added: false);
    }

    // The lines of an item's block: its `- ` line up to the last line indented deeper than the dash, less the blank
    // lines at the end, and the dash's column. (-1, …) when the item doesn't start after a dash.
    private static (int Start, int End, int Dash) Block(List<string> lines, SpecItem item)
    {
        var start = item.Location.Line - 1;
        if (start < 0 || start >= lines.Count)
        {
            return (-1, -1, 0);
        }

        var prefix = lines[start][..Math.Clamp(item.Location.Column - 1, 0, lines[start].Length)];
        if (prefix.Trim() != "-")
        {
            return (-1, -1, 0);
        }

        var dash = prefix.IndexOf('-');
        var end = start + 1;
        while (end < lines.Count && (lines[end].Trim().Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > dash))
        {
            end++;
        }

        while (end > start + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }

        return (start, end, dash);
    }

    // The `os:` key's lines in a block: its own line and, for a block list, the `- ` lines under it. (-1, -1) for none.
    private static (int Line, int End) OsLines(List<string> lines, int start, int end, int indent)
    {
        for (var i = start; i < end; i++)
        {
            var line = lines[i];
            if (line.Length <= indent || line[..indent].Trim().Length > 0 && i != start || !IsOsKey(line[indent..]))
            {
                continue;
            }

            var j = i + 1;
            if (Comment(line[(indent + "os:".Length)..]) is null && line[(indent + "os:".Length)..].Trim().Length == 0)
            {
                while (j < end && lines[j].Trim().Length > 0
                    && (lines[j].TakeWhile(c => c == ' ').Count() > indent || lines[j].TakeWhile(c => c == ' ').Count() == indent && lines[j].TrimStart().StartsWith('-')))
                {
                    j++;
                }
            }

            return (i, j);
        }

        return (-1, -1);

        static bool IsOsKey(string text) => text.StartsWith("os:", StringComparison.Ordinal) && (text.Length == 3 || text[3] is ' ' or '\t' or '\r');
    }

    // The comment after a key's inline value: `[macos] # Macs only` gives `# Macs only`. Null when there's none, or the
    // value is quoted (where a # may be text).
    private static string? Comment(string value)
    {
        if (value.Contains('"') || value.Contains('\''))
        {
            return null;
        }

        var hash = value.IndexOf(" #", StringComparison.Ordinal);
        return hash >= 0 ? value[(hash + 1)..].TrimEnd('\r') : value.TrimStart().StartsWith('#') ? value.Trim() : null;
    }

    // The entry holds nothing but its id, kind, backend and os: what a mark writes for a package with no entry.
    private static bool OnlyIdentity(string yaml, SpecItem entry)
    {
        var lines = yaml.Split('\n').ToList();
        if (OpenFlow(lines, entry) is { Flow.Comment: not null })
        {
            return false;   // a comment after its braces is the person's, and taking the entry out would lose it
        }

        var (start, end, _) = Block(lines, entry);
        if (start < 0)
        {
            return false;
        }

        var indent = entry.Location.Column - 1;
        var (osLine, osEnd) = OsLines(lines, start, end, indent);
        for (var i = start; i < end; i++)
        {
            if (i >= osLine && i < osEnd)
            {
                continue;
            }

            var key = lines[i].Length > indent ? lines[i][indent..] : "";
            if (!(key.StartsWith("id:", StringComparison.Ordinal) || key.StartsWith("kind:", StringComparison.Ordinal) || key.StartsWith("backend:", StringComparison.Ordinal))
                || key.Contains('#'))
            {
                return false;
            }
        }

        return true;
    }

    // Read back: no errors, the same items in the same order (one more when added), and the item's own fields as they
    // were but for its os.
    private static (string? Text, string? Problem) ReadBack(string text, MachineSpec before, string id, IReadOnlyList<TargetOs> os, bool added)
    {
        var parsed = SpecLoader.Parse(text);
        var error = parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null || parsed.Spec is not { } after)
        {
            return (null, RefusalFor(text, parsed, $"Changing {id}'s os", $"Changing {id}'s os would have left {SpecLoader.FileName} unreadable, so nothing was written; edit it by hand."));
        }

        var ids = before.Items.Select(i => i.Id).Concat(added ? [id] : []).ToList();
        var item = after.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
        var was = before.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
        var same = after.Items.Select(i => i.Id).SequenceEqual(ids, StringComparer.Ordinal)
            && item is not null && item.Os.SequenceEqual(os)
            && (was is null
                ? item is { Kind: ItemKind.Package, Note: null, Stage: null, Profiles.Count: 0 }
                : (item.Kind, item.Backend, item.Note, item.Stage, string.Join(",", item.Profiles)) == (was.Kind, was.Backend, was.Note, was.Stage, string.Join(",", was.Profiles)));
        return same ? (text, null) : (null, $"Couldn't mark {id} in {SpecLoader.FileName} cleanly; edit it by hand.");
    }
}
