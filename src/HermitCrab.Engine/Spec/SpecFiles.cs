using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>What a spec repo file is for, in the order the Spec view lists them.</summary>
public enum SpecFileGroup
{
    /// <summary><c>hermitcrab.yaml</c>.</summary>
    Spec,

    /// <summary>The Brewfiles and WinGet configurations, shared and per profile.</summary>
    Packages,

    /// <summary>mise's config, as it is in the source.</summary>
    Mise,

    /// <summary>The chezmoi scripts HermitCrab writes: the package, mise, toolchain and setting scripts.</summary>
    Scripts,

    /// <summary>The fleet files, one per machine, that HermitCrab writes after each check.</summary>
    Machines,
}

/// <summary>One file of the spec repo that HermitCrab reads or wrote.</summary>
/// <param name="Group">What it's for.</param>
/// <param name="Path">Relative to the repo, with forward slashes: <c>Brewfile.work</c>, <c>.chezmoiscripts/…</c>.</param>
/// <param name="Applies">Whether it applies to this machine, its OS and profile.</param>
/// <param name="For">Which machines it's for, in words: <c>work profile · macOS and Linux</c>.</param>
public sealed record SpecFile(SpecFileGroup Group, string Path, bool Applies, string For)
{
    /// <summary>The profiles the whole file is for: a profile's Brewfile or WinGet configuration, or the script of a
    /// setting with <c>profiles:</c>. Empty for a file every machine has.</summary>
    public IReadOnlyList<string> Profiles { get; init; } = [];

    public bool Equals(SpecFile? other) => other is not null && Group == other.Group && Path == other.Path && Applies == other.Applies
        && For == other.For && Profiles.SequenceEqual(other.Profiles, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Group, Path, Applies, For, Profiles.Count);

    /// <summary>The file's name, without its folders; a script's is the name chezmoi runs it by (<c>install-packages.sh</c>),
    /// since its source names share their long <c>run_onchange_before_</c> start.</summary>
    public string Name => Group == SpecFileGroup.Scripts && ChezmoiScript.FromSourcePath(Path) is { } script
        ? script.TargetName[(script.TargetName.LastIndexOf('/') + 1)..]
        : Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>How a file differs from the repo's last commit.</summary>
public enum FileChange
{
    Modified,

    /// <summary>Not in the last commit: untracked or only added.</summary>
    New,
}

/// <summary>A file's lines that differ from the last commit: added or changed ones, and where lines were taken out.</summary>
/// <param name="Changed">1-based line numbers, added or changed.</param>
/// <param name="RemovedBefore">How many lines were taken out just before each 1-based line (one past the end for the end).</param>
public sealed record ChangedLines(IReadOnlySet<int> Changed, IReadOnlyDictionary<int, int> RemovedBefore)
{
    public static readonly ChangedLines None = new(new HashSet<int>(), new Dictionary<int, int>());
}

/// <summary>
/// The spec repo's files as HermitCrab knows them, for the Spec view: the names the engine reads and writes
/// (<see cref="SpecLoader.FileName"/>, <see cref="Workspace.BrewfileName"/> and the profiles' files, mise's source as
/// chezmoi names it, the scripts <see cref="RepoSetup"/>, <see cref="ToolchainScripts"/> and a setting's <c>apply:</c>
/// name), never a guess at a path. "Changed" is the save step's: <c>git status --porcelain</c>, the fleet file left out.
/// </summary>
public static partial class SpecFiles
{
    private const string BrewOses = "macOS and Linux";
    private const string Everywhere = "every machine";

    /// <summary>The files that are there, grouped and in a steady order.</summary>
    public static async Task<IReadOnlyList<SpecFile>> ListAsync(Workspace workspace, CancellationToken ct = default)
    {
        var context = workspace.Context;
        var os = context.Target.Os;
        var profile = workspace.Profile;
        var sameFile = os == TargetOs.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var candidates = new List<SpecFile>
        {
            new(SpecFileGroup.Spec, SpecLoader.FileName, true, Everywhere),
            new(SpecFileGroup.Packages, Workspace.BrewfileName, os != TargetOs.Windows, BrewOses),
        };

        var profiles = Workspace.ProfileFileProfiles(profile, workspace.RepoProfiles,
            workspace.AllItems.SelectMany(i => i.Item.Profiles).Concat(workspace.AllItems.Select(i => i.Native?.Profile).OfType<string>()), os).ToList();
        bool Mine(string p) => profile is not null && sameFile.Equals(p, profile);
        candidates.AddRange(profiles.Select(p => new SpecFile(SpecFileGroup.Packages, Profiles.BrewfileName(p), os != TargetOs.Windows && Mine(p), $"{p} profile · {BrewOses}") { Profiles = [p] }));
        candidates.Add(new SpecFile(SpecFileGroup.Packages, Workspace.WingetConfigurationName, os == TargetOs.Windows, "Windows"));
        candidates.AddRange(profiles.Select(p => new SpecFile(SpecFileGroup.Packages, Profiles.WingetConfigurationName(p), os == TargetOs.Windows && Mine(p), $"{p} profile · Windows") { Profiles = [p] }));

        candidates.Add(new SpecFile(SpecFileGroup.Packages, WindowsCleanupConfig.FileName(null), os == TargetOs.Windows && !workspace.HasProfiles, "Windows without profiles"));
        candidates.AddRange(profiles.Select(p => new SpecFile(SpecFileGroup.Packages, WindowsCleanupConfig.FileName(p), os == TargetOs.Windows && Mine(p), $"{p} profile · Windows") { Profiles = [p] }));

        if (await new RepoActions(workspace).MiseConfigSourceAsync(ct).ConfigureAwait(false) is { } mise && Relative(context.SourceDirectory, mise) is { } miseSource)
        {
            candidates.Add(new SpecFile(SpecFileGroup.Mise, miseSource, true, Everywhere));
        }

        // The scripts HermitCrab writes, each for the shell of the OSes it runs on: the package and mise scripts on every
        // OS, a toolchain's on the OSes the catalog installs it with that script on.
        foreach (var script in new[] { RepoSetup.PackageScriptName, RepoSetup.MiseScriptName })
        {
            candidates.Add(new SpecFile(SpecFileGroup.Scripts, script + ".sh.tmpl", os != TargetOs.Windows, BrewOses));
            candidates.Add(new SpecFile(SpecFileGroup.Scripts, script + ".ps1.tmpl", os == TargetOs.Windows, "Windows"));
        }

        foreach (var (name, oses) in ToolchainScriptOses())
        {
            var sh = oses.Where(o => o != TargetOs.Windows).ToList();
            candidates.Add(new SpecFile(SpecFileGroup.Scripts, ToolchainScripts.SourcePath(name, TargetOs.MacOS), sh.Contains(os),
                string.Join(" and ", sh.Select(RuntimeCatalog.DisplayOs))));
            candidates.Add(new SpecFile(SpecFileGroup.Scripts, ToolchainScripts.SourcePath(name, TargetOs.Windows), os == TargetOs.Windows && oses.Contains(TargetOs.Windows), "Windows"));
        }

        candidates.Add(new SpecFile(SpecFileGroup.Scripts, WindowsFolders.SourcePath, os == TargetOs.Windows, "Windows"));
        candidates.AddRange(RepoFonts.Oses.Select(o => new SpecFile(SpecFileGroup.Scripts, RepoFonts.SourcePath(o), os == o, RuntimeCatalog.DisplayOs(o))));

        foreach (var setting in workspace.Items.Select(i => i.Item).Where(i => i is { Kind: ItemKind.Setting, Apply: { } apply } && apply.StartsWith(".chezmoiscripts/", StringComparison.Ordinal)))
        {
            var forOs = setting.Apply!.Contains(".ps1", StringComparison.Ordinal) ? TargetOs.Windows : (TargetOs?)null;
            var applies = setting.AppliesTo(os) && setting.AppliesToProfile(profile) && (forOs == TargetOs.Windows) == (os == TargetOs.Windows);
            candidates.Add(new SpecFile(SpecFileGroup.Scripts, setting.Apply, applies, $"{setting.Id} · {SettingFor(setting)}") { Profiles = setting.Profiles });
        }

        // Every machine's fleet file: this one's, and the others' as git knows them (committed or not).
        var host = FleetFile.NormalizeHost(context.Target.Hostname);
        var fleetFiles = await GitAsync(context, ["ls-files", "--cached", "--others", "--exclude-standard", "--", FleetFile.DirectoryName + "/"], ct).ConfigureAwait(false);
        var hosts = (fleetFiles.Ok ? fleetFiles.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [])
            .Select(l => l.Trim().TrimEnd('\r'))
            .Where(l => l.StartsWith(FleetFile.DirectoryName + "/", StringComparison.Ordinal) && l.EndsWith(FleetFile.Extension, StringComparison.Ordinal) && l.Count(c => c == '/') == 1)
            .Select(l => l[(FleetFile.DirectoryName.Length + 1)..^FleetFile.Extension.Length])
            .Where(h => !sameFile.Equals(h, host))
            .Order(StringComparer.Ordinal);
        foreach (var machine in hosts.Prepend(host))
        {
            var mine = sameFile.Equals(machine, host);
            candidates.Add(new SpecFile(SpecFileGroup.Machines, FleetFile.RepoPath(machine), mine, mine ? "this machine" : machine));
        }

        var found = new List<SpecFile>();
        foreach (var file in candidates.DistinctBy(f => f.Path, sameFile))
        {
            if (await context.Transport.ReadFileAsync(FullPath(context, file.Path), ct).ConfigureAwait(false) is not null)
            {
                found.Add(file);
            }
        }

        // hermitcrab.yaml first, then the groups in order; within a group the shared file before the profiles'.
        return [.. found.OrderBy(f => f.Group)];
    }

    /// <summary>Where <paramref name="path"/> (repo-relative) is on the target.</summary>
    public static string FullPath(CheckContext context, string path) => BackendResults.Combine(context.SourceDirectory, path, context.Target);

    /// <summary>The repo's changed files by repo-relative path, as the save step counts them (the fleet file left out);
    /// null when the repo isn't a git repo or git isn't there. Untracked files are listed one by one, not by folder.</summary>
    public static async Task<IReadOnlyDictionary<string, FileChange>?> ChangesAsync(CheckContext context, CancellationToken ct = default)
    {
        var status = await GitAsync(context, ["status", "--porcelain", "--untracked-files=all"], ct).ConfigureAwait(false);
        if (!status.Ok)
        {
            return null;
        }

        var changes = new Dictionary<string, FileChange>(StringComparer.Ordinal);
        foreach (var line in status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 4 || RepoActions.IsFleetFile(line))
            {
                continue;
            }

            var path = line[3..].TrimEnd('\r');
            if (path.IndexOf(" -> ", StringComparison.Ordinal) is var arrow and >= 0)
            {
                path = path[(arrow + 4)..];   // a rename: the file as it's called now
            }

            path = path.Trim('"');
            changes[path] = line[..2] is "??" || line[0] == 'A' ? FileChange.New : FileChange.Modified;
        }

        return changes;
    }

    /// <summary>The lines of <paramref name="path"/> that differ from the last commit: every line when it's new, none
    /// when git can't say.</summary>
    public static async Task<ChangedLines> ChangedLinesAsync(CheckContext context, string path, FileChange change, int lineCount, CancellationToken ct = default)
    {
        if (change == FileChange.New)
        {
            return AllNew(lineCount);
        }

        var diff = await GitAsync(context, ["diff", "HEAD", "--no-color", "--no-ext-diff", "-U0", "--", path], ct).ConfigureAwait(false);
        return diff.Ok ? ParseChangedLines(diff.Stdout) : AllNew(lineCount);
    }

    /// <summary>The changed lines a <c>git diff -U0</c> describes, from its hunk headers.</summary>
    public static ChangedLines ParseChangedLines(string diff)
    {
        var changed = new HashSet<int>();
        var removed = new Dictionary<int, int>();
        foreach (var line in diff.Split('\n'))
        {
            if (!line.StartsWith("@@ -", StringComparison.Ordinal) || line.IndexOf(" @@", 4, StringComparison.Ordinal) is not (var end and > 0))
            {
                continue;
            }

            var ranges = line[3..end].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (ranges.Length != 2 || Range(ranges[0]) is not { } before || Range(ranges[1]) is not { } after)
            {
                continue;
            }

            for (var at = after.Start; at < after.Start + after.Count; at++)
            {
                changed.Add(at);
            }

            // Lines taken out and none put back in their place: a hunk of +n,0 is after line n.
            if (before.Count > after.Count)
            {
                var at = after.Count == 0 ? after.Start + 1 : after.Start + after.Count;
                removed[at] = removed.GetValueOrDefault(at) + before.Count - after.Count;
            }
        }

        return new ChangedLines(changed, removed);

        static (int Start, int Count)? Range(string text)
        {
            var parts = text[1..].Split(',');
            return int.TryParse(parts[0], out var start) && (parts.Length == 1 || int.TryParse(parts[1], out _))
                ? (start, parts.Length == 1 ? 1 : int.Parse(parts[1]))
                : null;
        }
    }

    /// <summary>
    /// The 1-based lines of <paramref name="file"/> (whose text is <paramref name="text"/>) that are
    /// <paramref name="item"/>'s, found with the parser that reads that file: its entry in <c>hermitcrab.yaml</c> up to
    /// the next one, its Brewfile line, its WinGet resource, its <c>[tools]</c> lines in mise's config, or the whole of a
    /// setting's own script. Empty when the file doesn't hold it. An item linked to another OS's package
    /// (<see cref="CatalogItem.Linked"/>) has that package's lines too.
    /// </summary>
    public static IReadOnlyList<int> ItemLines(SpecFile file, string text, CatalogItem item) =>
        item.Linked is { } other
            ? [.. OwnLines(file, text, item).Concat(OwnLines(file, text, other)).Distinct().Order()]
            : OwnLines(file, text, item);

    // The lines of the item itself, not of the other OS's package linked to it.
    private static IReadOnlyList<int> OwnLines(SpecFile file, string text, CatalogItem item)
    {
        var lines = text.Split('\n');
        switch (file.Group)
        {
            case SpecFileGroup.Spec when item.InSpec:
            {
                return SpecLoader.Parse(text).Spec?.Items.FirstOrDefault(i => i.Id == item.Id)?.Location is { } at
                    ? Block(lines, at)
                    : [];
            }

            case SpecFileGroup.Packages when item is { Native: { } native, Item.Backend: { } backend }
                && string.Equals(native.File ?? DefaultFile(backend), file.Path, StringComparison.Ordinal):
            {
                if (backend == PackageBackend.Brew)
                {
                    return BrewfileParser.Parse(text, file.Path).Entries.FirstOrDefault(e => Same(e.Id, item.Id))?.Location is { } brew ? [brew.Line] : [];
                }

                return WingetConfigurationParser.Parse(text).Packages.FirstOrDefault(p => Same(p.PackageId, item.Id)) is { } package
                    ? Block(lines, package.Location)
                    : [];
            }

            case SpecFileGroup.Mise when item.Item.Backend == PackageBackend.Mise:
                return MiseConfigParser.ReadTools(text).FirstOrDefault(t => Same(t.Entry.Id, item.Id)) is { Entry: not null } tool
                    ? [.. Enumerable.Range(tool.FirstLine + 1, tool.EndLine - tool.FirstLine)]
                    : [];

            case SpecFileGroup.Scripts when item.Item is { Kind: ItemKind.Setting, Apply: { } apply } && apply == file.Path:
                return [.. Enumerable.Range(1, lines.Length - (lines[^1].Length == 0 ? 1 : 0))];

            default:
                return [];
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The lines of <paramref name="file"/> (whose text is <paramref name="text"/>) that are for some profiles only, by
    /// 1-based line, beyond what the whole file is for: in <c>hermitcrab.yaml</c> each entry with <c>profiles:</c>, its
    /// lines; in mise's config, read as the source has it (a template, unrendered), the lines inside
    /// <c>{{ if eq .profile "work" }}…{{ end }}</c>. Lines not listed are for whatever the file is for.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<string>> ProfileLines(SpecFile file, string text)
    {
        var lines = text.Split('\n');
        var found = new Dictionary<int, IReadOnlyList<string>>();
        switch (file.Group)
        {
            case SpecFileGroup.Spec:
                foreach (var item in SpecLoader.Parse(text).Spec?.Items ?? [])
                {
                    if (item is { Profiles.Count: > 0, Location: { } at })
                    {
                        foreach (var line in Block(lines, at))
                        {
                            found[line] = item.Profiles;
                        }
                    }
                }

                break;

            case SpecFileGroup.Mise:
                TemplateProfiles(lines, found);
                break;
        }

        return found;
    }

    // A chezmoi template's lines inside an `if` that tests only .profile (eq .profile "a", or'd together): those
    // profiles'. Any other block (if, with, range) leaves the profile it's in as it was; an `else` of a profile's `if`
    // isn't any profile we can name, so its lines are left unmarked. A line of actions alone ({{ end }}) isn't marked,
    // and neither is a block on one line.
    private static void TemplateProfiles(string[] lines, Dictionary<int, IReadOnlyList<string>> found)
    {
        var open = new List<IReadOnlyList<string>?>();
        for (var i = 0; i < lines.Length; i++)
        {
            var actions = TemplateAction().Matches(lines[i]);
            if (open.LastOrDefault(p => p is not null) is { } profiles && TemplateAction().Replace(lines[i], "").Trim().Length > 0)
            {
                found[i + 1] = profiles;
            }

            foreach (Match action in actions)
            {
                var body = action.Groups["body"].Value;
                var word = body.Split([' ', '\t', '('], 2)[0];
                switch (word)
                {
                    case "if":
                        open.Add(ProfileTest(body[2..]));
                        break;
                    case "with" or "range" or "block" or "define":
                        open.Add(null);
                        break;
                    case "else" when open.Count > 0:
                        open[^1] = body.StartsWith("else if ", StringComparison.Ordinal) ? ProfileTest(body["else if ".Length..]) : null;
                        break;
                    case "end" when open.Count > 0:
                        open.RemoveAt(open.Count - 1);
                        break;
                }
            }
        }
    }

    // The profiles a condition made only of eq .profile "a" tests (or'd together) names; null for any other condition.
    private static IReadOnlyList<string>? ProfileTest(string condition)
    {
        var profiles = ProfileEquals().Matches(condition).Select(m => m.Groups["a"].Success ? m.Groups["a"].Value : m.Groups["b"].Value).Distinct().ToList();
        var rest = ProfileEquals().Replace(condition, " ").Replace("or", " ", StringComparison.Ordinal);
        return profiles.Count > 0 && rest.All(c => c is ' ' or '\t' or '(' or ')') ? profiles : null;
    }

    [GeneratedRegex(@"\{\{-?\s*(?<body>(?:[^}""]|""(?:[^""\\]|\\.)*""|\}(?!\}))*?)\s*-?\}\}")]
    private static partial Regex TemplateAction();


    [GeneratedRegex(@"eq\s+(?:\$?\.profile\s+""(?<a>[^""]*)""|""(?<b>[^""]*)""\s+\$?\.profile)")]
    private static partial Regex ProfileEquals();

    // A YAML list entry's lines: from where its mapping starts, on through the lines indented at least as far as its
    // keys (and blank lines and comments between them), less the blank lines and comments that lead into what follows.
    private static List<int> Block(string[] lines, SourceLocation at)
    {
        var indent = at.Column - 1;
        var last = at.Line;
        for (var line = at.Line + 1; line <= lines.Length; line++)
        {
            var text = lines[line - 1].TrimEnd('\r');
            if (text.Trim() is "" or ['#', ..])
            {
                continue;
            }

            if (text.Length - text.TrimStart().Length < indent)
            {
                break;
            }

            last = line;
        }

        return [.. Enumerable.Range(at.Line, last - at.Line + 1)];
    }

    // Each toolchain script's name and the OSes the catalog runs it on, as ToolchainScripts.For writes it.
    private static IEnumerable<(string Name, IReadOnlyList<TargetOs> Oses)> ToolchainScriptOses() =>
        RuntimeCatalog.All.SelectMany(r => r.Installs).Where(i => i.Script is not null)
            .GroupBy(i => i.Script!)
            .Select(g => (g.Key, (IReadOnlyList<TargetOs>)[.. g.SelectMany(i => i.Os).Distinct().Select(OsNamed).OfType<TargetOs>()]));

    private static TargetOs? OsNamed(string name) => name switch
    {
        "macos" => TargetOs.MacOS,
        "linux" => TargetOs.Linux,
        "windows" => TargetOs.Windows,
        _ => null,
    };

    private static string DefaultFile(PackageBackend backend) =>
        backend == PackageBackend.Winget ? Workspace.WingetConfigurationName : Workspace.BrewfileName;

    private static ChangedLines AllNew(int lineCount) =>
        new(Enumerable.Range(1, lineCount).ToHashSet(), new Dictionary<int, int>());

    private static string SettingFor(SpecItem item)
    {
        var oses = item.Os.Count == 0 ? "every OS" : string.Join(" and ", item.Os.Select(RuntimeCatalog.DisplayOs));
        return item.Profiles.Count == 0 ? oses : $"{string.Join(", ", item.Profiles)} profile · {oses}";
    }

    private static string? Relative(string directory, string path)
    {
        var root = directory.TrimEnd('/', '\\');
        return path.StartsWith(root, StringComparison.Ordinal) && path.Length > root.Length + 1
            ? path[(root.Length + 1)..].Replace('\\', '/')
            : null;
    }

    private static Task<CliResult> GitAsync(CheckContext context, IReadOnlyList<string> arguments, CancellationToken ct) =>
        context.Transport.RunAsync(new CommandRequest("git", ["-C", context.SourceDirectory, .. arguments]) { Timeout = TimeSpan.FromSeconds(30) }, ct);
}
