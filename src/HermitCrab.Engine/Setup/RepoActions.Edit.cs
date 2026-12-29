using System.Globalization;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What an edit asks an item to be, field by field, as the form holds it: what it has now unless the person
/// changed it. <see cref="ItemEditor.Current"/> is the item as it is; the editor works out what differs.</summary>
public sealed record ItemEdit
{
    /// <summary>Its note in <c>hermitcrab.yaml</c>; empty for none.</summary>
    public string Note { get; init; } = "";

    /// <summary>A brew or WinGet package's setup stage; null for none.</summary>
    public int? Stage { get; init; }

    /// <summary>A package's profile, whose file lists it; null for every machine (the shared file).</summary>
    public string? Profile { get; init; }

    /// <summary>A package's OSes among those its package manager runs on (<see cref="ItemEditor.OwnOs"/>); empty for
    /// all of them.</summary>
    public IReadOnlyList<TargetOs> Os { get; init; } = [];

    /// <summary>Another OS's package is marked as having no version for this OS (<see cref="Counterparts"/>).</summary>
    public bool NoneHere { get; init; }

    /// <summary>A mise tool's version, a WinGet package's pin (empty for none), or a toolchain's version.</summary>
    public string Version { get; init; } = "";

    /// <summary>The other OS's package it's linked to, as its own file names it (<c>Amazon.AWSCLI</c>, <c>awscli</c>);
    /// empty for none.</summary>
    public string Link { get; init; } = "";

    /// <summary>A toolchain's id, which follows its version when it was the one suggested for it (<c>dotnet-10</c>).</summary>
    public string Id { get; init; } = "";

    /// <summary>A toolchain's installer and, where it has several, which of them.</summary>
    public ToolchainInstaller? Via { get; init; }

    public string? Installer { get; init; }

    /// <summary>A toolchain through fnm: the one fnm defaults to.</summary>
    public bool Default { get; init; }

    /// <summary>A setting's check command.</summary>
    public string Check { get; init; } = "";

    /// <summary>A folder item's path on Windows.</summary>
    public string Path { get; init; } = "";

    /// <summary>A package's library recipe (<c>recipe: tailscale@1</c>); null for none.</summary>
    public LibraryRef? Recipe { get; init; }
}

/// <summary>Which version an edit can change: none, a mise tool's, a WinGet package's pin, or a toolchain's.</summary>
public enum EditVersion
{
    None,
    Mise,
    Winget,
    Toolchain,
}

/// <summary>One file an edit writes: its name as a person reads it, its path, and what it held when the edit was worked
/// out (null when it's new) and will hold.</summary>
public sealed record EditWrite(string File, string Path, string? Before, string After);

/// <summary>An edit worked out and read back, not written: each file's new text, and what changes in which file in a
/// person's words (<c>Brewfile.work: adds brew "jq"</c>). No writes and no problem means nothing changes.</summary>
public sealed record EditPlan(IReadOnlyList<EditWrite> Writes, IReadOnlyList<string> Changes, string? Problem)
{
    /// <summary>The item's id once it's saved: a toolchain's may change with its version.</summary>
    public string Id { get; init; } = "";

    /// <summary>Saving writes nothing: the form holds what the item has.</summary>
    public bool IsEmpty => Problem is null && Writes.Count == 0;

    internal static EditPlan Refused(string problem) => new([], [], problem);
}

/// <summary>
/// An edit of one item already in the spec repo (<see cref="RepoActions.BeginEditAsync"/>): what the form can change
/// for it, and each file's text when it opened. <see cref="PlanAsync"/> works out every file's new text and reads each
/// back, refusing anything that would change more than this item; <see cref="SaveAsync"/> writes every file or none, and
/// none when one changed on disk since the form opened. Nothing is installed or committed.
/// </summary>
public sealed class ItemEditor
{
    private readonly RepoActions _actions;

    internal ItemEditor(RepoActions actions, CatalogItem item, ItemEdit current, IReadOnlyDictionary<string, string?> snapshot)
    {
        _actions = actions;
        Item = item;
        Current = current;
        Snapshot = snapshot;
    }

    public CatalogItem Item { get; }

    /// <summary>The item as it is, as the form starts.</summary>
    public ItemEdit Current { get; }

    /// <summary>Why it can't be edited here at all; null when it can.</summary>
    public string? Refusal { get; init; }

    /// <summary>The file to open instead, relative to the repo, when one is the way to change it (a dotfile, a template,
    /// a Brewfile line that goes on past its line); null for none.</summary>
    public string? OpenInstead { get; init; }

    /// <summary>Where a package can be moved: the shared file and the profiles' (<see cref="RepoActions.PackageDestinationsAsync"/>).
    /// Empty when it can't be moved; <see cref="ForNote"/> says why.</summary>
    public IReadOnlyList<PackageDestination> Destinations { get; init; } = [];

    /// <summary>Why a package's file can't change here, for the form; null when it can, or there's nothing to choose.</summary>
    public string? ForNote { get; init; }

    /// <summary>The OSes a package's package manager installs it on: macOS and Linux for a formula, all three for mise.
    /// The form offers an OS row only when there's more than one and <see cref="OsNote"/> is null.</summary>
    public IReadOnlyList<TargetOs> OwnOs { get; init; } = [];

    /// <summary>Why its OSes aren't changed here; null when they can be.</summary>
    public string? OsNote { get; init; }

    /// <summary>The OSes can be chosen on the form.</summary>
    public bool ChoosesOs => OwnOs.Count > 1 && OsNote is null;

    public EditVersion Version { get; init; }

    /// <summary>Why there's no version to change, or where it is: a Brewfile has none.</summary>
    public string? VersionNote { get; init; }

    /// <summary>The version is the linked WinGet package's (a Homebrew package's pair), for Windows.</summary>
    public bool VersionIsLinked { get; init; }

    /// <summary>A package can be linked to another OS's: a Homebrew formula or cask, or a WinGet package.</summary>
    public bool CanLink { get; init; }

    /// <summary>What the link names: "WinGet id" or "Homebrew name".</summary>
    public string? LinkWhat { get; init; }

    /// <summary>Another OS's package: it can be marked as having no version for this OS.</summary>
    public bool CanMarkNone { get; init; }

    /// <summary>A brew or WinGet package can have a setup stage.</summary>
    public bool HasStage { get; init; }

    /// <summary>The recipe the form's recipe row is for: the one the package names, or for one that names none, the newest
    /// that fits it (<see cref="RecipeMatch.For(CatalogItem, LibraryFile?)"/>). Null when there's no row:
    /// no recipe fits it.</summary>
    public Recipe? Recipe { get; init; }

    /// <summary>The package has its own <c>setup-check</c> or <c>setup-launch</c>, which win over a recipe's: the row says so,
    /// and the edit never takes them out.</summary>
    public bool HasOwnSetup { get; init; }

    /// <summary>A setting's check can change: not one from the library, whose check is what Undo relies on.</summary>
    public bool CanEditCheck { get; init; }

    /// <summary>Why a setting's check stays as it is.</summary>
    public string? CheckNote { get; init; }

    /// <summary>A toolchain for another OS (<c>os: [windows]</c> on a Mac): its installer is chosen there.</summary>
    public bool ChoosesInstaller { get; init; }

    /// <summary>The files it may write, by name, for the form to say.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Each file's text when the form opened (null: not there), which saving checks it still has.</summary>
    internal IReadOnlyDictionary<string, string?> Snapshot { get; }

    /// <summary>Work out <paramref name="edit"/>: every file's new text, read back, and what changes where. Nothing is
    /// written.</summary>
    public Task<EditPlan> PlanAsync(ItemEdit edit, CancellationToken ct = default) => _actions.PlanEditAsync(this, edit, ct);

    /// <summary>Write <paramref name="plan"/>: every file or none. Refused when a file it reads changed on disk since
    /// the form opened, or since the plan was worked out. A plan with nothing in it writes nothing and says so.</summary>
    public Task<SetupResult> SaveAsync(EditPlan plan, CancellationToken ct = default) => _actions.SaveEditAsync(this, plan, ct);
}

public sealed partial class RepoActions
{
    private static readonly TargetOs[] EveryOs = [TargetOs.MacOS, TargetOs.Windows, TargetOs.Linux];

    /// <summary>
    /// Open an edit of <paramref name="item"/>: what it has now, what the form can change for it, and the text of every
    /// file it might write. A dotfile isn't edited here (it's its file), nor an item whose lines HermitCrab can't read
    /// back exactly: a Brewfile line that goes on past its line, mise's config as a template or encrypted. Those say why,
    /// and name the file to open instead.
    /// </summary>
    public async Task<ItemEditor> BeginEditAsync(CatalogItem item, CancellationToken ct = default)
    {
        var snapshot = new Dictionary<string, string?>(StringComparer.Ordinal);
        async Task<string?> Read(string path)
        {
            if (!snapshot.TryGetValue(path, out var text))
            {
                text = snapshot[path] = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            }

            return text;
        }

        ItemEditor Refuse(string why, string? open = null) => new(this, item, new ItemEdit(), snapshot) { Refusal = why, OpenInstead = open };

        if (item.Kind == ItemKind.Dotfile)
        {
            var source = item.Native is { } managed ? await SourcePathAsync(managed.Id, ct).ConfigureAwait(false) : null;
            return Refuse($"A dotfile is its own file, so it isn't edited here.{(source is null ? " Open it with chezmoi edit." : " Open it in the Spec view, where e opens your editor.")}", source);
        }

        if (!item.InSpec && item.Native is null)
        {
            return Refuse($"{item.Id} isn't in the spec repo.");
        }

        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var specText = await Read(specPath) ?? "items: []\n";
        if (SpecLoader.Parse(specText, specPath) is not { Spec: { } spec } parsed || parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return Refuse($"{SpecLoader.FileName} has errors, so nothing in it can be edited safely; fix it first.", SpecLoader.FileName);
        }

        var entry = item.InSpec ? spec.Items.FirstOrDefault(i => string.Equals(i.Id, item.Id, StringComparison.Ordinal)) : null;
        var current = new ItemEdit { Note = entry?.Note ?? "", Stage = entry?.Stage, Id = item.Id };
        return item.Kind switch
        {
            ItemKind.Package => await BeginPackageAsync(item, entry, current, snapshot, Read, Refuse, ct).ConfigureAwait(false),
            ItemKind.Toolchain => await BeginToolchainAsync(item, entry!, current, snapshot, Read, Refuse, ct).ConfigureAwait(false),
            ItemKind.Setting => new ItemEditor(this, item, current with { Check = entry!.Check ?? "" }, snapshot)
            {
                CanEditCheck = entry.Tweak is null,
                CheckNote = entry.Tweak is null ? null : "It's from the settings library, whose check is what undoing it relies on, so its check stays.",
                Files = [SpecLoader.FileName],
            },
            ItemKind.Folder => new ItemEditor(this, item, current with { Path = entry!.Path ?? "" }, snapshot) { Files = [SpecLoader.FileName] },
            _ => new ItemEditor(this, item, current, snapshot) { Files = [SpecLoader.FileName] },
        };
    }

    private async Task<ItemEditor> BeginPackageAsync(CatalogItem item, SpecItem? entry, ItemEdit current, Dictionary<string, string?> snapshot,
        Func<string, Task<string?>> read, Func<string, string?, ItemEditor> refuse, CancellationToken ct)
    {
        var backend = item.Item.Backend ?? PackageBackend.Brew;
        var native = item.Native;
        var files = new List<string> { SpecLoader.FileName };
        if (native is not null && backend != PackageBackend.Mise)
        {
            var file = native.File ?? SharedFile(backend);
            files.Add(file);
            if (backend == PackageBackend.Brew && await read(RepoPath(file)) is { } brewfile && GoesOn(brewfile, native))
            {
                return refuse($"{EntryOf(item)} goes on past its line in {Label(file)}, so it isn't edited here; edit it there.", file);
            }
        }

        if (backend == PackageBackend.Mise)
        {
            if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source)
            {
                return refuse($"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo, so {item.Id} isn't edited here.", null);
            }

            var relative = Relative(source);
            if (source.Contains("encrypted_", StringComparison.Ordinal) || source.EndsWith(".tmpl", StringComparison.Ordinal))
            {
                return refuse($"mise's config is {(source.Contains("encrypted_", StringComparison.Ordinal) ? "encrypted" : "a template")} in the spec repo, so what it lists isn't edited here; edit {relative} instead.", relative);
            }

            snapshot[source] = await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false);
            files.Add(MiseConfigName);
        }

        var linked = item.Linked;
        if (linked?.Native is { } other)
        {
            var file = other.File ?? SharedFile(linked.Item.Backend ?? PackageBackend.Brew);
            files.Add(file);
            if (linked.Item.Backend == PackageBackend.Brew && await read(RepoPath(file)) is { } brewfile && GoesOn(brewfile, other))
            {
                return refuse($"{EntryOf(linked)} goes on past its line in {Label(file)}, so {item.Id} isn't edited here; edit it there.", file);
            }
        }

        // Its file: one of the shared one and the profiles', when one file lists it and hermitcrab.yaml doesn't name its
        // profiles itself.
        IReadOnlyList<PackageDestination> destinations = [];
        string? forNote = null;
        if (native is not null && backend != PackageBackend.Mise && Ref(item) is { } package)
        {
            var listedIn = await ListingFilesAsync(backend, native, read).ConfigureAwait(false);
            var options = await PackageDestinationsAsync(package, ct).ConfigureAwait(false);
            foreach (var option in options)
            {
                await read(RepoPath(option.File));
            }

            if (linked?.Native is { } pair && linked.Item.Backend is { } pairBackend)
            {
                foreach (var option in await PackageDestinationsAsync(new PackageRef(pairBackend == PackageBackend.Winget ? PackageSourceKind.Winget : PackageSourceKind.BrewFormula, pair.Id), ct).ConfigureAwait(false))
                {
                    await read(RepoPath(option.File));
                }
            }

            forNote = entry is { Profiles.Count: > 0 } ? $"{SpecLoader.FileName} names its profiles itself (profiles: [{string.Join(", ", entry.Profiles)}]); change them there."
                : listedIn.Count > 1 ? $"{string.Join(" and ", listedIn)} both list it, so it stays where it is; take it out of one first."
                : linked?.Native is { } pairNative && pairNative.Profile != native.Profile
                    ? $"It and {linked.Id} are in different profiles' files, so neither moves here."
                : null;
            destinations = forNote is null && options.Count > 1 ? options : [];
        }

        // Its OSes: those its package manager runs on, as hermitcrab.yaml limits them.
        var own = OwnOs(backend, native?.Subtype);
        var written = entry?.Os ?? [];
        var chosen = written.Count == 0 ? own : [.. own.Where(written.Contains)];
        var foreign = Counterparts.Of(item, TargetOs) is not null;
        var osNote = own.Count <= 1 ? null
            : entry is null && item.Item.Os.Count > 0 || backend == PackageBackend.Mise && native is { Os.Count: > 0 } && written.Count == 0
                ? "mise's config limits its OSes itself (os = [...]); change them there."
            : chosen.Count == 0 ? $"Its os list in {SpecLoader.FileName} names only OSes it doesn't install on; edit it by hand."
            : null;

        // Its version: mise's, or the WinGet side's pin (its own, or its pair's).
        var winget = backend == PackageBackend.Winget ? item : linked is { Item.Backend: PackageBackend.Winget } ? linked : null;
        var version = backend == PackageBackend.Mise && native is not null ? EditVersion.Mise
            : winget?.Native is not null ? EditVersion.Winget
            : EditVersion.None;
        var versionText = version switch
        {
            EditVersion.Mise => native!.Requested.Count == 1 ? native.Requested[0] : "",
            EditVersion.Winget => await WingetPinAsync(winget!, read).ConfigureAwait(false) ?? "",
            _ => "",
        };
        var versionNote = version == EditVersion.None && backend == PackageBackend.Brew
            ? "Homebrew installs its current version: a Brewfile has no versions to pin."
            : version == EditVersion.Mise && native!.Requested.Count != 1
                ? $"mise's config asks for {(native.Requested.Count == 0 ? "no version" : string.Join(" and ", native.Requested))}, so its version is changed there."
            : null;
        if (versionNote is not null && version == EditVersion.Mise)
        {
            version = EditVersion.None;
        }

        var canLink = native is not null && backend != PackageBackend.Mise && native.Subtype is null or "brew" or "cask" or "WinGetPackage";
        var recipe = entry?.Recipe is { } pinned ? RecipeCatalog.Find(pinned, Library) : RecipeMatch.For(item, Library);
        return new ItemEditor(this, item, current with
        {
            Profile = native?.Profile,
            Os = chosen.Count == own.Count ? [] : chosen,
            NoneHere = foreign && Counterparts.IsMarked(item, TargetOs),
            Version = versionText,
            Link = linked?.Native?.Id ?? "",
            Recipe = entry?.Recipe,
        }, snapshot)
        {
            Recipe = recipe,
            HasOwnSetup = entry is { SetupCheck: not null } or { SetupLaunch: not null },
            Destinations = destinations,
            ForNote = native is null ? null : forNote,
            OwnOs = own,
            OsNote = osNote,
            Version = version,
            VersionNote = versionNote,
            VersionIsLinked = version == EditVersion.Winget && !ReferenceEquals(winget, item),
            CanLink = canLink,
            LinkWhat = backend == PackageBackend.Winget ? "Homebrew name" : "WinGet id",
            CanMarkNone = foreign && linked is null,
            HasStage = backend != PackageBackend.Mise,
            Files = [.. files.Distinct(StringComparer.Ordinal)],
        };
    }

    private async Task<ItemEditor> BeginToolchainAsync(CatalogItem item, SpecItem entry, ItemEdit current, Dictionary<string, string?> snapshot,
        Func<string, Task<string?>> read, Func<string, string?, ItemEditor> refuse, CancellationToken ct)
    {
        if (RuntimeCatalog.Find(entry.Runtime) is not { } known)
        {
            return refuse($"{entry.Runtime} isn't a runtime HermitCrab knows, so {item.Id} isn't edited here.", SpecLoader.FileName);
        }

        var files = new List<string> { SpecLoader.FileName };
        if (entry.Via == ToolchainInstaller.Mise || known.Offers(ToolchainInstaller.Mise))
        {
            if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is { } source)
            {
                if (entry.Via == ToolchainInstaller.Mise && (source.Contains("encrypted_", StringComparison.Ordinal) || source.EndsWith(".tmpl", StringComparison.Ordinal)))
                {
                    return refuse($"mise's config is {(source.Contains("encrypted_", StringComparison.Ordinal) ? "encrypted" : "a template")} in the spec repo, so {item.Id} isn't edited here; edit {Relative(source)} instead.", Relative(source));
                }

                snapshot[source] = await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false);
            }
            else if (entry.Via == ToolchainInstaller.Mise)
            {
                return refuse($"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo, so {item.Id} isn't edited here.", null);
            }
        }

        foreach (var file in WingetFiles())
        {
            await read(RepoPath(file));
        }

        if (entry.Via == ToolchainInstaller.Mise)
        {
            files.Add(MiseConfigName);
        }

        var here = entry.AppliesTo(TargetOs);
        return new ItemEditor(this, item, current with
        {
            Via = entry.Via,
            Installer = entry.Installer,
            Version = entry.Version ?? "",
            Default = entry.Default,
        }, snapshot)
        {
            Version = EditVersion.Toolchain,
            ChoosesInstaller = here,
            Files = files,
        };
    }

    // ---- Planning ----

    internal async Task<EditPlan> PlanEditAsync(ItemEditor editor, ItemEdit edit, CancellationToken ct)
    {
        if (editor.Refusal is { } refused)
        {
            return EditPlan.Refused(refused);
        }

        var work = new EditWork(editor.Item.Id);
        var specPath = RepoPath(SpecLoader.FileName);
        var spec = await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
        var problem = editor.Item.Kind switch
        {
            ItemKind.Package => await PlanPackageAsync(editor, edit, spec, work, ct).ConfigureAwait(false),
            ItemKind.Toolchain => await PlanToolchainAsync(editor, edit, spec, work, ct).ConfigureAwait(false),
            ItemKind.Setting => PlanSpecOnly(editor, edit, spec, work, check: editor.CanEditCheck),
            ItemKind.Folder => PlanFolder(editor, edit, spec, work),
            ItemKind.Font => PlanFont(editor, edit, spec, work),
            _ => PlanSpecOnly(editor, edit, spec, work),
        };
        if (problem is not null)
        {
            return EditPlan.Refused(problem);
        }

        var writes = new List<EditWrite>();
        foreach (var (path, text) in work.Writes)
        {
            var before = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            if (before != text)
            {
                writes.Add(new EditWrite(Name(path), path, before, text));
            }
        }

        return new EditPlan(writes, writes.Count == 0 ? [] : work.Changes, null) { Id = work.Id };
    }

    // What an edit of anything but a package, toolchain or folder changes: its note, and a setting's check. A check that
    // isn't the library's any more can't be undone with it, so its tweak goes with the change.
    private string? PlanSpecOnly(ItemEditor editor, ItemEdit edit, string spec, EditWork work, bool check = false)
    {
        var entry = SpecEntry(spec, editor.Item.Id);
        if (entry is null)
        {
            return $"Couldn't find {editor.Item.Id} in {SpecLoader.FileName}; edit it by hand.";
        }

        var keys = new List<(string Key, string? Value)>();
        var expected = entry;
        var note = edit.Note.Trim();
        if (note != (entry.Note ?? ""))
        {
            keys.Add(("note", note.Length > 0 ? Quote(note) : null));
            expected = expected with { Note = note.Length > 0 ? note : null };
        }

        if (check)
        {
            var command = edit.Check.Trim();
            if (command.Length == 0)
            {
                return "A setting needs a check command: exit 0 means it's set.";
            }

            if (command != (entry.Check ?? ""))
            {
                keys.Add(("check", Quote(command)));
                expected = expected with { Check = command };
            }
        }

        return SpecKeys(spec, entry, keys, expected, work);
    }

    private string? PlanFolder(ItemEditor editor, ItemEdit edit, string spec, EditWork work)
    {
        var entry = SpecEntry(spec, editor.Item.Id);
        if (entry is null)
        {
            return $"Couldn't find {editor.Item.Id} in {SpecLoader.FileName}; edit it by hand.";
        }

        var keys = new List<(string Key, string? Value)>();
        var expected = entry;
        var note = edit.Note.Trim();
        if (note != (entry.Note ?? ""))
        {
            keys.Add(("note", note.Length > 0 ? Quote(note) : null));
            expected = expected with { Note = note.Length > 0 ? note : null };
        }

        var path = edit.Path.Trim();
        if (path != (entry.Path ?? ""))
        {
            if (path.Length == 0)
            {
                return $"Give it a path, such as C:\\Data\\{WindowsFolders.Display(entry.Folder)}.";
            }

            if (entry.Folder == WindowsFolders.Dropbox && WindowsFolders.IsValidPath(path) && !WindowsFolders.EndsInDropbox(path))
            {
                return $"Dropbox names its folder itself, Dropbox, inside the one you choose in the app: end the path in Dropbox, such as {path.TrimEnd('\\', '/')}\\Dropbox.";
            }

            keys.Add(("path", $"'{path.Replace("'", "''")}'"));
            expected = expected with { Path = path };
        }

        return SpecKeys(spec, entry, keys, expected, work);
    }

    private async Task<string?> PlanPackageAsync(ItemEditor editor, ItemEdit edit, string spec, EditWork work, CancellationToken ct)
    {
        var item = editor.Item;
        var linked = item.Linked;
        var current = editor.Current;
        var backend = item.Item.Backend ?? PackageBackend.Brew;
        var note = edit.Note.Trim();
        var noteChanged = note != current.Note.Trim();
        var stageChanged = editor.HasStage && edit.Stage != current.Stage;
        if (edit.Stage is <= 0)
        {
            return "Stage is a whole number from 1 up, such as 10, or empty for none.";
        }

        // hermitcrab.yaml: its note, stage and os, and its pair's note and stage, which an add writes to both.
        var written = SpecEntry(spec, item.Id)?.Os ?? [];
        var os = editor.ChoosesOs || editor.CanMarkNone ? OsFor(editor, edit, written) : written;
        if (os is null)
        {
            return "Choose at least one OS it's for.";
        }

        // Its recipe: one that fits it on every OS the edit leaves it for, or none. The pair gets the same change when it
        // had the same recipe as this one and the new one fits it too, as a pair is one app.
        var recipe = new RecipeChange(edit.Recipe != current.Recipe, edit.Recipe);
        if (recipe is { Changed: true, To: { } wanted }
            && (RecipeCatalog.Find(wanted, Library) is not { } found
                || !RecipeMatch.Covers(found, backend, item.Id, os.Count == 0 ? editor.OwnOs : [.. editor.OwnOs.Where(os.Contains)])))
        {
            return $"The {wanted} recipe isn't for {item.Id} on every OS it's for, so it can't name it.";
        }

        var specProblem = PackageSpec(ref spec, item, noteChanged ? note : null, stageChanged, stageChanged ? edit.Stage : null, os, work, recipe: recipe);
        var pairRecipe = recipe.Changed && linked is not null && linked.Item.Recipe == current.Recipe
            && (recipe.To is not { } pairTo || RecipeCatalog.Find(pairTo, Library) is { } pairFound && RecipeMatch.Covers(pairFound, linked.Item.Backend ?? PackageBackend.Brew, linked.Id, RecipeMatch.OsesOf(linked)))
            ? recipe : default;
        if (specProblem is null && linked is not null && (noteChanged || stageChanged && linked.Item.Backend != PackageBackend.Mise || pairRecipe.Changed))
        {
            var pairOs = SpecEntry(spec, linked.Id)?.Os ?? [];
            specProblem = PackageSpec(ref spec, linked, noteChanged ? note : null, stageChanged, stageChanged ? edit.Stage : null, pairOs, work, pair: true, recipe: pairRecipe);
        }

        if (specProblem is not null)
        {
            return specProblem;
        }

        if (spec != await Context.Transport.ReadFileAsync(RepoPath(SpecLoader.FileName), ct).ConfigureAwait(false))
        {
            Put(work.Writes, RepoPath(SpecLoader.FileName), spec);
        }

        // The version: mise's, in its config's source, or the WinGet side's pin, before the resource moves.
        if (editor.Version != EditVersion.None && edit.Version.Trim() != current.Version.Trim()
            && await PlanVersionAsync(editor, edit.Version.Trim(), work, ct).ConfigureAwait(false) is { } versionProblem)
        {
            return versionProblem;
        }

        // Its file: the shared one or a profile's, and its pair's for the same machines.
        var moved = new Dictionary<CatalogItem, string>(ReferenceEqualityComparer.Instance);
        if (editor.Destinations.Count > 0 && edit.Profile != current.Profile)
        {
            var to = editor.Destinations.FirstOrDefault(d => d.Profile == edit.Profile);
            if (to is null)
            {
                return $"{item.Id} can't go in {edit.Profile}'s file here.";
            }

            foreach (var side in new[] { item, linked }.OfType<CatalogItem>())
            {
                var sideBackend = side.Item.Backend ?? PackageBackend.Brew;
                var file = edit.Profile is { } profile
                    ? sideBackend == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile)
                    : SharedFile(sideBackend);
                if (await MoveAsync(side, file, work, ct).ConfigureAwait(false) is { } moveProblem)
                {
                    return moveProblem;
                }

                moved[side] = file;
            }
        }

        // The link, on the Brewfile line wherever it is now.
        if (editor.CanLink && !string.Equals(edit.Link.Trim(), current.Link, StringComparison.OrdinalIgnoreCase)
            && await PlanLinkAsync(item, edit.Link.Trim(), moved, work, ct).ConfigureAwait(false) is { } linkProblem)
        {
            return linkProblem;
        }

        // A stage is taken out of the whole file at setup, which the file as the edit leaves it must allow.
        if (edit.Stage is not null && backend != PackageBackend.Mise && Ref(item) is { } package)
        {
            var file = moved.GetValueOrDefault(item) ?? item.Native?.File ?? SharedFile(backend);
            if (Pending(work.Writes, RepoPath(file)) is null && await Context.Transport.ReadFileAsync(RepoPath(file), ct).ConfigureAwait(false) is { } text)
            {
                work.Writes.Add((RepoPath(file), text));
            }

            if (StageProblem(package, file, work.Writes) is { } unstaged)
            {
                return unstaged;
            }
        }

        return null;
    }

    // The os list the form asks for: the OSes chosen among those its package manager runs on, the other OSes as the
    // list has them, and this OS taken out or put back for "no version here". Every OS is no list at all; null when
    // none of its own was chosen.
    private IReadOnlyList<TargetOs>? OsFor(ItemEditor editor, ItemEdit edit, IReadOnlyList<TargetOs> written)
    {
        var own = editor.OwnOs;
        var chosen = editor.ChoosesOs ? (edit.Os.Count == 0 ? own : [.. own.Where(edit.Os.Contains)]) : editor.Current.Os.Count == 0 ? own : editor.Current.Os;
        if (chosen.Count == 0)
        {
            return null;
        }

        var others = (written.Count == 0 ? EveryOs.Where(o => !own.Contains(o)) : written.Where(o => !own.Contains(o))).ToHashSet();
        if (editor.CanMarkNone && Counterparts.Of(editor.Item, TargetOs) is { } foreign)
        {
            var taken = Counterparts.Taken(foreign.Package, TargetOs);
            if (edit.NoneHere)
            {
                others.ExceptWith(taken);
            }
            else if (edit.NoneHere != editor.Current.NoneHere)
            {
                others.UnionWith(taken);
            }
        }

        var list = EveryOs.Where(o => chosen.Contains(o) || others.Contains(o)).ToList();
        return list.Count == EveryOs.Length ? [] : list;
    }

    // A recipe an edit writes: whether it changes, and to what (null takes it out).
    private readonly record struct RecipeChange(bool Changed, LibraryRef? To);

    // hermitcrab.yaml with a package's note (null: as it is), stage, os and recipe: its entry's keys, a new entry when it
    // has none and now needs one, or no entry when it holds nothing but its id, kind and backend any more.
    private static string? PackageSpec(ref string spec, CatalogItem item, string? note, bool stageChanged, int? stage, IReadOnlyList<TargetOs> os, EditWork work, bool pair = false,
        RecipeChange recipe = default)
    {
        var entry = item.InSpec ? SpecEntry(spec, item.Id) : null;
        var backend = item.Item.Backend ?? PackageBackend.Brew;
        // Homebrew runs on Linux too, but casks and App Store apps don't install there, and setup would stop at the stage
        // (as an add has it). An App Store app's recipe has nothing for Linux either, and would show as check failed there.
        if (os.Count == 0 && (stageChanged && stage is not null && item.Native?.Subtype is "cask" or "mas"
            || recipe is { Changed: true, To: not null } && item.Native?.Subtype == "mas"))
        {
            os = [TargetOs.MacOS];
        }

        var osChanged = !os.SequenceEqual(entry?.Os ?? []);
        if (note is null && !stageChanged && !osChanged && !recipe.Changed)
        {
            return null;
        }

        var parts = new List<string>();
        if (note is not null)
        {
            parts.Add(note.Length > 0 ? "note" : "note taken out");
        }

        if (stageChanged)
        {
            parts.Add(stage is null ? "stage taken out" : $"stage {stage}");
        }

        if (osChanged)
        {
            parts.Add(os.Count == 0 ? "os taken out" : $"os {Counterparts.OsText(os)}");
        }

        if (recipe.Changed)
        {
            parts.Add(recipe.To is { } named ? $"recipe {named}" : "recipe taken out");
        }

        if (entry is null)
        {
            var keys = new List<(string Key, string Value)> { ("kind", "package"), ("backend", backend.ToString().ToLowerInvariant()) };
            if (os.Count > 0)
            {
                keys.Add(("os", Counterparts.OsText(os)));
            }

            if (stage is { } number)
            {
                keys.Add(("stage", number.ToString(CultureInfo.InvariantCulture)));
            }

            if (recipe.To is { } named)
            {
                keys.Add(("recipe", named.ToString()));
            }

            if (note is { Length: > 0 })
            {
                keys.Add(("note", Quote(note)));
            }

            if (keys.Count == 2)
            {
                return null;   // nothing to write: no entry, and none needed
            }

            var before = SpecLoader.Parse(spec).Spec!;
            var (added, trouble) = WithNewEntry(spec, item.Id, keys);
            if (trouble is not null)
            {
                return trouble;
            }

            var expected = new SpecItem(item.Id, ItemKind.Package) { Backend = backend, Os = os, Stage = stage, Note = note is { Length: > 0 } ? note : null, Recipe = recipe.To };
            if (ReadBackSpec(added!, before, item.Id, expected, added: true) is { } unread)
            {
                return unread;
            }

            spec = added!;
        }
        else
        {
            var keys = new List<(string Key, string? Value)>();
            var expected = entry;
            if (note is not null)
            {
                keys.Add(("note", note.Length > 0 ? Quote(note) : null));
                expected = expected with { Note = note.Length > 0 ? note : null };
            }

            if (stageChanged)
            {
                keys.Add(("stage", stage?.ToString(CultureInfo.InvariantCulture)));
                expected = expected with { Stage = stage };
            }

            if (osChanged)
            {
                keys.Add(("os", os.Count > 0 ? Counterparts.OsText(os) : null));
                expected = expected with { Os = os };
            }

            if (recipe.Changed)
            {
                keys.Add(("recipe", recipe.To?.ToString()));
                expected = expected with { Recipe = recipe.To };
            }

            var (text, problem) = WithKeys(spec, entry, keys, expected);
            if (problem is not null)
            {
                return problem;
            }

            // Nothing left but what names it: an add wouldn't have written it, so it goes.
            if (SpecEntry(text!, item.Id) is { Note: null, Stage: null, Recipe: null, Os.Count: 0, Profiles.Count: 0, Kind: ItemKind.Package } left && OnlyIdentity(text!, left))
            {
                (text, problem) = WithoutSpecItem(text!, item.Id);
                if (problem is not null)
                {
                    return problem;
                }
            }

            spec = text!;
        }

        work.Change(SpecLoader.FileName, pair ? $"{item.Id}'s {string.Join(", ", parts)}" : string.Join(", ", parts));
        return null;
    }

    // A mise tool's version in its config's source, or a WinGet package's pin in its file.
    private async Task<string?> PlanVersionAsync(ItemEditor editor, string version, EditWork work, CancellationToken ct)
    {
        var item = editor.Item;
        if (editor.Version == EditVersion.Mise)
        {
            if (!MiseVersion().IsMatch(version))
            {
                return $"mise doesn't take {(version.Length == 0 ? "an empty version" : version)} as a version: use latest, a number such as 22, or one with a prefix such as lts.";
            }

            if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source)
            {
                return $"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo.";
            }

            var text = Pending(work.Writes, source) ?? await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false) ?? "";
            var (updated, problem) = WithMiseVersion(text, item.Native!.Id, version);
            if (problem is not null)
            {
                return problem;
            }

            Put(work.Writes, source, updated!);
            work.Change(MiseConfigName, $"{item.Native.Id} = \"{version}\"");
            return null;
        }

        var winget = item.Item.Backend == PackageBackend.Winget ? item : item.Linked!;
        if (version.Length > 0 && !WingetVersion().IsMatch(version))
        {
            return $"{version} isn't written like a version: use digits, letters, dots and dashes, such as 2.47.1.";
        }

        var file = winget.Native!.File ?? Workspace.WingetConfigurationName;
        var path = RepoPath(file);
        if ((Pending(work.Writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is not { } yaml)
        {
            return $"There's no {file} in the spec repo.";
        }

        var (pinned, trouble) = WithWingetVersion(yaml, winget.Native.Id, version.Length > 0 ? version : null, file);
        if (trouble is not null)
        {
            return trouble;
        }

        Put(work.Writes, path, pinned!);
        work.Change(file, version.Length > 0 ? $"{winget.Native.Id} pinned to {version}" : $"{winget.Native.Id}'s pin taken out");
        return null;
    }

    // One side's line or resource out of the file that lists it and into `file`, which is created when the repo hasn't
    // got it (with what makes chezmoi run it, as an add does).
    private async Task<string?> MoveAsync(CatalogItem side, string file, EditWork work, CancellationToken ct)
    {
        var native = side.Native!;
        var backend = side.Item.Backend ?? PackageBackend.Brew;
        var from = native.File ?? SharedFile(backend);
        if (string.Equals(from, file, Context.Target.Os == TargetOs.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (file != SharedFile(backend) && await NeedsSharedFileAsync(backend, work.Writes, ct).ConfigureAwait(false))
        {
            return NoSharedFile(side.Id, file, SharedFile(backend));
        }

        var fromPath = RepoPath(from);
        var toPath = RepoPath(file);
        var source = Pending(work.Writes, fromPath) ?? await Context.Transport.ReadFileAsync(fromPath, ct).ConfigureAwait(false);
        if (source is null)
        {
            return $"There's no {from} in the spec repo any more.";
        }

        var target = Pending(work.Writes, toPath) ?? await Context.Transport.ReadFileAsync(toPath, ct).ConfigureAwait(false);
        var (left, moved, problem) = backend == PackageBackend.Brew
            ? MoveBrewLine(source, target, native.Id, native.Subtype ?? "brew", from, file)
            : MoveWingetResource(source, target, native.Id, from, file);
        if (problem is not null)
        {
            return problem;
        }

        Put(work.Writes, fromPath, left!);
        Put(work.Writes, toPath, moved!);
        if (target is null)
        {
            var shared = SharedFile(backend);
            if (await AddNewAsync(RepoSetup.PackageScriptName + (backend == PackageBackend.Brew ? ".sh.tmpl" : ".ps1.tmpl"),
                backend == PackageBackend.Brew ? RepoSetup.BrewScript : RepoSetup.WingetScript, work.Writes, ct).ConfigureAwait(false))
            {
                work.Change("Also", "the chezmoi script that installs it");
            }

            await IgnoreAsync(shared, work.Writes, ct).ConfigureAwait(false);
            if (file != shared)
            {
                await IgnoreAsync(Workspace.ProfileFilePatterns[backend == PackageBackend.Brew ? 0 : 1], work.Writes, ct).ConfigureAwait(false);
            }
        }

        var entry = backend == PackageBackend.Brew ? $"{native.Subtype ?? "brew"} \"{native.Id}\"" : native.Id;
        work.Change(from, $"takes out {entry}");
        work.Change(file, target is null ? $"new, with {entry}" : $"adds {entry}");
        return null;
    }

    // The link between the item and the other OS's package `link` (as its file names it), or none: always on the
    // Brewfile line, the item's when it's the Homebrew side, else the one it's linked to (and the new one's).
    private async Task<string?> PlanLinkAsync(CatalogItem item, string link, Dictionary<CatalogItem, string> moved, EditWork work, CancellationToken ct)
    {
        var brewSide = item.Item.Backend == PackageBackend.Brew;
        string FileOf(CatalogItem side) => moved.GetValueOrDefault(side) ?? side.Native!.File ?? SharedFile(side.Item.Backend ?? PackageBackend.Brew);

        async Task<string?> OnLine(CatalogItem brew, string? wingetId)
        {
            var native = brew.Native!;
            var file = FileOf(brew);
            var path = RepoPath(file);
            if ((Pending(work.Writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is not { } text)
            {
                return $"{file} isn't there any more, so {native.Id}'s link can't change.";
            }

            var package = new PackageRef(native.Subtype == "cask" ? PackageSourceKind.BrewCask : PackageSourceKind.BrewFormula, native.Id);
            var (updated, problem) = wingetId is null
                ? PackageLinks.WithoutLink(text, package, file, [native.Id])
                : PackageLinks.WithLink(text, package, wingetId, file, [native.Id]);
            if (updated is null)
            {
                return problem;
            }

            if (updated != text)
            {
                Put(work.Writes, path, updated);
                work.Change(file, wingetId is null ? $"{PackageEntry(package)} unlinked" : $"{PackageEntry(package)} linked to {wingetId}");
            }

            return null;
        }

        if (brewSide)
        {
            if (link.Length > 0)
            {
                var winget = new PackageRef(PackageSourceKind.Winget, link);
                if (!winget.IsWritable)
                {
                    return $"{link} isn't written like a WinGet id, so it isn't linked.";
                }

                if (ListedPackage(winget) is not { Native: { } listed })
                {
                    return $"{link} isn't in the repo's WinGet configuration, so {item.Id} can't be linked to it. Add it first.";
                }

                if (LinkedTo(new PackageRef(PackageSourceKind.Winget, listed.Id)) is { } other && !string.Equals(other.Id, item.Native!.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{listed.Id} is linked to {PackageEntry(other)} already, so {item.Id} isn't linked to it.";
                }

                return await OnLine(item, listed.Id).ConfigureAwait(false);
            }

            return await OnLine(item, null).ConfigureAwait(false);
        }

        // The WinGet side: the old Homebrew line loses the link, the new one gets it.
        if (item.Linked is { Native: not null } old && await OnLine(old, null).ConfigureAwait(false) is { } unlinkable)
        {
            return unlinkable;
        }

        if (link.Length == 0)
        {
            return null;
        }

        var brew = ListedPackage(new PackageRef(PackageSourceKind.BrewFormula, link)) ?? ListedPackage(new PackageRef(PackageSourceKind.BrewCask, link));
        if (brew?.Native is not { } line || line.Subtype is not (null or "brew" or "cask"))
        {
            return $"{link} isn't a formula or cask in the repo's Brewfiles, so {item.Id} can't be linked to it. Add it first.";
        }

        if (line.Link is { } already && !string.Equals(already, item.Native!.Id, StringComparison.OrdinalIgnoreCase) && ListedPackage(new PackageRef(PackageSourceKind.Winget, already)) is not null)
        {
            return $"{line.Subtype ?? "brew"} \"{line.Id}\" is linked to {already} already, so {item.Id} isn't linked to it.";
        }

        return await OnLine(brew, item.Native!.Id).ConfigureAwait(false);
    }

    private async Task<string?> PlanToolchainAsync(ItemEditor editor, ItemEdit edit, string spec, EditWork work, CancellationToken ct)
    {
        var item = editor.Item;
        var entry = SpecEntry(spec, item.Id);
        if (entry is null || RuntimeCatalog.Find(entry.Runtime) is not { } known)
        {
            return $"Couldn't find {item.Id} in {SpecLoader.FileName}; edit it by hand.";
        }

        // The OS it's for: this one, or the one it names (an official installer is one OS's).
        var os = entry.AppliesTo(TargetOs) ? TargetOs : entry.Os.FirstOrDefault();
        var via = editor.ChoosesInstaller ? edit.Via ?? entry.Via!.Value : entry.Via!.Value;
        var variant = editor.ChoosesInstaller ? edit.Installer : entry.Installer;
        if (known.Installer(via, os, variant) is not { } install)
        {
            var here = known.Offered(os).Select(RuntimeCatalog.ViaName).ToList();
            return $"{RuntimeCatalog.Describe(via)}{(variant is null ? "" : $" ({variant})")} doesn't install {known.Name} on {RuntimeCatalog.DisplayOs(os)}"
                + (here.Count > 0 ? $"; there it's {string.Join(" or ", here)}." : ".");
        }

        var installer = ReferenceEquals(install, known.Installer(via, os)) ? null : install.Variant;
        var version = edit.Version.Trim();
        if (version.Length == 0)
        {
            return $"Give it a version, such as {known.Versions.FirstOrDefault()}.";
        }

        if (!install.Takes(version))
        {
            var takes = install.Versions.Count == 1 ? install.Versions[0] : $"{string.Join(", ", install.Versions.SkipLast(1))} or {install.Versions[^1]}";
            return $"{install.Owner} has {known.Name} {takes} here, not {version}.";
        }

        var id = edit.Id.Trim().Length == 0 ? item.Id : edit.Id.Trim();
        if (id != item.Id && SpecIds.Contains(id))
        {
            return $"{SpecLoader.FileName} already has an item called {id}. Give it another id.";
        }

        var viaChanged = via != entry.Via || installer != entry.Installer;
        var fnmDefault = via == ToolchainInstaller.Fnm && edit.Default;
        var keys = new List<(string Key, string? Value)>();
        var parts = new List<string>();
        var expected = entry;
        if (id != item.Id)
        {
            keys.Add(("id", Quote(id)));
            expected = expected with { Id = id };
            parts.Add($"id {id}");
        }

        if (via != entry.Via)
        {
            keys.Add(("via", RuntimeCatalog.ViaName(via)));
            expected = expected with { Via = via };
            parts.Add($"via {RuntimeCatalog.ViaName(via)}");
        }

        if (installer != entry.Installer)
        {
            keys.Add(("installer", installer));
            expected = expected with { Installer = installer };
            parts.Add(installer is null ? "installer taken out" : $"installer {installer}");
        }

        if (version != entry.Version)
        {
            keys.Add(("version", Quote(version)));
            expected = expected with { Version = version };
            parts.Add($"version {version}");
        }

        // The catalog marks the only fnm toolchain the default itself; the key says so only where it was asked.
        var defaultWritten = SpecDefault(spec, entry);
        if (fnmDefault != defaultWritten)
        {
            keys.Add(("default", fnmDefault ? "true" : null));
            expected = expected with { Default = fnmDefault };
            parts.Add(fnmDefault ? "fnm's default" : "not fnm's default");
        }

        // fnm has one default: the toolchain that had it gives it up in the same write, or the spec has two.
        var gaveUp = new List<(SpecItem Entry, IReadOnlyList<(string Key, string? Value)> Keys, SpecItem Expected)>();
        if (fnmDefault && !defaultWritten)
        {
            foreach (var other in SpecLoader.Parse(spec).Spec!.Items.Where(i => i is { Kind: ItemKind.Toolchain, Via: ToolchainInstaller.Fnm, Default: true }
                && i.Runtime == entry.Runtime && i.Id != entry.Id && SpecDefault(spec, i)))
            {
                gaveUp.Add((other, [("default", null)], other with { Default = false }));
                parts.Add($"{other.Id} isn't fnm's default any more");
            }
        }

        // Official means something different on each OS, so the item is for the OS it was chosen on, as an add has it.
        if (via != entry.Via)
        {
            IReadOnlyList<TargetOs> only = via == ToolchainInstaller.Official ? [os] : [];
            if (!only.SequenceEqual(entry.Os))
            {
                keys.Add(("os", only.Count > 0 ? Counterparts.OsText(only) : null));
                expected = expected with { Os = only };
                parts.Add(only.Count > 0 ? $"os {Counterparts.OsText(only)}" : "os taken out");
            }
        }

        var note = edit.Note.Trim();
        if (note != (entry.Note ?? ""))
        {
            keys.Add(("note", note.Length > 0 ? Quote(note) : null));
            expected = expected with { Note = note.Length > 0 ? note : null };
            parts.Add(note.Length > 0 ? "note" : "note taken out");
        }

        if (keys.Count == 0)
        {
            return null;
        }

        var (text, problem) = WithKeys(spec, [(entry, keys, expected), .. gaveUp]);
        if (problem is not null)
        {
            return problem;
        }

        Put(work.Writes, RepoPath(SpecLoader.FileName), text!);
        work.Change(SpecLoader.FileName, string.Join(", ", parts));
        work.Id = id;
        var remaining = SpecLoader.Parse(text!).Spec!.Items.Where(i => !string.Equals(i.Id, id, StringComparison.Ordinal)).ToList();

        // The files its installer reads: mise's entry at the new version, or the WinGet package for it, or a new installer's.
        if (!viaChanged && version != entry.Version)
        {
            return await ToolchainVersionAsync(known, entry, version, remaining, work, ct).ConfigureAwait(false);
        }

        if (viaChanged)
        {
            return await ToolchainInstallerAsync(known, entry, install, via, version, remaining, work, ct).ConfigureAwait(false);
        }

        return null;
    }

    // A new version for the same installer: mise's entry, or official's WinGet package in every WinGet configuration that
    // lists the old one (on any OS: the repo is every machine's). A script reads the version from hermitcrab.yaml itself.
    private async Task<string?> ToolchainVersionAsync(Runtime known, SpecItem entry, string version, IReadOnlyList<SpecItem> remaining, EditWork work, CancellationToken ct)
    {
        if (entry.Via == ToolchainInstaller.Mise && known.MiseTool is { } tool)
        {
            if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source)
            {
                return $"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo, so {entry.Id}'s version isn't changed.";
            }

            var text = Pending(work.Writes, source) ?? await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false);
            if (text is null || MiseConfigParser.ReadTools(text).All(t => !string.Equals(t.Entry.Id, tool, StringComparison.OrdinalIgnoreCase)))
            {
                return null;   // nothing installs it yet; the item says so
            }

            if (remaining.Any(r => StandsFor(r, PackageBackend.Mise, tool)))
            {
                return $"mise's {tool} entry is also another item's, so its version isn't changed for {entry.Id} alone; edit mise's config by hand.";
            }

            var (updated, problem) = WithMiseVersion(text, tool, version);
            if (problem is not null)
            {
                return problem;
            }

            Put(work.Writes, source, updated!);
            work.Change(MiseConfigName, $"{tool} = \"{version}\"");
            return null;
        }

        if (entry.Via != ToolchainInstaller.Official
            || known.Installer(ToolchainInstaller.Official, TargetOs.Windows, entry.Installer) is not { } windows
            || windows.WingetFor(entry.Version) is not { } old || windows.WingetFor(version) is not { } next
            || string.Equals(old, next, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var file in WingetFiles())
        {
            var path = RepoPath(file);
            if ((Pending(work.Writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is not { } yaml
                || !WingetConfigurationParser.Parse(yaml).Packages.Any(p => string.Equals(p.PackageId, old, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var keep = remaining.Any(r => StandsFor(r, PackageBackend.Winget, old));
            if (keep)
            {
                var also = new List<string>();
                if (await AddWingetPackageAsync(next, work.Writes, also, required: true, ct, file).ConfigureAwait(false) is { } trouble)
                {
                    return trouble;
                }

                work.Change(file, $"adds {next}; {old} stays, for {Names([.. remaining.Where(r => StandsFor(r, PackageBackend.Winget, old)).Select(r => r.Id)])}");
                continue;
            }

            var (renamed, problem) = WithWingetPackageId(yaml, old, next, file);
            if (problem is not null)
            {
                return problem;
            }

            Put(work.Writes, path, renamed!);
            work.Change(file, $"{old} becomes {next}");
        }

        return null;
    }

    // Another installer: what it needs added (as an add writes it), and the old one's mise entry or WinGet resource taken
    // out when nothing left stands for it. The old installer's scripts stay: removing the toolchain is what takes them out.
    private async Task<string?> ToolchainInstallerAsync(Runtime known, SpecItem entry, RuntimeInstall install, ToolchainInstaller via, string version,
        IReadOnlyList<SpecItem> remaining, EditWork work, CancellationToken ct)
    {
        var also = new List<string>();
        if (await ToolchainFilesAsync(known, install, via, version, work.Writes, also, ct).ConfigureAwait(false) is { } problem)
        {
            return problem;
        }

        foreach (var wrote in also)
        {
            work.Change("Also", wrote);
        }

        if (entry.Via == ToolchainInstaller.Mise && via != ToolchainInstaller.Mise && known.MiseTool is { } tool && !remaining.Any(r => StandsFor(r, PackageBackend.Mise, tool))
            && await MiseConfigSourceAsync(ct).ConfigureAwait(false) is { } source
            && (Pending(work.Writes, source) ?? await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false)) is { } config
            && MiseConfigParser.ReadTools(config).Any(t => string.Equals(t.Entry.Id, tool, StringComparison.OrdinalIgnoreCase)))
        {
            var (without, trouble) = WithoutMiseTools(config, new HashSet<string>([tool], StringComparer.OrdinalIgnoreCase));
            if (trouble is not null)
            {
                return trouble;
            }

            Put(work.Writes, source, without!);
            work.Change(MiseConfigName, $"takes out {tool}");
        }

        // On Windows the new choice may install the same WinGet package (another variant of official, say): it stays.
        var stillWritten = via == ToolchainInstaller.Official && Context.Target.Os == TargetOs.Windows ? install.WingetFor(version) : null;
        if (entry.Via == ToolchainInstaller.Official && NativeName(entry, PackageBackend.Winget) is { } package
            && !remaining.Any(r => StandsFor(r, PackageBackend.Winget, package)) && !string.Equals(stillWritten, package, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var file in WingetFiles())
            {
                var path = RepoPath(file);
                if ((Pending(work.Writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is { } yaml
                    && WingetConfigurationParser.Parse(yaml).Packages.Any(p => string.Equals(p.PackageId, package, StringComparison.OrdinalIgnoreCase)))
                {
                    var (without, trouble) = WithoutWingetPackages(yaml, new HashSet<string>([package], StringComparer.OrdinalIgnoreCase), file);
                    if (trouble is not null)
                    {
                        return trouble;
                    }

                    Put(work.Writes, path, without!);
                    work.Change(file, $"takes out {package}");
                }
            }
        }

        if (known.Installer(entry, TargetOs) is { Script: { } script } old && old.Script != install.Script
            && !remaining.Any(r => Uses(r, i => i.Script == script)))
        {
            work.Change("Also", "the old installer's chezmoi script stays in the repo");
        }

        return null;
    }

    // ---- Saving ----

    internal async Task<SetupResult> SaveEditAsync(ItemEditor editor, EditPlan plan, CancellationToken ct)
    {
        if (plan.Problem is { } problem)
        {
            return new SetupResult(problem);
        }

        if (plan.Writes.Count == 0)
        {
            return new SetupResult(null, $"Nothing changed in {editor.Item.Id}, so nothing was written.");
        }

        // Every file as the form found it, and as the plan read it: a file changed since is someone else's edit.
        foreach (var path in editor.Snapshot.Keys.Concat(plan.Writes.Select(w => w.Path)).Distinct(StringComparer.Ordinal))
        {
            var now = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            var expected = editor.Snapshot.TryGetValue(path, out var opened) ? opened : plan.Writes.First(w => w.Path == path).Before;
            var planned = plan.Writes.FirstOrDefault(w => w.Path == path);
            if (now != expected || planned is not null && now != planned.Before)
            {
                return new SetupResult($"{Name(path)} changed on disk since the form opened, so nothing was written. Close it and edit again.");
            }
        }

        var changed = new List<(string Path, string? Text)>();
        try
        {
            foreach (var write in plan.Writes)
            {
                changed.Add((write.Path, write.Before));
                await Context.Transport.WriteFileAsync(write.Path, write.After, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await RestoreAsync(changed).ConfigureAwait(false);
            return new SetupResult($"Couldn't save {editor.Item.Id} ({e.Message}), so every file is as it was.");
        }

        return new SetupResult(null, $"Saved {plan.Id}: {string.Join("; ", plan.Changes)}. Nothing was installed or upgraded; it's checked again.");
    }

    // ---- What an edit reads ----

    private string RepoPath(string relative) => BackendResults.Combine(Context.SourceDirectory, relative, Context.Target);

    // A path in the repo as a person names it: its file name, or mise's config.
    private string Name(string path)
    {
        var relative = Relative(path);
        return relative.StartsWith("dot_config", StringComparison.Ordinal) || relative.StartsWith("private_dot_config", StringComparison.Ordinal) ? MiseConfigName : relative;
    }

    private static string SharedFile(PackageBackend backend) => backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName;

    private static string Label(string file) => file == Workspace.BrewfileName ? "the Brewfile" : file;

    // The WinGet configurations the repo may have: the shared one and each profile's.
    private IEnumerable<string> WingetFiles() =>
        new[] { Workspace.WingetConfigurationName }.Concat(Workspace.ProfileFileProfiles(workspace.Profile is { } own && Profiles.IsValidName(own) ? own : null,
            workspace.RepoProfiles, [], Context.Target.Os).Select(Profiles.WingetConfigurationName));

    // Whether a Brewfile entry is native's package. The same name is the same package whatever its kind, as the catalog
    // groups entries by name (brew "docker" and cask "docker" are one item). A tap's package named in full in one and not
    // the other is the same package only as the same kind of entry: cask "docker" isn't brew "some/tap/docker".
    private static bool SameBrewPackage(NativeEntry entry, NativeEntry native) =>
        string.Equals(entry.Id, native.Id, StringComparison.OrdinalIgnoreCase)
        || ItemCatalog.SamePackage(entry.Id, native.Id) && (entry.Subtype ?? "brew") == (native.Subtype ?? "brew");

    // The files of backend's that list native's package (SameBrewPackage): the shared one and the profiles'.
    private async Task<IReadOnlyList<string>> ListingFilesAsync(PackageBackend backend, NativeEntry native, Func<string, Task<string?>> read)
    {
        var here = workspace.Profile is { } own && Profiles.IsValidName(own) ? own : null;
        var files = new[] { SharedFile(backend) }.Concat(Workspace.ProfileFileProfiles(here, workspace.RepoProfiles, [], Context.Target.Os)
            .Select(p => backend == PackageBackend.Brew ? Profiles.BrewfileName(p) : Profiles.WingetConfigurationName(p)));
        var listing = new List<string>();
        foreach (var file in files)
        {
            if (await read(RepoPath(file)) is not { } text)
            {
                continue;
            }

            var listed = backend == PackageBackend.Brew
                ? BrewfileParser.Declarations(text).Any(e => SameBrewPackage(e, native))
                : WingetConfigurationParser.Parse(text).Packages.Any(p => string.Equals(p.PackageId, native.Id, StringComparison.OrdinalIgnoreCase));
            if (listed)
            {
                listing.Add(file);
            }
        }

        return listing;
    }

    // The WinGet package's settings.version, as its file has it.
    private async Task<string?> WingetPinAsync(CatalogItem winget, Func<string, Task<string?>> read) =>
        await read(RepoPath(winget.Native!.File ?? Workspace.WingetConfigurationName)) is { } yaml
            ? WingetConfigurationParser.Parse(yaml).Packages.FirstOrDefault(p => string.Equals(p.PackageId, winget.Native.Id, StringComparison.OrdinalIgnoreCase))?.Version
            : null;

    // The repo's source path of a file in the home directory, relative to the repo; null when chezmoi can't say.
    private async Task<string?> SourcePathAsync(string target, CancellationToken ct)
    {
        var full = BackendResults.Combine(Context.Target.HomeDirectory, target, Context.Target);
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "source-path", full]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
        return run.Ok && run.Stdout.Trim() is { Length: > 0 } path ? Relative(path) : null;
    }

    // The package as its line has it: a formula, a cask, an App Store app, or a WinGet package. Only its backend and id
    // are read (where it can go, and whether its file can be staged), so an app's store number isn't needed.
    private static PackageRef? Ref(CatalogItem item) => item.Native is not { } native ? null : item.Item.Backend switch
    {
        PackageBackend.Brew => new PackageRef(native.Subtype switch
        {
            "cask" => PackageSourceKind.BrewCask,
            "mas" => PackageSourceKind.MasApp,
            _ => PackageSourceKind.BrewFormula,
        }, native.Id),
        PackageBackend.Winget => new PackageRef(PackageSourceKind.Winget, native.Id),
        _ => null,
    };

    // How the item's file has it: brew "jq", cask "firefox", Git.Git.
    private static string EntryOf(CatalogItem item) =>
        item.Native is not { } native ? item.Id
        : item.Item.Backend == PackageBackend.Brew ? $"{native.Subtype ?? "brew"} \"{native.Id}\""
        : native.Id;

    // A Brewfile line that goes on to the next: its options broken over lines.
    private static bool GoesOn(string brewfile, NativeEntry native)
    {
        var lines = brewfile.Split('\n');
        var at = (native.Location?.Line ?? 0) - 1;
        if (at < 0 || at >= lines.Length)
        {
            return false;
        }

        var line = lines[at].TrimEnd('\r').TrimEnd();
        return line.EndsWith(',') || line.EndsWith('\\');
    }

    private static IReadOnlyList<TargetOs> OwnOs(PackageBackend backend, string? subtype) => RecipeMatch.OwnOs(backend, subtype);

    private static SpecItem? SpecEntry(string yaml, string id) =>
        SpecLoader.Parse(yaml).Spec?.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));

    // Whether the entry says `default: true` itself, rather than the catalog marking the only fnm toolchain so.
    private static bool SpecDefault(string yaml, SpecItem entry)
    {
        var lines = yaml.Split('\n').ToList();
        OpenFlow(lines, entry);
        var (start, end, _) = Block(lines, entry);
        return start >= 0 && KeyLines(lines, start, end, entry.Location.Column - 1, "default").Line >= 0;
    }

    // What an edit has worked out so far: each file's new text (Pending reads it back), what changes where, and its id.
    private sealed class EditWork(string id)
    {
        private readonly List<(string File, List<string> What)> _changes = [];

        public List<(string Path, string Text)> Writes { get; } = [];

        public string Id { get; set; } = id;

        public IReadOnlyList<string> Changes => [.. _changes.Select(c => c.File == "Also" ? $"also {string.Join(", ", c.What)}" : $"{c.File}: {string.Join(", ", c.What)}")];

        public void Change(string file, string what)
        {
            var at = _changes.FindIndex(c => c.File == file);
            if (at < 0)
            {
                _changes.Add((file, [what]));
            }
            else if (!_changes[at].What.Contains(what))
            {
                _changes[at].What.Add(what);
            }
        }
    }

    private string? SpecKeys(string spec, SpecItem entry, List<(string Key, string? Value)> keys, SpecItem expected, EditWork work)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        var (text, problem) = WithKeys(spec, entry, keys, expected);
        if (problem is not null)
        {
            return problem;
        }

        Put(work.Writes, RepoPath(SpecLoader.FileName), text!);
        work.Change(SpecLoader.FileName, string.Join(", ", keys.Select(k => k.Value is null ? $"{k.Key} taken out" : k.Key)));
        return null;
    }

    // ---- Text edits, each read back ----

    /// <summary><c>hermitcrab.yaml</c> with <paramref name="entry"/>'s <paramref name="keys"/> set: each key's line (and
    /// a block value's lines under it) replaced, keeping a comment after a one-line value, or added under the entry's last
    /// line; a null value takes the key out. <c>id</c> is on the entry's dash line and is replaced there. Read back: no
    /// errors, the same items in the same order, every other item as it was, and this one as
    /// <paramref name="expected"/>.</summary>
    internal static (string? Text, string? Problem) WithKeys(string yaml, SpecItem entry, IReadOnlyList<(string Key, string? Value)> keys, SpecItem expected) =>
        WithKeys(yaml, [(entry, keys, expected)]);

    /// <summary>Several entries' keys at once, read back together: what one item's change needs of another, such as fnm's
    /// one default moving from one toolchain to the next, which the spec refuses half done.</summary>
    internal static (string? Text, string? Problem) WithKeys(string yaml, IReadOnlyList<(SpecItem Entry, IReadOnlyList<(string Key, string? Value)> Keys, SpecItem Expected)> edits)
    {
        var before = SpecLoader.Parse(yaml).Spec;
        if (before is null)
        {
            return (null, $"{SpecLoader.FileName} has errors, so {edits[0].Entry.Id} can't be edited in it safely; fix it first.");
        }

        var lines = yaml.Split('\n').ToList();

        // From the last entry up, so each one's lines are still where the file had them.
        foreach (var (entry, keys, _) in edits.OrderByDescending(e => e.Entry.Location.Line))
        {
            if (KeysAt(lines, entry, keys) is { } problem)
            {
                return (null, problem);
            }
        }

        var text = string.Join('\n', lines);
        return ReadBackSpec(text, before, edits.ToDictionary(e => e.Entry.Id, e => e.Expected, StringComparer.Ordinal)) is { } unread ? (null, unread) : (text, null);
    }

    private static string? KeysAt(List<string> lines, SpecItem entry, IReadOnlyList<(string Key, string? Value)> keys)
    {
        var (flow, unopened) = OpenFlow(lines, entry);
        if (unopened is not null)
        {
            return unopened;
        }

        var problem = BlockKeysAt(lines, entry, keys);
        if (problem is null && flow is not null)
        {
            CloseFlow(lines, entry, flow);
        }

        return problem;
    }

    private static string? BlockKeysAt(List<string> lines, SpecItem entry, IReadOnlyList<(string Key, string? Value)> keys)
    {
        var (start, end, _) = Block(lines, entry);
        if (start < 0)
        {
            return $"Couldn't find where {entry.Id} starts in {SpecLoader.FileName}; edit it by hand.";
        }

        var indent = entry.Location.Column - 1;
        var cr = lines[start].EndsWith('\r') ? "\r" : "";
        var pad = new string(' ', indent);
        foreach (var (key, value) in keys)
        {
            var (line, stop) = KeyLines(lines, start, end, indent, key);
            if (line == start && key != "id")
            {
                return $"{entry.Id}'s {key} is on its first line in {SpecLoader.FileName}; edit it by hand.";
            }

            if (line < 0)
            {
                if (value is not null)
                {
                    lines.Insert(end, $"{pad}{key}: {value}{cr}");
                    end++;
                }

                continue;
            }

            var lead = line == start ? lines[line][..indent] : pad;
            var comment = stop == line + 1 ? TrailingComment(lines[line].TrimEnd('\r')[(indent + key.Length + 1)..]) : null;
            if (value is null && line == start)
            {
                return $"{entry.Id}'s {key} can't be taken out.";
            }

            lines.RemoveRange(line, stop - line);
            end -= stop - line;
            if (value is not null)
            {
                lines.Insert(line, $"{lead}{key}: {value}{(comment is null ? "" : " " + comment)}{cr}");
                end++;
            }
        }

        return null;
    }

    private static string? ReadBackSpec(string text, MachineSpec before, string id, SpecItem expected, bool added = false) =>
        ReadBackSpec(text, before, new Dictionary<string, SpecItem>(StringComparer.Ordinal) { [id] = expected }, added);

    // The spec as an edit leaves it: no errors, the same items in the same order (the edited ones renamed, or one more
    // when it's new), every other item exactly as it was, and each edited one as expected (keyed by its id before).
    private static string? ReadBackSpec(string text, MachineSpec before, IReadOnlyDictionary<string, SpecItem> expected, bool added = false)
    {
        var parsed = SpecLoader.Parse(text);
        if (parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || parsed.Spec is not { } after)
        {
            var ids = string.Join(" and ", expected.Keys);
            return RefusalFor(text, parsed, $"Changing {ids}", $"Changing {ids} would have left {SpecLoader.FileName} unreadable, so nothing was written; edit it by hand.");
        }

        var wanted = before.Items.Select(i => expected.TryGetValue(i.Id, out var changed) ? changed : i)
            .Concat(added ? expected.Values.Where(e => before.Items.All(i => i.Id != e.Id)) : []).Select(Fingerprint).ToList();
        var same = after.Items.Select(Fingerprint).SequenceEqual(wanted, StringComparer.Ordinal);
        return same ? null : $"Couldn't change {string.Join(" and ", expected.Keys)} in {SpecLoader.FileName} cleanly; edit it by hand.";
    }

    // Everything an item says, but where it is.
    private static string Fingerprint(SpecItem i) => string.Join("\u001f",
        i.Id, i.Kind, string.Join(",", i.Os), i.Note, i.Check, i.Apply, i.Expected, i.Tweak, i.TweakVersion, i.Recipe, i.Backend, i.Stage, i.SetupCheck, i.SetupLaunch, i.SetupWait,
        i.SyncRoot, string.Join(",", i.SyncFirst), i.Runtime, i.Via, i.Version, i.Installer, i.Default, i.Path, i.Folder, i.Session, string.Join(",", i.Profiles));

    // A key's lines in an item's block: its own line, and for a value that goes on below it (a block list or mapping, a
    // | or > scalar) the lines under it. (-1, -1) when the block hasn't got it. The entry's first key is on its dash line.
    private static (int Line, int End) KeyLines(List<string> lines, int start, int end, int indent, string key)
    {
        for (var i = start; i < end; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length <= indent || (i != start && line[..indent].Trim().Length > 0)
                || !line[indent..].StartsWith(key + ":", StringComparison.Ordinal)
                || line.Length > indent + key.Length + 1 && line[indent + key.Length + 1] is not (' ' or '\t'))
            {
                continue;
            }

            var value = line[(indent + key.Length + 1)..].Trim();
            var j = i + 1;
            if (value.Length == 0 || value[0] is '|' or '>' or '#')
            {
                var sequence = value.Length == 0 || value[0] == '#';
                while (j < end && (lines[j].Trim().Length == 0 || Spaces(lines[j]) > indent || sequence && Spaces(lines[j]) == indent && lines[j].TrimStart().StartsWith('-')))
                {
                    j++;
                }

                while (j > i + 1 && lines[j - 1].Trim().Length == 0)
                {
                    j--;
                }
            }

            return (i, j);
        }

        return (-1, -1);
    }

    private static int Spaces(string line) => line.TakeWhile(c => c == ' ').Count();

    // The comment after a key's one-line value, quoted or not: `"x" # why` and `[macos] # Macs` give `# why`, `# Macs`.
    internal static string? TrailingComment(string rest)
    {
        var at = 0;
        while (at < rest.Length && rest[at] is ' ' or '\t')
        {
            at++;
        }

        if (at < rest.Length && rest[at] is '"' or '\'')
        {
            var quote = rest[at++];
            while (at < rest.Length)
            {
                if (quote == '"' && rest[at] == '\\')
                {
                    at += 2;
                    continue;
                }

                if (rest[at] == quote)
                {
                    if (quote == '\'' && at + 1 < rest.Length && rest[at + 1] == '\'')
                    {
                        at += 2;
                        continue;
                    }

                    at++;
                    break;
                }

                at++;
            }

            var after = rest[Math.Min(at, rest.Length)..].Trim();
            return after.StartsWith('#') ? after : null;
        }

        var hash = rest.IndexOf(" #", StringComparison.Ordinal);
        return hash >= 0 ? rest[(hash + 1)..].Trim() : rest.TrimStart().StartsWith('#') ? rest.Trim() : null;
    }

    /// <summary>A Brewfile line moved from <paramref name="from"/> to the end of <paramref name="to"/> (null: a new file),
    /// as it is, its comment and link with it, in the line endings of the file it goes to. Read back: one entry fewer in
    /// the one, one more in the other, the same kind, name and link.</summary>
    internal static (string? From, string? To, string? Problem) MoveBrewLine(string from, string? to, string id, string word, string fromName, string toName)
    {
        var entry = BrewfileParser.Declarations(from).FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) && (e.Subtype ?? "brew") == word);
        if (entry?.Location is not { } location)
        {
            return (null, null, $"Couldn't find {word} \"{id}\" in {Label(fromName)}; edit it by hand.");
        }

        if (to is not null && BrewfileParser.Parse(to).Entries.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, null, $"{id} is already in {Label(toName)}.");
        }

        var line = from.Split('\n')[location.Line - 1].TrimEnd('\r');
        var (left, problem) = WithoutBrewEntries(from, new HashSet<string>([entry.Id], StringComparer.Ordinal), fromName);
        if (problem is not null)
        {
            return (null, null, problem);
        }

        var nl = to is not null && to.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var moved = to is null ? line + "\n" : (to.Length == 0 || to.EndsWith('\n') ? to : to + nl) + line + nl;
        var before = to is null ? [] : BrewfileParser.Parse(to).Entries;
        var after = BrewfileParser.Parse(moved).Entries;
        return after.Count == before.Count + 1 && after.Count(e => e.Id == entry.Id && e.Subtype == entry.Subtype && e.Link == entry.Link) == 1
            ? (left, moved, null)
            : (null, null, $"Couldn't move {word} \"{id}\" to {Label(toName)} cleanly; move it by hand.");
    }

    /// <summary>A WinGet resource moved from <paramref name="from"/> to the end of <paramref name="to"/>'s resources (null:
    /// a new configuration), every line of it, indented as that file's resources are, in its line endings. Read back: one
    /// resource fewer in the one, one more in the other, with the same id, package and version.</summary>
    internal static (string? From, string? To, string? Problem) MoveWingetResource(string from, string? to, string packageId, string fromName, string toName)
    {
        var resource = WingetConfigurationParser.Parse(from).Packages.FirstOrDefault(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase));
        if (resource is null)
        {
            return (null, null, $"Couldn't find {packageId} in {fromName}; edit it by hand.");
        }

        var lines = from.Split('\n').ToList();
        var (start, stop, dash) = ResourceLines(lines, resource);
        if (dash < 0)
        {
            return (null, null, $"Couldn't find where {packageId} starts in {fromName}; edit it by hand.");
        }

        var block = lines.GetRange(start, stop - start).Select(l => l.TrimEnd('\r')).ToList();
        var (left, problem) = WithoutWingetPackages(from, new HashSet<string>([resource.PackageId], StringComparer.Ordinal), fromName);
        if (problem is not null)
        {
            return (null, null, problem);
        }

        var target = to ?? RepoSetup.WingetConfiguration([]);
        var before = to is null ? [] : WingetConfigurationParser.Parse(to).Packages;
        if (before.Any(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, null, $"{packageId} is already in {toName}.");
        }

        var targetLines = target.Split('\n').ToList();
        var nl = target.Contains("\r\n", StringComparison.Ordinal) ? "\r" : "";
        string moved;
        if (ResourcesKey(target) is (var key, YamlDotNet.RepresentationModel.YamlSequenceNode { Children.Count: 0 }) && EmptyResourcesKey().Match(targetLines[key]) is { Success: true } empty)
        {
            var indent = empty.Groups["indent"].Value.Length + 2;
            targetLines[key] = $"{empty.Groups["indent"].Value}resources:{empty.Groups["comment"].Value}{empty.Groups["cr"].Value}";
            targetLines.InsertRange(key + 1, Shift(block, dash, indent).Select(l => l + nl));
            moved = string.Join('\n', targetLines);
        }
        else
        {
            var first = targetLines.FirstOrDefault(l => l.TrimStart().StartsWith("- resource:", StringComparison.Ordinal));
            var indent = first is null ? 4 : Spaces(first);
            var text = target.Length == 0 || target.EndsWith('\n') ? target : target + nl + "\n";
            moved = text + string.Concat(Shift(block, dash, indent).Select(l => l + nl + "\n"));
        }

        var after = WingetConfigurationParser.Parse(moved);
        return !after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) && after.Packages.Count == before.Count + 1
            && after.Packages.Count(p => p.PackageId == resource.PackageId && p.ResourceId == resource.ResourceId && p.Version == resource.Version) == 1
            ? (left, moved, null)
            : (null, null, $"Couldn't move {packageId} to {toName} cleanly; move it by hand.");

        // The block's lines a dash's column from one indent to another.
        static IEnumerable<string> Shift(List<string> block, int from, int to) =>
            block.Select(l => l.Trim().Length == 0 ? "" : to >= from ? new string(' ', to - from) + l : l[Math.Min(from - to, Spaces(l))..]);
    }

    /// <summary>A WinGet configuration with <paramref name="packageId"/>'s <c>settings.version</c> set to
    /// <paramref name="version"/>, or taken out when it's null: the key's line replaced (its comment kept), or added under
    /// <c>settings.id</c>. Read back: the same resources in the same order, only this one's version changed.</summary>
    internal static (string? Text, string? Problem) WithWingetVersion(string yaml, string packageId, string? version, string name = Workspace.WingetConfigurationName)
    {
        var before = WingetConfigurationParser.Parse(yaml).Packages;
        var resource = before.FirstOrDefault(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase));
        if (resource is null)
        {
            return (null, $"Couldn't find {packageId} in {name}; edit it by hand.");
        }

        var lines = yaml.Split('\n').ToList();
        var (start, stop, dash) = ResourceLines(lines, resource);
        var settings = Enumerable.Range(start + 1, Math.Max(0, stop - start - 1)).FirstOrDefault(i => lines[i].TrimStart().StartsWith("settings:", StringComparison.Ordinal), -1);
        if (dash < 0 || settings < 0 || lines[settings].TrimEnd('\r').Trim() is var header && header != "settings:" && !header.StartsWith("settings: #", StringComparison.Ordinal))
        {
            return (null, $"{packageId}'s settings in {name} aren't written as a block, so its version is changed there by hand.");
        }

        var cr = lines[settings].EndsWith('\r') ? "\r" : "";
        var under = Spaces(lines[settings]);
        var children = Enumerable.Range(settings + 1, Math.Max(0, stop - settings - 1)).TakeWhile(i => lines[i].Trim().Length == 0 || Spaces(lines[i]) > under).ToList();
        var childIndent = children.Where(i => lines[i].Trim().Length > 0).Select(i => Spaces(lines[i])).DefaultIfEmpty(under + 2).First();
        var pin = children.FirstOrDefault(i => Spaces(lines[i]) == childIndent && lines[i].TrimStart().StartsWith("version:", StringComparison.Ordinal), -1);
        var value = version is null ? null : $"{new string(' ', childIndent)}version: \"{version}\"";
        if (pin >= 0)
        {
            var comment = TrailingComment(lines[pin].TrimEnd('\r').Trim()["version:".Length..]);
            lines.RemoveAt(pin);
            if (value is not null)
            {
                lines.Insert(pin, value + (comment is null ? "" : " " + comment) + cr);
            }
        }
        else if (value is not null)
        {
            var id = children.FirstOrDefault(i => Spaces(lines[i]) == childIndent && lines[i].TrimStart().StartsWith("id:", StringComparison.Ordinal), -1);
            lines.Insert(id >= 0 ? id + 1 : children.Where(i => lines[i].Trim().Length > 0).DefaultIfEmpty(settings).Last() + 1, value + cr);
        }

        var text = string.Join('\n', lines);
        var after = WingetConfigurationParser.Parse(text);
        var same = !after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) && after.Packages.Count == before.Count
            && after.Packages.Zip(before).All(p => p.First.PackageId == p.Second.PackageId && p.First.ResourceId == p.Second.ResourceId
                && (p.Second == resource ? p.First.Version == version : p.First.Version == p.Second.Version));
        return same ? (text, null) : (null, $"Couldn't change {packageId}'s version in {name} cleanly; edit it by hand.");
    }

    /// <summary>A WinGet configuration with the resource for <paramref name="old"/> installing <paramref name="next"/>
    /// instead: its <c>settings.id</c>, and its own <c>id</c> when that was the package's. What a toolchain's new version
    /// is on Windows (<c>Microsoft.DotNet.SDK.10</c> to <c>.11</c>). Read back.</summary>
    internal static (string? Text, string? Problem) WithWingetPackageId(string yaml, string old, string next, string name = Workspace.WingetConfigurationName)
    {
        var before = WingetConfigurationParser.Parse(yaml).Packages;
        var resource = before.FirstOrDefault(p => string.Equals(p.PackageId, old, StringComparison.OrdinalIgnoreCase));
        if (resource is null)
        {
            return (null, $"Couldn't find {old} in {name}; edit it by hand.");
        }

        if (before.Any(p => string.Equals(p.PackageId, next, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, $"{next} is already in {name}.");
        }

        var lines = yaml.Split('\n').ToList();
        var (start, stop, _) = ResourceLines(lines, resource);
        for (var i = start + 1; i < stop; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("id:", StringComparison.Ordinal) && string.Equals(trimmed["id:".Length..].Split('#')[0].Trim().Trim('"', '\''), old, StringComparison.OrdinalIgnoreCase))
            {
                var comment = TrailingComment(trimmed["id:".Length..]);
                lines[i] = $"{line[..Spaces(line)]}id: {next}{(comment is null ? "" : " " + comment)}{(lines[i].EndsWith('\r') ? "\r" : "")}";
            }
        }

        var text = string.Join('\n', lines);
        var after = WingetConfigurationParser.Parse(text);
        var renamed = resource.ResourceId is { } own && string.Equals(own, old, StringComparison.OrdinalIgnoreCase) ? next : resource.ResourceId;
        var same = !after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) && after.Packages.Count == before.Count
            && after.Packages.Zip(before).All(p => p.Second == resource
                ? p.First.PackageId == next && p.First.ResourceId == renamed && p.First.Version == p.Second.Version
                : p.First == p.Second with { Location = p.First.Location });
        return same ? (text, null) : (null, $"Couldn't change {old} to {next} in {name} cleanly; edit it by hand.");
    }

    /// <summary>mise's config with <paramref name="tool"/> at <paramref name="version"/>: its <c>tool = "…"</c> line's
    /// string changed, the rest of the line (a comment) kept. A tool written as a table or a list of versions is refused.
    /// Read back: the same tools in the same order, only this one's version changed.</summary>
    internal static (string? Text, string? Problem) WithMiseVersion(string config, string tool, string version)
    {
        var before = MiseConfigParser.ReadTools(config);
        if (before.FirstOrDefault(t => string.Equals(t.Entry.Id, tool, StringComparison.OrdinalIgnoreCase)) is not { Entry: { } entry } found)
        {
            return (null, $"Couldn't find {tool} written out in the source of mise's config; edit it by hand.");
        }

        var lines = config.Split('\n');
        var match = found.EndLine == found.FirstLine + 1 ? MiseLine().Match(lines[found.FirstLine]) : Match.Empty;
        if (!match.Success)
        {
            return (null, $"{tool} is written as a table or a list in mise's config, so its version is changed there by hand.");
        }

        var value = match.Groups["value"];
        var quote = match.Groups["q"].Value;
        lines[found.FirstLine] = lines[found.FirstLine][..value.Index] + version.Replace(quote, "", StringComparison.Ordinal) + lines[found.FirstLine][(value.Index + value.Length)..];
        var text = string.Join('\n', lines);
        var after = MiseConfigParser.ReadTools(text);
        var same = after.Count == before.Count
            && after.Zip(before).All(p => p.First.Entry.Id == p.Second.Entry.Id
                && (p.Second.Entry == entry ? p.First.Entry.Requested.SequenceEqual([version]) : p.First.Entry.Requested.SequenceEqual(p.Second.Entry.Requested)));
        return same ? (text, null) : (null, $"Couldn't change {tool}'s version in mise's config cleanly; edit it by hand.");
    }

    // `node = "22"`, `"npm:prettier" = 'latest'  # why`: the key, then one quoted string.
    [GeneratedRegex("""^\s*(?:"[^"]+"|'[^']+'|[A-Za-z0-9_:@./+-]+)\s*=\s*(?<q>["'])(?<value>[^"'\r]*)\k<q>\s*(?:#.*)?\r?$""")]
    private static partial Regex MiseLine();

    // A version WinGet takes in settings.version, plain enough to go in double quotes as it is.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._+-]*$")]
    private static partial Regex WingetVersion();
}
