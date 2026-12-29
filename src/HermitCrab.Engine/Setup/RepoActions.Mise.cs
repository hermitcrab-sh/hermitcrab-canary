using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What installing mise adds to one file of the spec repo.</summary>
/// <param name="File">The file, as the repo names it: <c>Brewfile</c>, <c>.chezmoiscripts/…</c>.</param>
/// <param name="Line">The line it gets (<c>brew "mise"</c>), or what the new file is.</param>
/// <param name="Replaces">The file is a script an earlier HermitCrab wrote, which this replaces: <paramref name="Line"/>
/// says with what.</param>
public sealed record MiseAddition(string File, string Line, bool Replaces = false);

/// <summary>What Install mise would do, worked out before anything is written.</summary>
/// <param name="Additions">What goes into the spec repo; none when mise is in it already.</param>
/// <param name="Commands">What then runs in the terminal, as a person would type it.</param>
/// <param name="Problem">Why it can't, in a sentence; null when it can.</param>
public sealed record MiseOffer(IReadOnlyList<MiseAddition> Additions, IReadOnlyList<string> Commands, string? Problem)
{
    /// <summary>The spec has mise already, so only the install is left.</summary>
    public bool InSpec => Additions.Count == 0;
}

public sealed partial class RepoActions
{
    /// <summary>What adding mise to the spec and installing it would do, without doing any of it.</summary>
    public async Task<MiseOffer> OfferMiseAsync(CancellationToken ct = default)
    {
        var (writes, problem, replaced) = await MiseWritesAsync(ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new MiseOffer([], [], problem);
        }

        var additions = new List<MiseAddition>();
        foreach (var (path, text) in writes)
        {
            if (path == replaced)
            {
                additions.Add(new MiseAddition(Relative(path), ReplacedLine, Replaces: true));
                continue;
            }

            var before = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            var added = (before is not null && text.StartsWith(before, StringComparison.Ordinal) ? text[before.Length..] : text).Trim();
            var file = Relative(path);
            additions.Add(new MiseAddition(file, !added.Contains('\n') ? added
                : file.StartsWith(".chezmoiscripts/", StringComparison.Ordinal) ? "a new chezmoi script that installs it" : "a new file"));
        }

        var commands = await MiseCommandsAsync(writes, ct).ConfigureAwait(false);
        return commands.Count == 0
            ? new MiseOffer([], [], "No chezmoi script in the spec repo would install mise here, so there's nothing to run.")
            : new MiseOffer(additions, commands, null);
    }

    /// <summary>Put mise in the spec, as adding a toolchain through it does (<see cref="AddToolPackageAsync"/>): in this
    /// OS's package file, and on Windows the script that installs it, with a mise config for that script to render
    /// from. Nothing already there is changed; with mise in the spec already, nothing is written.</summary>
    public async Task<SetupResult> AddMiseAsync(CancellationToken ct = default)
    {
        var (writes, problem, replaced) = await MiseWritesAsync(ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        var added = writes.Where(w => w.Path != replaced).Select(w => Relative(w.Path)).ToList();
        var said = new List<string>();
        if (added.Count > 0)
        {
            said.Add($"Added mise to the spec: {string.Join(", ", added)}.");
        }

        if (replaced is not null)
        {
            said.Add($"Replaced {Relative(replaced)}, {ReplacedLine}. It isn't committed: save the repo to keep it.");
        }

        return new SetupResult(null, said.Count == 0 ? "mise is in the spec already." : string.Join(" ", said));
    }

    // What an earlier HermitCrab's Windows mise script is replaced with, for the offer and the summary.
    private const string ReplacedLine = "an earlier HermitCrab's script; the current one also finds mise where WinGet puts it without an administrator";

    // Replaced: the Windows mise script, when it is exactly one an earlier HermitCrab wrote and so gets the current one.
    private async Task<(List<(string Path, string Text)> Writes, string? Problem, string? Replaced)> MiseWritesAsync(CancellationToken ct)
    {
        var writes = new List<(string, string)>();
        var also = new List<string>();
        var problem = await AddToolPackageAsync(RuntimeCatalog.Tools["mise"], writes, also, ct).ConfigureAwait(false);

        // A Brewfile with no script that runs brew bundle would list mise and install nothing: it gets the script a new
        // Brewfile gets, and its ignore line.
        if (problem is null && Context.Target.Os != TargetOs.Windows
            && (await MiseInstall.PlanAsync(Context, ct).ConfigureAwait(false)).Refused.Any(r => r.Summary.Contains("`brew bundle`", StringComparison.Ordinal)))
        {
            await AddNewAsync(RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.BrewfileName, writes, ct).ConfigureAwait(false);
        }

        // On Windows mise isn't in the WinGet configuration (InstallTool.WingetByScript): mise's own script installs it,
        // and that script renders only beside a mise config.
        string? replaced = null;
        if (problem is null && Context.Target.Os == TargetOs.Windows)
        {
            problem = await AddMiseScriptAsync(writes, also, ct).ConfigureAwait(false);
            replaced = problem is null ? await ReplaceEarlierMiseScriptAsync(writes, ct).ConfigureAwait(false) : null;
        }

        return (writes, problem, replaced);
    }

    // An earlier HermitCrab's Windows mise script looked for mise only where it had put it, and fails on a machine where
    // WinGet couldn't link mise into its Links folder. Exactly that text is HermitCrab's own, so it gets the current one;
    // a script a person changed is theirs, and is left (MiseInstall still tries once more with a new shell's PATH).
    private async Task<string?> ReplaceEarlierMiseScriptAsync(List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, RepoSetup.MiseScriptName + ".ps1.tmpl", Context.Target);
        if (Pending(writes, path) is not null
            || await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not { } text
            || !RepoSetup.IsEarlierMiseWindowsScript(text))
        {
            return null;
        }

        Put(writes, path, RepoSetup.Lf(RepoSetup.MiseWindowsScript));
        return path;
    }

    private async Task<string?> AddMiseScriptAsync(List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var source = await MiseConfigSourceAsync(ct).ConfigureAwait(false);
        foreach (var candidate in MiseConfigSources.Where(_ => source is null))
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.SourceDirectory, candidate, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                source = candidate;
            }
        }

        // mise's script renders beside a plain or template config only (RepoSetup.MiseConfigSource): beside an encrypted one
        // it would render empty, and chezmoi would run nothing.
        if (source?.Contains("encrypted_", StringComparison.Ordinal) == true)
        {
            return "mise's config is encrypted in the spec repo, and mise's install script can't render beside an encrypted config, so it would never run. Install mise with winget install jdx.mise instead.";
        }

        if (source is null)
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                return $"~/{MiseConfigParser.TargetPath} is on this machine but not in the spec repo. Add it first (chezmoi add ~/{MiseConfigParser.TargetPath}), then install mise.";
            }

            writes.Add((BackendResults.Combine(Context.SourceDirectory, "dot_config/mise/config.toml", Context.Target), "[tools]\n"));
            also.Add(MiseConfigName);
        }

        return await AddScriptsAsync(
            [(RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript), (RepoSetup.MiseScriptName + ".ps1.tmpl", RepoSetup.MiseWindowsScript)],
            writes, also, ct).ConfigureAwait(false);
    }

    // The fix of mise's one item, as the terminal will run it. A script this adds isn't chezmoi's yet, so the fixer can't
    // find it: it's new, so it has never run, and applying its target is the whole of it.
    private async Task<IReadOnlyList<string>> MiseCommandsAsync(List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var plan = await MiseInstall.PlanAsync(Context, ct).ConfigureAwait(false);
        if (!plan.IsEmpty)
        {
            return [.. plan.Actions.SelectMany(a => Fixer.Commands(a, Context))];
        }

        var windows = Context.Target.Os == TargetOs.Windows;
        var targets = writes
            .Select(w => ChezmoiScript.FromSourcePath(Relative(w.Path)))
            .OfType<ChezmoiScript>()
            .Where(s => s.TargetName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) == windows)
            .Select(s => BackendResults.Combine(Context.Target.HomeDirectory, s.TargetName, Context.Target))
            .ToList();
        var commands = targets.SelectMany(t => Fixer.Commands(new FixAction("", t, [], []), Context)).ToList();
        if (windows && targets.Count > 0)
        {
            // As the fixer plans mise's config: with the folders above it that aren't there yet.
            var config = new FixAction("", BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target), [], [])
            {
                Folders = await Fixer.MissingFoldersAsync(MiseConfigParser.TargetPath, Context, ct).ConfigureAwait(false),
            };
            commands.InsertRange(0, Fixer.Commands(config, Context));
        }

        return commands;
    }

    private string Relative(string path) =>
        path.StartsWith(Context.SourceDirectory, StringComparison.Ordinal) ? path[Context.SourceDirectory.Length..].TrimStart('/', '\\').Replace('\\', '/') : path;
}
