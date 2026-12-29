using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine;

/// <summary>
/// One machine and its spec repo, loaded and ready to check: the spec, the catalog merged from the native
/// files, and this machine's fleet state. This is what the CLI and the TUI start from.
///
/// <para>It lives as long as a TUI session, so its fleet state stays current: every write (a check's results,
/// a manual tick) updates <see cref="Context"/>, and writes happen one at a time, so a tick and a check finishing
/// together can't overwrite each other's change to the fleet file.</para>
/// </summary>
public sealed class Workspace
{
    private readonly SemaphoreSlim _fleetGate = new(1, 1);
    private readonly SemaphoreSlim _fixGate = new(1, 1);

    /// <param name="context">What checks and fixes run against.</param>
    /// <param name="items">Every item, from the spec and the native files.</param>
    /// <param name="diagnostics">Warnings from loading: spec warnings, items no native file lists, a native file
    /// that couldn't be read. Errors stop the load, so a loaded workspace has none.</param>
    /// <param name="revision">The spec repo's branch and commit, when it's a git repo.</param>
    /// <param name="checker">The checker <see cref="CheckAsync"/> uses; <see cref="Checker.Default"/> when null.
    /// Tests pass one with scripted backends.</param>
    public Workspace(
        CheckContext context,
        IReadOnlyList<CatalogItem> items,
        IReadOnlyList<SpecDiagnostic> diagnostics,
        SourceRevision? revision = null,
        Checker? checker = null)
    {
        Context = context;
        Items = items;
        Diagnostics = diagnostics;
        Revision = revision;
        _checker = checker ?? Checker.Default();
    }

    private readonly Checker _checker;

    /// <summary>The spec repo's <c>branch@sha</c>, as of loading; null when it isn't a git repo.</summary>
    public SourceRevision? Revision { get; }

    /// <summary>What checks and fixes run against, including this machine's fleet state as last written.</summary>
    public CheckContext Context { get; private set; }

    /// <summary>One item per app: what the status screen lists, checks and records. Another OS's package the Brewfile
    /// links to this OS's isn't one of them; it's that item's <see cref="CatalogItem.Linked"/>.</summary>
    public IReadOnlyList<CatalogItem> Items { get; }

    /// <summary><see cref="Items"/> and the packages linked to them: everything the repo's files list, for what asks
    /// whether the repo has something (a package already listed, an id the spec has).</summary>
    public IReadOnlyList<CatalogItem> AllItems => _all ??= [.. Items, .. Items.Select(i => i.Linked).OfType<CatalogItem>()];

    private IReadOnlyList<CatalogItem>? _all;

    public IReadOnlyList<SpecDiagnostic> Diagnostics { get; }

    /// <summary>This machine's profile, from chezmoi's data; null when it has none.</summary>
    public string? Profile => Context.Profile;

    /// <summary>The profiles the repo's chezmoi config template offers; empty when it has none.</summary>
    public IReadOnlyList<string> RepoProfiles { get; init; } = [];

    /// <summary>The repo has profiles, or this machine has one: whether a profile is worth showing.</summary>
    public bool HasProfiles => RepoProfiles.Count > 0 || Profile is not null || Items.Any(i => i.Item.Profiles.Count > 0);

    public const string BrewfileName = "Brewfile";
    public const string WingetConfigurationName = "configuration.dsc.yaml";

    /// <summary>Load the workspace for <paramref name="transport"/>'s target. <paramref name="sourceDirectory"/> is
    /// the spec repo (chezmoi's source); null asks chezmoi where it is.</summary>
    public static async Task<WorkspaceLoad> LoadAsync(ITransport transport, string? sourceDirectory = null, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var diagnostics = new List<SpecDiagnostic>();

        if (sourceDirectory is null)
        {
            var found = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
                exe => new CommandRequest(exe, ["--no-tty", "source-path"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
            if (!found.Ok || found.Stdout.Trim() is not { Length: > 0 } path)
            {
                return Failed($"Couldn't find the spec repo: {(found.Failure == CliFailure.NotStarted ? "chezmoi isn't installed." : BackendResults.FirstLine(found.Message("chezmoi source-path gave no answer.")))} Pass --source to name it.")
                    with { ChezmoiNotFound = found.Failure == CliFailure.NotStarted };
            }

            sourceDirectory = path;
        }

        // The spec. A repo without one still has native files worth showing, so that's a warning, not an error.
        var specPath = BackendResults.Combine(sourceDirectory, SpecLoader.FileName, target);
        var spec = new MachineSpec([]);
        if (await transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) is { } yaml)
        {
            var loaded = SpecLoader.Parse(yaml, specPath);
            diagnostics.AddRange(loaded.Diagnostics);
            if (loaded.Spec is null)
            {
                return new WorkspaceLoad(null, diagnostics, specPath);
            }

            spec = loaded.Spec;
        }
        else
        {
            diagnostics.Add(Warning($"No {SpecLoader.FileName} in {sourceDirectory}; showing only what the native files list."));
        }

        // This machine's fleet file. An unreadable one stops the load: carrying on would overwrite its ticks.
        var fleet = await FleetFile.LoadAsync(transport, sourceDirectory, ct).ConfigureAwait(false);
        diagnostics.AddRange(fleet.Diagnostics);
        if (fleet.State is null)
        {
            return new WorkspaceLoad(null, diagnostics, fleet.Source);
        }

        // Profiles. A repo without any runs nothing more than it always has.
        var prompt = await Profiles.ReadPromptAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        var repoProfiles = prompt?.Choices ?? [];
        string? profile = null;
        if (prompt is not null || spec.Items.Any(i => i.Profiles.Count > 0))
        {
            var machine = await Profiles.ReadMachineProfileAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
            profile = machine.Profile;
            var offered = repoProfiles.Count > 0 ? $" ({string.Join(", ", repoProfiles)})" : "";
            if (machine.Problem is { } problem)
            {
                diagnostics.Add(Warning($"Couldn't read this machine's profile from chezmoi: {problem} Only what every profile shares is checked."));
            }
            else if (profile is null)
            {
                diagnostics.Add(Warning($"This repo has profiles{offered}, but this machine has none in chezmoi's config, so only what every profile shares is checked. `chezmoi init` asks for one."));
            }
            else if (!Profiles.IsValidName(profile))
            {
                diagnostics.Add(Warning($"This machine's profile, `{Profiles.Printable(profile)}`, can't name a file, so no Brewfile.<profile> is read for it."));
            }
            else if (prompt is not null && !repoProfiles.Contains(profile, StringComparer.Ordinal))
            {
                diagnostics.Add(Warning($"This machine's profile, {Profiles.Printable(profile)}, isn't one the repo's {prompt.Template} offers{offered}."));
            }

            if (prompt is not null)
            {
                foreach (var item in spec.Items)
                {
                    if (item.Profiles.FirstOrDefault(p => !repoProfiles.Contains(p, StringComparer.Ordinal)) is { } unknown)
                    {
                        diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Warning,
                            $"Item `{item.Id}` is for the {unknown} profile, which {prompt.Template} doesn't offer{offered}.", item.Location));
                    }
                }
            }
        }

        var context = new CheckContext(transport, target, sourceDirectory, fleet.State) { Profile = profile };
        var sources = new List<NativeSource>();

        // Read even with no fonts/ when the spec names a font, so it's reported as in neither.
        var fonts = await RepoFonts.ReadAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false)
            ?? (spec.Items.Any(i => i.Kind == ItemKind.Font) ? new NativeSource(NativeSourceKind.Fonts, $"{RepoFonts.DirectoryName}/", []) : null);
        if (fonts is not null)
        {
            sources.Add(fonts);
            diagnostics.AddRange(RepoFonts.Clashes(fonts));
        }

        var (managed, managedFailure) = await ChezmoiBackend.LoadManagedAsync(context, ct).ConfigureAwait(false);
        if (managed is not null)
        {
            // HermitCrab's own files live in the source repo, so unless .chezmoiignore lists them chezmoi copies
            // them into the home directory as dotfiles. Leave them out of the items and say how to stop it.
            var own = managed.Entries.Where(e => IsHermitCrabFile(e.Id)).ToList();
            if (own.Count > 0)
            {
                diagnostics.Add(Warning(
                    $"chezmoi manages HermitCrab's own files as dotfiles ({string.Join(", ", own.Select(e => e.Id))}). " +
                    $"Add {string.Join(", ", HermitCrabFiles)}{(own.Any(e => IsProfileFile(e.Id)) ? ", " + string.Join(", ", ProfileFilePatterns) : "")} and {FleetFile.DirectoryName}/** to .chezmoiignore."));
                managed = managed with { Entries = [.. managed.Entries.Except(own)] };
            }

            // So does fonts/, whose files are never dotfiles once a font is in it.
            var fontFiles = fonts is { Entries.Count: > 0 }
                ? managed.Entries.Where(e => e.Id.StartsWith(RepoFonts.DirectoryName + "/", StringComparison.OrdinalIgnoreCase)).ToList()
                : [];
            if (fontFiles.Count > 0)
            {
                diagnostics.Add(Warning(
                    $"chezmoi copies {RepoFonts.DirectoryName}/ into the home directory as dotfiles, beside installing the fonts in it. Add {RepoFonts.IgnorePattern} to .chezmoiignore."));
                managed = managed with { Entries = [.. managed.Entries.Except(fontFiles)] };
            }

            sources.Add(managed);

            // mise's config is a dotfile, and may be a template: its tools are what chezmoi would write here, so a
            // profile's tools come from the template's own conditions rather than a file of their own.
            if (managed.Entries.Any(e => e.Id == MiseConfigParser.TargetPath))
            {
                var (config, catFailure) = await ChezmoiBackend.CatAsync(context, MiseConfigParser.TargetPath, ct).ConfigureAwait(false);
                if (config is not null)
                {
                    sources.Add(MiseConfigParser.Parse(config));
                }
                else
                {
                    diagnostics.Add(Warning($"mise's tools aren't listed: chezmoi couldn't render ~/{MiseConfigParser.TargetPath}: {catFailure}"));
                }
            }
        }
        else
        {
            diagnostics.Add(Warning($"Dotfiles aren't listed: {managedFailure}"));
        }

        // Both package files are read on every OS: one spec repo serves Macs and Windows boxes, and the other
        // OS's packages then show as "can't check here" rather than vanishing.
        // So are every profile's: another profile's packages show as "can't check here" too.
        await ReadPackagesAsync(BrewfileName, WingetConfigurationName, null).ConfigureAwait(false);
        foreach (var name in ProfileFileProfiles(profile, repoProfiles, spec.Items.SelectMany(i => i.Profiles), target.Os))
        {
            await ReadPackagesAsync(Profiles.BrewfileName(name), Profiles.WingetConfigurationName(name), name).ConfigureAwait(false);
        }

        // A recipe the library hasn't got may be in a newer one: a brand-new machine gets it on its first run.
        if (Library.Updates.LibraryUpdater.Shared is { } updates)
        {
            await updates.FindMissingAsync(spec.Items, ct).ConfigureAwait(false);
        }

        var catalog = ItemCatalog.Build(spec, sources, profile, target.Os);
        diagnostics.AddRange(catalog.Diagnostics);
        var revision = await SourceRevision.ReadAsync(transport, sourceDirectory, ct).ConfigureAwait(false);
        return new WorkspaceLoad(new Workspace(context, catalog.Items, diagnostics, revision) { RepoProfiles = repoProfiles }, diagnostics, specPath);

        async Task ReadPackagesAsync(string brewName, string wingetName, string? forProfile)
        {
            if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, brewName, target), ct).ConfigureAwait(false) is { } brewfile)
            {
                var parsed = BrewfileParser.Parse(brewfile, brewName);
                sources.Add(forProfile is null ? parsed : parsed.ForProfile(forProfile));
            }

            if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, wingetName, target), ct).ConfigureAwait(false) is { } winget)
            {
                var configuration = WingetConfigurationParser.Parse(winget);
                diagnostics.AddRange(configuration.Diagnostics.Select(d => d with { Message = $"{wingetName}: {d.Message}" }));
                var parsed = configuration.ToNativeSource(wingetName);
                sources.Add(forProfile is null ? parsed : parsed.ForProfile(forProfile));
            }
        }

        WorkspaceLoad Failed(string message) =>
            new(null, [new SpecDiagnostic(DiagnosticSeverity.Error, message, null)], sourceDirectory ?? "");
    }

    /// <summary>The profiles whose package files (<c>Brewfile.&lt;profile&gt;</c>) are read: this machine's, the repo's and
    /// the spec's, each once. On a Mac's or Windows' disk Brewfile.Work and Brewfile.work are one file, read once as this
    /// machine's spelling when it's one of them.</summary>
    internal static IEnumerable<string> ProfileFileProfiles(string? profile, IEnumerable<string> repoProfiles, IEnumerable<string> specProfiles, TargetOs os) =>
        new[] { profile }.Concat(repoProfiles).Concat(specProfiles).OfType<string>()
            .Where(Profiles.IsValidName).Distinct(os == TargetOs.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    /// <summary>Record a check's results in this machine's fleet file, unless only the timestamp would change —
    /// so checking repeatedly doesn't leave a commit's worth of noise each time. Returns whether it wrote.</summary>
    public Task<bool> RecordAsync(IEnumerable<ItemResult> results, DateTimeOffset at, CancellationToken ct = default) =>
        UpdateFleetAsync(fleet => fleet.WithResults(results, at), ct);

    /// <summary>Tick a manual step or wish as done on this machine, today, and save the fleet file.</summary>
    public Task<bool> TickAsync(string id, DateOnly on, CancellationToken ct = default)
    {
        RequireManual(id);
        return UpdateFleetAsync(fleet => fleet.Tick(id, on), ct);
    }

    /// <summary>Clear a manual step's or wish's tick on this machine, and save the fleet file.</summary>
    public Task<bool> UntickAsync(string id, CancellationToken ct = default)
    {
        RequireManual(id);
        return UpdateFleetAsync(fleet => fleet.Untick(id), ct);
    }

    /// <summary>Leave a package that isn't in the setup out of "not in setup" on this machine, or bring it back
    /// (<paramref name="leave"/> false), and save the fleet file. <paramref name="key"/> is <c>NotInSetup.KeyOf</c>'s.</summary>
    public Task<bool> SetLeftOutAsync(string key, bool leave, CancellationToken ct = default) =>
        UpdateFleetAsync(fleet => leave ? fleet.LeaveOut(key) : fleet.BringBack(key), ct);

    /// <summary>Say which tools are turned off (Settings › Backends). Later checks and fixes honour it; recheck the
    /// items it changes to show them.</summary>
    public async Task SetDisabledBackendsAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Context = Context with { DisabledBackends = names.ToHashSet(StringComparer.OrdinalIgnoreCase) };
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    /// <summary>Commit this machine's fleet file to the spec repo, and only that file: anything else staged stays
    /// staged. Never pushes. A failure is reported rather than thrown, because the file is saved either way.</summary>
    public async Task<FleetCommit> CommitFleetAsync(string message, CancellationToken ct = default)
    {
        var file = FleetFile.RepoPath(FleetFile.NormalizeHost(Context.Target.Hostname));
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var added = await GitAsync(["add", "--", file], ct).ConfigureAwait(false);
            if (!added.Ok)
            {
                return new FleetCommit(false, BackendResults.FirstLine(added.Message("git add failed.")));
            }

            var status = await GitAsync(["status", "--porcelain", "--", file], ct).ConfigureAwait(false);
            if (status.Ok && status.Stdout.Trim().Length == 0)
            {
                return new FleetCommit(false, null);   // already committed as it stands
            }

            var committed = await GitAsync(["commit", "-m", message, "--only", "--", file], ct).ConfigureAwait(false);
            return committed.Ok
                ? new FleetCommit(true, null)
                : new FleetCommit(false, BackendResults.FirstLine(committed.Message("git commit failed.")));
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    private Task<CliResult> GitAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        Context.Transport.RunAsync(
            new CommandRequest("git", ["-C", Context.SourceDirectory, .. arguments]) { Timeout = TimeSpan.FromSeconds(30) }, ct);

    /// <summary>Check <paramref name="items"/> (all of them when null) against this workspace as it is now,
    /// streaming results as they arrive. "As it is now" matters: a manual step ticked a moment ago rechecks as
    /// ok, because the check reads the current fleet state, not the one loaded at startup.</summary>
    public IAsyncEnumerable<ItemResult> CheckAsync(IEnumerable<CatalogItem>? items = null, CancellationToken ct = default) =>
        _checker.CheckAsync(items?.ToList() ?? Items, Context, ct);

    /// <summary>
    /// Apply a fix plan, one fix at a time: a second fix asked for while one runs waits for it, because two
    /// <c>chezmoi apply</c> runs must never overlap (they share chezmoi's state file and the user's dotfiles).
    /// <paramref name="onOutputLine"/> gets every line chezmoi and its scripts print, as they print it.
    /// </summary>
    public async Task<FixOutcome> ApplyFixAsync(FixPlan plan, Action<string>? onOutputLine = null, CancellationToken ct = default)
    {
        await _fixGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await new Fixer().ApplyAsync(plan, Context, onOutputLine, ct).ConfigureAwait(false);
        }
        finally
        {
            _fixGate.Release();
        }
    }

    /// <summary>The item's last recorded result and when, from the fleet file: what a "can't check here" item
    /// shows as its last local result.</summary>
    public (ItemState State, DateTimeOffset? At)? LastResult(string id) => Context.Fleet.LastResult(id);

    // Read, change and write the fleet file as one step, and keep Context in step with what's on disk.
    private async Task<bool> UpdateFleetAsync(Func<FleetState, FleetState> change, CancellationToken ct)
    {
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = Context.Fleet;
            var updated = change(current);
            if (updated.SameAs(current))
            {
                return false;
            }

            await FleetFile.SaveAsync(Context.Transport, Context.SourceDirectory, updated, ct).ConfigureAwait(false);
            Context = Context with { Fleet = updated };
            return true;
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    private void RequireManual(string id)
    {
        if (!Items.Any(i => i.Id == id && i.Kind is ItemKind.Manual or ItemKind.Wish))
        {
            throw new InvalidOperationException($"`{id}` isn't a manual step or wish, so it can't be ticked.");
        }
    }

    private static readonly string[] HermitCrabFiles = [SpecLoader.FileName, BrewfileName, WingetConfigurationName];

    /// <summary>The <c>.chezmoiignore</c> patterns for the profiles' package files.</summary>
    public static readonly IReadOnlyList<string> ProfileFilePatterns = [BrewfileName + ".*", "configuration.*.dsc.yaml"];

    private static bool IsProfileFile(string path) =>
        !path.Contains('/')
        && (path.StartsWith(BrewfileName + ".", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("configuration.", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".dsc.yaml", StringComparison.OrdinalIgnoreCase) && path.Length > "configuration.dsc.yaml".Length);

    private static bool IsHermitCrabFile(string path) =>
        HermitCrabFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
        || IsProfileFile(path)
        || path.StartsWith(FleetFile.DirectoryName + "/", StringComparison.OrdinalIgnoreCase);

    private static SpecDiagnostic Warning(string message) => new(DiagnosticSeverity.Warning, message, null);
}

/// <summary>A workspace, or why there isn't one. <see cref="Source"/> names the file the diagnostics are about.</summary>
public sealed record WorkspaceLoad(Workspace? Workspace, IReadOnlyList<SpecDiagnostic> Diagnostics, string Source)
{
    /// <summary>It failed because chezmoi couldn't be started to say where the spec repo is.</summary>
    public bool ChezmoiNotFound { get; init; }
}

/// <summary>What committing the fleet file did.</summary>
/// <param name="Committed">A commit was made. False with no <paramref name="Problem"/> means there was nothing to commit.</param>
/// <param name="Problem">Why it couldn't be committed, in git's words.</param>
public sealed record FleetCommit(bool Committed, string? Problem);

/// <summary>Where the spec repo is in git: what the status bar shows as <c>main@4f2a1c</c>.</summary>
/// <param name="Branch">The checked-out branch; null when HEAD is detached.</param>
/// <param name="Sha">The short commit id.</param>
public sealed record SourceRevision(string? Branch, string Sha)
{
    /// <inheritdoc/>
    public override string ToString() => Branch is null ? Sha : $"{Branch}@{Sha}";

    /// <summary>Ask git, through the transport; null when the directory isn't a git repo or git isn't there.</summary>
    public static async Task<SourceRevision?> ReadAsync(ITransport transport, string directory, CancellationToken ct = default)
    {
        var sha = await transport.RunAsync(
            new CommandRequest("git", ["-C", directory, "rev-parse", "--short", "HEAD"]) { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        if (!sha.Ok || sha.Stdout.Trim() is not { Length: > 0 } id)
        {
            return null;
        }

        var branch = await transport.RunAsync(
            new CommandRequest("git", ["-C", directory, "branch", "--show-current"]) { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        return new SourceRevision(branch.Ok && branch.Stdout.Trim() is { Length: > 0 } name ? name : null, id);
    }
}
