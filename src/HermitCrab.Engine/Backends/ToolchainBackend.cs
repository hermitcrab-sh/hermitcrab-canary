using System.Collections.Concurrent;
using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks toolchains, in two parts.
/// <list type="number">
/// <item><b>The chosen installer</b>, through the tool that owns it: mise's <c>[tools]</c> entry by
/// <see cref="MiseBackend"/>, a WinGet resource by <see cref="WingetBackend"/>, fnm by <c>fnm list</c> (the version
/// installed and <c>default</c>), and a per-user or <c>.pkg</c> install by its probe from the runtime catalog
/// (<c>~/.dotnet/dotnet --list-sdks</c>, <c>pkgutil --pkg-info org.nodejs.node.pkg</c>).</item>
/// <item><b>Every other install</b> of the runtime: Homebrew's formulae and casks, mise's and fnm's copies, the
/// catalog's other installs' probes, and copies on PATH (<c>which -a</c> or <c>where.exe</c>, by where they live).</item>
/// </list>
/// Another install makes an otherwise ok toolchain <b>drifted</b>, and each one is named with how to remove it. Nothing is
/// removed automatically: only a person knows whether something else needs it.
/// </summary>
public sealed class ToolchainBackend : IBackend
{
    /// <summary>A probe asks one binary for its versions, or pkgutil for a receipt.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <summary><c>brew list</c> reads the Cellar; <c>mise ls</c> and <c>fnm list</c> their own directories.</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(60);

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["NO_COLOR"] = "1",
        // Ask the installed Go for its version without switching to or downloading a project's toolchain.
        ["GOTOOLCHAIN"] = "local",
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1",
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    /// <summary>Checks a toolchain mise installs, as it does mise's other tools.</summary>
    public MiseBackend Mise { get; init; } = new();

    /// <summary>Checks a toolchain WinGet installs, as it does the configuration's other packages.</summary>
    public WingetBackend Winget { get; init; } = new();

    public string Name => "toolchain";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Toolchain;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var machine = new Machine(context, ct);
        var os = context.Target.Os;
        var chosen = new Dictionary<CatalogItem, RuntimeInstall>(ReferenceEqualityComparer.Instance);
        foreach (var item in items)
        {
            chosen[item] = RuntimeCatalog.Find(item.Item.Runtime)!.Installer(item.Item, os)!;
        }

        var verdicts = CheckChosenAsync(items, chosen, context, machine, ct);
        var runtimes = items.Select(i => i.Item.Runtime!).Distinct(StringComparer.Ordinal)
            .ToDictionary(r => r, r => FindAllAsync(RuntimeCatalog.Find(r)!, machine), StringComparer.Ordinal);

        var results = new List<ItemResult>();
        foreach (var (item, verdict) in await verdicts.ConfigureAwait(false))
        {
            var runtime = RuntimeCatalog.Find(item.Item.Runtime)!;
            var (found, notes) = await runtimes[runtime.Id].ConfigureAwait(false);
            results.Add(Combine(item, runtime, chosen[item], verdict, found, notes, context.Target));
        }

        return results;
    }

    // ---- The chosen installer ----

    private async Task<IReadOnlyList<(CatalogItem Item, ItemResult Verdict)>> CheckChosenAsync(
        IReadOnlyList<CatalogItem> items, Dictionary<CatalogItem, RuntimeInstall> chosen, CheckContext context, Machine machine, CancellationToken ct)
    {
        // The item stands for its entry in mise's config or the WinGet configuration, which those backends find by its
        // package name: so each is checked as that package, and its verdict handed back to the item.
        async Task<IEnumerable<(CatalogItem, ItemResult)>> Delegate(IBackend backend, Func<CatalogItem, string> name, IReadOnlyList<CatalogItem> group)
        {
            if (group.Count == 0)
            {
                return [];
            }

            var views = new Dictionary<CatalogItem, CatalogItem>(ReferenceEqualityComparer.Instance);
            foreach (var item in group)
            {
                views[new CatalogItem(item.Item with { Id = name(item), Kind = ItemKind.Package }, item.Native) { InSpec = true }] = item;
            }

            var answers = await backend.CheckAsync([.. views.Keys], context, ct).ConfigureAwait(false);
            return answers.Select(a => (views[a.Item], a with { Item = views[a.Item] }));
        }

        var mise = Delegate(Mise, i => i.Native?.Id ?? RuntimeCatalog.Find(i.Item.Runtime)!.MiseTool!,
            [.. items.Where(i => chosen[i].Mise is not null)]);
        var winget = Delegate(Winget, i => chosen[i].WingetFor(i.Item.Version)!,
            [.. items.Where(i => chosen[i].Winget is not null)]);
        var own = items.Where(i => chosen[i] is { Mise: null, Winget: null })
            .Select(async i => (i, await JudgeOwnAsync(i, RuntimeCatalog.Find(i.Item.Runtime)!, chosen[i], machine).ConfigureAwait(false)));

        var verdicts = new List<(CatalogItem, ItemResult)>();
        verdicts.AddRange(await mise.ConfigureAwait(false));
        verdicts.AddRange(await winget.ConfigureAwait(false));
        verdicts.AddRange(await Task.WhenAll(own).ConfigureAwait(false));
        return verdicts;
    }

    private static async Task<ItemResult> JudgeOwnAsync(CatalogItem item, Runtime runtime, RuntimeInstall install, Machine machine)
    {
        if (install.Via == RuntimeCatalog.ViaName(ToolchainInstaller.Fnm))
        {
            return JudgeFnm(item, runtime, await machine.FnmAsync().ConfigureAwait(false));
        }

        if (install.Probe is null)
        {
            return new ItemResult(item, ItemState.CheckFailed, $"HermitCrab has no way to check {install.Owner} yet.");
        }

        return JudgeProbe(item, runtime, install, await machine.ProbeAsync(install.Probe).ConfigureAwait(false), machine.Context.Target);
    }

    internal static ItemResult JudgeFnm(CatalogItem item, Runtime runtime, FnmList fnm)
    {
        var wanted = item.Item.Version!;
        if (fnm.Failure is { } failure)
        {
            return new ItemResult(item, ItemState.CheckFailed, failure);
        }

        var matching = fnm.Versions.Where(v => ToolchainVersions.Matches(v, wanted)).ToList();
        if (matching.Count == 0)
        {
            return new ItemResult(item, ItemState.Missing, fnm.Versions.Count == 0
                ? $"fnm has no {runtime.Name} installed; a fix runs fnm install {wanted}."
                : $"fnm has no {runtime.Name} {wanted} (it has {Join(fnm.Versions.Select(V))}); a fix runs fnm install {wanted}.");
        }

        // Only the machine's default toolchain (marked so, or the only one) is judged on fnm's default as well.
        if (!item.Item.Default)
        {
            return new ItemResult(item, ItemState.Ok, $"Installed by fnm: {V(matching[^1])}.");
        }

        if (fnm.Default is not { } current || !ToolchainVersions.Matches(current, wanted))
        {
            return new ItemResult(item, ItemState.Drifted, fnm.Default is null
                ? $"fnm has {V(matching[^1])}, but no default version; a fix runs fnm default {wanted}."
                : $"fnm has {V(matching[^1])}, but its default is {V(fnm.Default)}; a fix runs fnm default {wanted}.");
        }

        return new ItemResult(item, ItemState.Ok, $"Installed by fnm: {V(current)}, its default.");
    }

    // target is where it's checked: an installer whose own tool an administrator installs once, from an MSI
    // (RuntimeCatalog.MsiFor), waits on one while that tool isn't there and this session isn't elevated. Once it is, the
    // toolchain is the user's.
    internal static ItemResult JudgeProbe(CatalogItem item, Runtime runtime, RuntimeInstall install, ProbeResult probe, TargetInfo? target = null)
    {
        var wanted = item.Item.Version!;
        if (probe.Failure is { } failure)
        {
            return new ItemResult(item, ItemState.CheckFailed, failure);
        }

        if (!probe.Found)
        {
            if (probe.ToolMissing && target is { IsElevated: not true } && RuntimeCatalog.MsiFor(install) is { } msi)
            {
                return new ItemResult(item, ItemState.Missing,
                    $"Not installed: {probe.Absent}. {char.ToUpperInvariant(install.Owner[0])}{install.Owner[1..]} comes from an MSI an administrator installs once, and this session isn't elevated: the detail says what an administrator runs, and then a fix installs {runtime.Name} {wanted}.")
                {
                    Detail = $"As an administrator, in PowerShell:\n{string.Join('\n', msi.AdminCommands)}",
                    NeedsPerson = PersonNeeded.Administrator,
                };
            }

            return new ItemResult(item, ItemState.Missing, $"Not installed: {probe.Absent}.");
        }

        if (probe.Versions.Where(v => ToolchainVersions.Matches(v, wanted)).ToList() is not { Count: > 0 } matching)
        {
            return new ItemResult(item, ItemState.Drifted,
                $"{install.Owner} has {runtime.Name} {Join(probe.Versions)}, not {wanted}; a fix installs {wanted}.");
        }

        return new ItemResult(item, ItemState.Ok, $"Installed by {install.Owner}: {Join(matching)}.");
    }

    // ---- Every install there is ----

    /// <summary>One install of a runtime found on the machine.</summary>
    /// <param name="Key">Whose it is: <c>homebrew</c>, <c>mise</c>, <c>fnm</c>, or an install's place in the catalog.</param>
    /// <param name="Install">It, as the detail shows it.</param>
    internal sealed record Found(string Key, OtherInstall Install);

    private static async Task<(IReadOnlyList<Found> Found, IReadOnlyList<string> Notes)> FindAllAsync(Runtime runtime, Machine machine)
    {
        var target = machine.Context.Target;
        var found = new List<Found>();
        var notes = new List<string>();

        if (target.Os != TargetOs.Windows && (runtime.Brew.Count > 0 || runtime.Casks.Count > 0))
        {
            var homebrew = RuntimeCatalog.Tools["homebrew"];
            foreach (var (casks, patterns) in new[] { (false, runtime.Brew), (true, runtime.Casks) }.Where(p => p.Item2.Count > 0))
            {
                var list = await machine.BrewAsync(casks).ConfigureAwait(false);
                if (list.Failure is not (CliFailure.None or CliFailure.NotStarted))
                {
                    notes.Add($"Couldn't ask Homebrew for its {(casks ? "casks" : "formulae")}: {BackendResults.Why(list, "brew")}");
                    continue;
                }

                foreach (var (name, versions) in BrewList.Parse(list.Stdout).Where(p => patterns.Any(pattern => BrewList.Matches(p.Name, pattern))))
                {
                    found.Add(new("homebrew", new OtherInstall(homebrew.Name, $"{name} {Join(versions)}".Trim(),
                        homebrew.Remove.Replace("{name}", name, StringComparison.Ordinal))));
                }
            }
        }

        // Where mise's copies really are: its .NET's install_path is a link into the one root every SDK shares, which is
        // DOTNET_ROOT when that's set, so ~/.dotnet can be mise's. Whatever lives there is mise's, not another install.
        IReadOnlyList<string> miseRoots = [];
        if (runtime.MiseTool is { } tool)
        {
            var (mise, absent) = await machine.MiseAsync().ConfigureAwait(false);
            if (!absent && mise.Failure is { } failure)
            {
                notes.Add($"Couldn't ask mise for its installs: {failure}");
            }

            var installed = mise.Find(tool).Where(v => v.Installed).ToList();
            foreach (var version in installed.Select(v => v.Version).Distinct())
            {
                found.Add(new("mise", new OtherInstall("mise", $"{tool} {version}", Fill(RuntimeCatalog.Tools["mise"].Remove, tool, version))));
            }

            miseRoots = await machine.ResolveAsync([.. installed.Select(v => v.InstallPath).OfType<string>().Distinct(StringComparer.Ordinal)]).ConfigureAwait(false);
        }

        bool UnderMise(string path) => miseRoots.Any(root => Within(path, root, target));

        if (runtime.Offers(ToolchainInstaller.Fnm))
        {
            var fnm = await machine.FnmAsync().ConfigureAwait(false);
            if (!fnm.Absent && fnm.Failure is { } failure)
            {
                notes.Add($"Couldn't ask fnm for its installs: {failure}");
            }

            foreach (var version in fnm.Versions)
            {
                found.Add(new("fnm", new OtherInstall("fnm", $"{runtime.Command} {V(version)}", Fill(RuntimeCatalog.Tools["fnm"].Remove, "", V(version)))));
            }
        }

        foreach (var install in runtime.Installs.Where(i => i.RunsOn(target.Os) && i.Probe is not null && i.Via is not ("mise" or "fnm")))
        {
            // Its place is mise's root (DOTNET_ROOT=~/.dotnet): what's there is what mise listed above.
            if (install.Paths.Select(p => RuntimeCatalog.Expand(p, target)).Any(place => IsDirectory(place) && miseRoots.Any(root => Within(root, place, target))))
            {
                continue;
            }

            var probe = await machine.ProbeAsync(install.Probe!).ConfigureAwait(false);
            if (probe.Failure is { } failure)
            {
                notes.Add($"Couldn't check for {install.Owner}: {failure}");
            }
            else if (probe.Found)
            {
                // One version's removal names that version; several share one sentence, which removes them all.
                var remove = Fill(install.Remove ?? "", runtime.MiseTool ?? runtime.Id, probe.Versions.Count == 1 ? probe.Versions[0] : "<version>");
                var other = new OtherInstall(install.Owner, Join(probe.Versions), remove);

                // In the .pkg's place, but with no receipt from it: something else put it there (a tarball unpacked by hand).
                if (install.Receipt is { } receipt && await machine.ReceiptsAsync().ConfigureAwait(false) is { } receipts
                    && !receipts.Any(r => r.StartsWith(receipt, StringComparison.Ordinal)))
                {
                    var place = install.Paths.Select(p => RuntimeCatalog.Expand(p, target)).FirstOrDefault(IsDirectory)?.TrimEnd('/', '\\') ?? "";
                    other = new OtherInstall($"something other than {install.Owner}", $"{Join(probe.Versions)} in {place}",
                        $"No pkgutil receipt says {install.Owner} put it there; find out what did before removing {place}.");
                }

                found.Add(new(Key(runtime, install), other));
            }
        }

        // Copies on PATH that none of those accounts for: by where they live, then where their links lead.
        foreach (var (path, resolved) in await machine.PathAsync(runtime.CommandOn(target.Os)).ConfigureAwait(false))
        {
            if (Ignored(runtime, path, target))
            {
                continue;
            }

            var owner = UnderMise(path) || UnderMise(resolved)
                ? ("mise", "mise", Fill(RuntimeCatalog.Tools["mise"].Remove, runtime.MiseTool ?? runtime.Id, "<version>"))
                : OwnerOf(runtime, path, resolved, target);
            if (owner is not null && found.Any(f => f.Key == owner.Value.Key))
            {
                continue;
            }

            found.Add(owner is { } known
                ? new(known.Key, new OtherInstall(known.Name, path, known.Remove))
                : new($"path:{path}", new OtherInstall("an installer HermitCrab doesn't know", path,
                    $"Find out what put {path} there; HermitCrab can't say how it goes.")));
        }

        return (found, notes);
    }

    /// <summary>Whose a copy on PATH is: a directory, or a name ending in <c>*</c>, that prefixes where it is, else
    /// (Homebrew's links in /usr/local/bin) where it leads; a single file only by where it leads, since a link to it may
    /// be anyone's.</summary>
    internal static (string Key, string Name, string Remove)? OwnerOf(Runtime runtime, string path, string resolved, TargetInfo target)
    {
        var owners = RuntimeCatalog.Tools.Select(t => (t.Key, t.Value.Name, t.Value.Paths, t.Value.Remove))
            .Concat(runtime.Installs.Where(i => i.RunsOn(target.Os) && i.Via is not ("mise" or "fnm"))
                .Select(i => (Key: Key(runtime, i), Name: i.Owner, i.Paths, Remove: i.Remove ?? "")))
            .ToList();

        foreach (var candidate in new[] { path, resolved })
        {
            foreach (var (key, name, paths, remove) in owners)
            {
                foreach (var place in paths.Select(p => RuntimeCatalog.Expand(p, target)))
                {
                    var prefix = IsDirectory(place) ? place : place.EndsWith('*') ? place[..^1] : null;
                    if (prefix is not null ? candidate.StartsWith(prefix, Comparison(target)) : candidate == resolved && string.Equals(candidate, place, Comparison(target)))
                    {
                        return (key, name, Fill(remove.Replace("{name}", runtime.Command, StringComparison.Ordinal), runtime.MiseTool ?? runtime.Id, "<version>"));
                    }
                }
            }
        }

        return null;
    }

    private static bool IsDirectory(string place) => place.EndsWith('/') || place.EndsWith('\\');

    // Whether path is directory itself or inside it.
    private static bool Within(string path, string directory, TargetInfo target)
    {
        var separator = target.Os == TargetOs.Windows ? '\\' : '/';
        var dir = directory.TrimEnd('/', '\\') + separator;
        return (path.TrimEnd('/', '\\') + separator).StartsWith(dir, Comparison(target));
    }

    private static bool Ignored(Runtime runtime, string path, TargetInfo target) =>
        runtime.IgnorePaths.Select(p => RuntimeCatalog.Expand(p, target))
            .Any(p => p.EndsWith('/') || p.EndsWith('\\') ? path.StartsWith(p, Comparison(target)) : string.Equals(path, p, Comparison(target)));

    private static StringComparison Comparison(TargetInfo target) =>
        target.Os == TargetOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string Key(Runtime runtime, RuntimeInstall install) =>
        install.Via is "mise" or "fnm" ? install.Via : $"{runtime.Id}#{runtime.Installs.ToList().IndexOf(install)}";

    // ---- Both together ----

    /// <summary>Whether a found install is the chosen one, or keeps its copies where the chosen one does (mise's Rust
    /// is rustup's): then it isn't another install.</summary>
    internal static bool IsChosen(Runtime runtime, RuntimeInstall chosen, string key)
    {
        if (key == Key(runtime, chosen))
        {
            return true;
        }

        var other = runtime.Installs.FirstOrDefault(i => Key(runtime, i) == key);
        return other is not null && (other.SharedWith.Contains(chosen.Via ?? "", StringComparer.Ordinal) || chosen.SharedWith.Contains(other.Via ?? "", StringComparer.Ordinal))
            || chosen.SharedWith.Contains(key, StringComparer.Ordinal);
    }

    internal static ItemResult Combine(
        CatalogItem item, Runtime runtime, RuntimeInstall chosen, ItemResult verdict, IReadOnlyList<Found> found, IReadOnlyList<string> notes, TargetInfo target)
    {
        var others = found.Where(f => !IsChosen(runtime, chosen, f.Key)).Select(f => f.Install).ToList();
        var state = others.Count > 0 && verdict.State is ItemState.Ok or ItemState.Drifted ? ItemState.Drifted : verdict.State;
        var summary = others.Count == 0
            ? verdict.Summary
            : $"{verdict.Summary} Also installed by {Join(others.Select(o => o.Owner).Distinct())}, which HermitCrab leaves alone: the detail says how to remove {(others.Count == 1 ? "it" : "them")}.";

        var detail = new StringBuilder();
        if (verdict.Detail is { Length: > 0 } own)
        {
            detail.Append(own.TrimEnd()).Append("\n\n");
        }

        if (others.Count > 0)
        {
            detail.Append($"Other installs of {runtime.Name} here, beside {chosen.Owner}'s:\n");
            foreach (var other in others)
            {
                detail.Append($"- {other.Owner}: {other.What}\n  remove: {other.Remove}\n");
            }
        }

        foreach (var note in notes)
        {
            detail.Append(note).Append('\n');
        }

        return new ItemResult(item, state, summary)
        {
            Detail = detail.Length > 0 ? detail.ToString().TrimEnd() : null,
            Version = verdict.Version,
            Toolchain = new ToolchainFindings(verdict.State, others),
            NeedsPerson = verdict.NeedsPerson,
        };
    }

    private static string Fill(string remove, string tool, string version) => remove
        .Replace("{tool}", tool, StringComparison.Ordinal)
        .Replace("{version}", version, StringComparison.Ordinal);

    private static string V(string version) => char.IsAsciiDigit(version.FirstOrDefault()) ? "v" + version : version;

    private static string Join(IEnumerable<string> words)
    {
        var all = words.ToList();
        return all.Count <= 1 ? string.Join("", all) : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }

    /// <summary>What the machine says, each asked once however many toolchains need it.</summary>
    private sealed class Machine(CheckContext context, CancellationToken ct)
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _asked = new(StringComparer.Ordinal);

        public CheckContext Context => context;

        private async Task<T> Once<T>(string key, Func<Task<T>> ask) =>
            (T)(await _asked.GetOrAdd(key, _ => new Lazy<Task<object>>(async () => (object)(await ask().ConfigureAwait(false))!)).Value.ConfigureAwait(false));

        public Task<CliResult> BrewAsync(bool casks) => Once($"brew:{casks}", () => ToolLocator.RunAsync(context.Transport, ToolLocator.Brew, brew =>
            new CommandRequest(brew, ["list", casks ? "--cask" : "--formula", "--versions"]) { Environment = QuietEnvironment, Timeout = ListTimeout }, ct));

        // From the home directory, so a project's mise.toml doesn't come into it. Absent: mise isn't here at all.
        public Task<(MiseList List, bool Absent)> MiseAsync() => Once("mise", async () =>
        {
            var run = await ToolLocator.RunAsync(context.Transport, ToolLocator.Mise(context.Target), mise =>
                new CommandRequest(mise, ["ls", "--installed", "--json"])
                {
                    WorkingDirectory = context.Target.HomeDirectory,
                    Environment = QuietEnvironment,
                    Timeout = ListTimeout,
                }, ct).ConfigureAwait(false);
            return (MiseList.Parse(run), run.Failure == CliFailure.NotStarted);
        });

        public Task<FnmList> FnmAsync() => Once("fnm", async () => FnmList.Parse(await ToolLocator.RunAsync(context.Transport, ToolLocator.Fnm(context.Target), fnm =>
            new CommandRequest(fnm, ["list"]) { Environment = QuietEnvironment, Timeout = ListTimeout }, ct).ConfigureAwait(false)));

        public Task<ProbeResult> ProbeAsync(InstallProbe probe)
        {
            var command = probe.Command.Select(c => RuntimeCatalog.Expand(c, context.Target)).ToList();
            return Once("probe:" + string.Join('\u0001', command), async () =>
            {
                Task<CliResult> Run(string executable) => context.Transport.RunAsync(new CommandRequest(executable, command.Skip(1).ToList())
                {
                    Environment = QuietEnvironment,
                    Timeout = ProbeTimeout,
                }, ct);

                var run = await Run(command[0]).ConfigureAwait(false);
                foreach (var alternative in probe.Alternatives)
                {
                    if (run.Failure != CliFailure.NotStarted)
                    {
                        break;
                    }

                    run = await Run(RuntimeCatalog.Expand(alternative, context.Target)).ConfigureAwait(false);
                }

                return ProbeResult.Parse(run, command[0], probe.Pattern);
            });
        }

        /// <summary>The pkgutil receipts on this Mac, or null when pkgutil couldn't say.</summary>
        public Task<IReadOnlyList<string>?> ReceiptsAsync() => Once("receipts", async () =>
        {
            var run = await context.Transport.RunAsync(new CommandRequest("pkgutil", ["--pkgs"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
            return run.Ok ? (IReadOnlyList<string>?)run.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : null;
        });

        /// <summary>Where each of <paramref name="paths"/> leads, following links; a path that can't be followed is itself.</summary>
        public async Task<IReadOnlyList<string>> ResolveAsync(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0)
            {
                return [];
            }

            var request = context.Target.Os == TargetOs.Windows
                ? ShellCommand.For(context.Target, "foreach ($p in @(" + string.Join(", ", paths.Select(p => $"'{p.Replace("'", "''", StringComparison.Ordinal)}'"))
                    + ")) { $i = Get-Item -LiteralPath $p -ErrorAction SilentlyContinue; if ($i -and $i.Target) { $i.Target } else { $p } }")
                : CommandRequest.Of("/bin/sh", ["-c", "for p; do realpath \"$p\" 2>/dev/null || printf '%s\\n' \"$p\"; done", "sh", .. paths]);
            var run = await context.Transport.RunAsync(request with { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
            return run.Ok ? run.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : paths;
        }

        public Task<IReadOnlyList<(string Path, string Resolved)>> PathAsync(string command) => Once("path:" + command, async () =>
        {
            var request = context.Target.Os == TargetOs.Windows
                ? new CommandRequest("where.exe", [command])
                : CommandRequest.Of("/bin/sh", "-c",
                    "which -a \"$1\" | while IFS= read -r p; do printf '%s\\t%s\\n' \"$p\" \"$(realpath \"$p\" 2>/dev/null || printf '%s' \"$p\")\"; done",
                    "sh", command);
            var run = await context.Transport.RunAsync(request with { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
            return run.Ok ? PathLookup.Parse(run.Stdout) : (IReadOnlyList<(string, string)>)[];
        });
    }
}
