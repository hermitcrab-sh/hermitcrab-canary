using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A newer version of the library entry an item pins, as the person reads it before accepting it: the question,
/// what it is in one line, every change it makes on every OS it's for, and why it can't be accepted here when it can't.
/// Nothing is written until <see cref="RepoActions.AcceptNewerAsync"/>.</summary>
/// <param name="Title">The question: <c>Move to tailscale@2?</c></param>
/// <param name="What">One line: which entry and version, and that it reaches every machine.</param>
/// <param name="Details">What it moves, what it leaves, and each change, line by line.</param>
/// <param name="Refusal">Why accepting it here would be refused; null when it can be.</param>
/// <param name="From">The version the item pins.</param>
/// <param name="To">The version it would pin.</param>
public sealed record LibraryReview(string Title, string What, IReadOnlyList<string> Details, string? Refusal, LibraryRef From, LibraryRef To);

/// <summary>
/// Newer versions of what the repo pins from the library: a package's <c>recipe:</c> and a setting's <c>tweak:</c>. A
/// newer version is only ever offered (<see cref="NewerFor"/>), shown (<see cref="ReviewNewerAsync"/>) and, when the
/// person says yes, written (<see cref="AcceptNewerAsync"/>). It never changes an item's state or the counts, and
/// nothing moves a pin by itself, or down.
/// </summary>
public sealed partial class RepoActions
{
    /// <summary>The library the repo's pins are read against: null for the one in use (<see cref="LibraryLoader.Current"/>);
    /// a test gives its own.</summary>
    public LibraryFile? Library { get; init; }

    private LibraryFile InUse => Library ?? LibraryLoader.Current;

    /// <summary><see cref="NewerFor(CatalogItem, LibraryFile?)"/> against <see cref="Library"/>.</summary>
    public LibraryRef? Newer(CatalogItem item) => NewerFor(item, Library);

    /// <summary>The newer version the library in use has of what <paramref name="item"/> pins: its recipe's
    /// (<see cref="RecipeMatch.Newer"/>) or its setting's (<see cref="TweakCatalog.Newer"/>). Null for none.</summary>
    public static LibraryRef? NewerFor(CatalogItem item, LibraryFile? library = null) => item switch
    {
        { InSpec: true, Kind: ItemKind.Package } => RecipeMatch.Newer(item, library)?.Ref,
        { InSpec: true, Kind: ItemKind.Setting } => TweakCatalog.Newer(item.Item, library)?.Ref,
        _ => null,
    };

    /// <summary>What accepting <see cref="NewerFor"/> would change, for the person to read first. Null when there's no
    /// newer version. Reads the repo, writes nothing.</summary>
    public async Task<LibraryReview?> ReviewNewerAsync(CatalogItem item, CancellationToken ct = default)
    {
        if (item is { InSpec: true, Kind: ItemKind.Package, Item.Recipe: { } pinned } && RecipeMatch.Newer(item, Library) is { } to && RecipeCatalog.Find(pinned, Library) is { } from)
        {
            return RecipeReview(from, to);
        }

        if (item is { InSpec: true, Kind: ItemKind.Setting } && TweakCatalog.Newer(item.Item, Library) is { } next && TweakCatalog.ForSetting(item.Item, item.Item.Os[0], InUse) is { } current)
        {
            var plan = await PlanSettingMoveAsync(item.Id, next.Ref, ct).ConfigureAwait(false);
            return SettingReview(item.Item, current, next, plan.Problem);
        }

        return null;
    }

    /// <summary>
    /// Move what <paramref name="item"/> pins to <paramref name="to"/>, which the person reviewed and said yes to. Worked
    /// out again from the files as they are: refused, with nothing written, unless <paramref name="to"/> is still the
    /// newer version the library has for it (so never a lower one, or the one it pins), and the repo still pins what the
    /// review showed. A recipe moves on every package item pinned to the same version that the new one fits; the others
    /// stay. A setting moves its check, its pin and its script together, every file or none.
    /// </summary>
    public Task<SetupResult> AcceptNewerAsync(CatalogItem item, LibraryRef to, CancellationToken ct = default) => item.Kind switch
    {
        ItemKind.Package => MoveRecipeAsync(item, to, ct),
        ItemKind.Setting => MoveSettingAsync(item, to, ct),
        _ => Task.FromResult(new SetupResult($"{item.Id} pins nothing from the library.")),
    };

    // The spec's package items pinned to from, split by whether `to` fits them on every OS they're for.
    private (List<CatalogItem> Moves, List<CatalogItem> Stays) Pinned(LibraryRef from, Recipe to, IEnumerable<SpecItem>? entries = null)
    {
        var all = workspace.AllItems.Where(i => i.InSpec).ToList();
        var pinned = (entries ?? all.Select(i => i.Item))
            .Where(e => e.Kind == ItemKind.Package && e.Recipe == from)
            .Select(e => all.FirstOrDefault(i => i.Id == e.Id && i.Kind == ItemKind.Package) is { } known ? known with { Item = e } : new CatalogItem(e, null) { InSpec = true })
            .ToList();
        var moves = pinned.Where(i => RecipeMatch.Covers(to, i.Item.Backend ?? PackageBackend.Brew, i.Id, RecipeMatch.OsesOf(i))).ToList();
        return (moves, [.. pinned.Except(moves)]);
    }

    private LibraryReview RecipeReview(Recipe from, Recipe to)
    {
        var (moves, stays) = Pinned(from.Ref, to);
        var details = new List<string> { $"Moves {LibraryText.Join([.. moves.Select(m => m.Id)])} from version {from.Version} to version {to.Version}." };
        foreach (var move in moves)
        {
            if (move.Item.SetupCheck is not null)
            {
                details.Add($"{move.Id} uses its own setup-check, which still wins over the recipe's, so its check stays as it is.");
            }

            if (move.Item.SetupLaunch is not null)
            {
                details.Add($"{move.Id} uses its own setup-launch, which still wins over the recipe's, so what opens it stays as it is.");
            }
        }

        foreach (var stay in stays)
        {
            details.Add($"{stay.Id} stays on {from.Ref}: version {to.Version} has nothing for it on every OS it's for.");
        }

        // The pin is in the repo but the commands come from each machine's library, which may not have them yet.
        details.Add(Elsewhere(to.Version));
        details.Add("");
        details.AddRange(LibraryText.Changes(from, to));
        return new LibraryReview($"Move to {to.Ref}?",
            $"Version {to.Version} of the {LibraryText.Line(to.Title)} recipe, for every machine this repo sets up.", details, null, from.Ref, to.Ref);
    }

    private static LibraryReview SettingReview(SpecItem item, Tweak from, Tweak to, string? refusal)
    {
        var os = item.Os[0];
        var details = to.ByHand is not null && refusal is null ? new List<string>
        {
            $"Moves {item.Id} from version {from.Version} to version {to.Version}: its check in {SpecLoader.FileName}. You still make the choice in Settings yourself.",
            "",
        } : new List<string>
        {
            $"Moves {item.Id} from version {from.Version} to version {to.Version}: its check in {SpecLoader.FileName}, and its script, which runs again on each {Counterparts.OsName(os)} machine's next apply.",
            refusal ?? "Undo still puts back what was there before HermitCrab set it: the new version saves the same value first.",
            "",
        };
        if (refusal is null && NoteAfterMove(item, from, to) is { } note)
        {
            details.Insert(details.Count - 1, $"Its note, the old title, becomes the new one: {LibraryText.Line(note)}.");
        }

        details.AddRange(LibraryText.Changes(from, to));
        return new LibraryReview($"Move {item.Id} to {to.Ref}?",
            $"Version {to.Version} of {LibraryText.Line(to.Title)}, for every {Counterparts.OsName(os)} machine this repo sets up.", details, refusal, from.Ref, to.Ref);
    }

    private async Task<SetupResult> MoveRecipeAsync(CatalogItem item, LibraryRef to, CancellationToken ct)
    {
        var path = RepoPath(SpecLoader.FileName);
        var yaml = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (yaml is null || SpecLoader.Parse(yaml, path) is not { Spec: { } spec } parsed || parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new SetupResult($"{SpecLoader.FileName} has errors, so nothing in it can be changed safely; fix it first.");
        }

        // What the person reviewed: the item still pins that version, and `to` is still the newer one the library has.
        var entry = spec.Items.FirstOrDefault(i => i.Id == item.Id && i.Kind == ItemKind.Package);
        if (entry?.Recipe is not { } pinned || pinned != item.Item.Recipe)
        {
            return new SetupResult($"{item.Id}'s recipe changed in {SpecLoader.FileName} since it was read, so nothing was written. Look at it again.");
        }

        if (RecipeMatch.Newer(item with { Item = entry }, Library) is not { } newer || newer.Ref != to)
        {
            return new SetupResult($"{to} isn't a newer version of {item.Id}'s recipe that fits it, so nothing was written.");
        }

        var (moves, _) = Pinned(pinned, newer, spec.Items);
        var edits = moves.Select(m => (Entry: m.Item, Keys: (IReadOnlyList<(string Key, string? Value)>)[("recipe", to.ToString())], Expected: m.Item with { Recipe = to })).ToList();
        var (text, problem) = WithKeys(yaml, edits);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) != yaml)
        {
            return new SetupResult($"{SpecLoader.FileName} changed while it was being written, so nothing was. Look at it again.");
        }

        await Context.Transport.WriteFileAsync(path, text!, ct).ConfigureAwait(false);
        return new SetupResult(null,
            $"Moved {LibraryText.Join([.. moves.Select(m => m.Id)])} to {to} in {SpecLoader.FileName}, uncommitted until you save it. {Elsewhere(to.Version)}");
    }

    private static string Elsewhere(int version) =>
        $"This machine's library has version {version}; another machine whose library hasn't got it yet shows check failed for it until its library or HermitCrab updates.";

    private async Task<SetupResult> MoveSettingAsync(CatalogItem item, LibraryRef to, CancellationToken ct)
    {
        var plan = await PlanSettingMoveAsync(item.Id, to, ct).ConfigureAwait(false);
        if (plan.Problem is { } problem)
        {
            return new SetupResult(problem);
        }

        var changed = new List<(string Path, string? Text)>();
        try
        {
            foreach (var (file, before, after) in plan.Writes)
            {
                if (await Context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false) != before)
                {
                    throw new IOException($"{Name(file)} changed while it was being written.");
                }

                await Context.Transport.WriteFileAsync(file, after, ct).ConfigureAwait(false);
                changed.Add((file, before));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await RestoreAsync(changed).ConfigureAwait(false);
            return new SetupResult($"Couldn't move {item.Id} to {to}, so every file is as it was. {ex.Message}");
        }

        return new SetupResult(null, plan.Writes.Count == 1
            ? $"Moved {item.Id} to {to}: its check in {SpecLoader.FileName}, uncommitted until you save it."
            : $"Moved {item.Id} to {to}: its check in {SpecLoader.FileName} and its script, uncommitted until you save it. f sets it again.");
    }

    /// <summary>What moving a setting to <paramref name="to"/> writes: its script, then <c>hermitcrab.yaml</c>. Refused
    /// unless <paramref name="to"/> is still its newer version, the script is the one HermitCrab wrote for the version it
    /// pins (not changed by hand, and not shared), and Undo would still work: both versions save the same value first.</summary>
    private async Task<(string? Problem, IReadOnlyList<(string Path, string? Before, string After)> Writes)> PlanSettingMoveAsync(string id, LibraryRef to, CancellationToken ct)
    {
        static (string?, IReadOnlyList<(string, string?, string)>) Refuse(string why) => (why, []);

        var path = RepoPath(SpecLoader.FileName);
        var yaml = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (yaml is null || SpecLoader.Parse(yaml, path) is not { Spec: { } spec } parsed || parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return Refuse($"{SpecLoader.FileName} has errors, so nothing in it can be changed safely; fix it first.");
        }

        var entry = spec.Items.FirstOrDefault(i => i.Id == id && i.Kind == ItemKind.Setting);
        if (entry is not { Os: [var os] } || TweakCatalog.ForSetting(entry, os, InUse) is not { } from)
        {
            return Refuse($"{id} isn't a setting from the library any more, so it isn't moved.");
        }

        if (TweakCatalog.Newer(entry, Library) is not { } next || next.Ref != to)
        {
            return Refuse($"{to} isn't a newer version of {id}, so nothing was written.");
        }

        if (from.HasScript != next.HasScript)
        {
            return Refuse($"Version {next.Version} is set a different way. To use it, remove {id} and add it again from the library.");
        }

        if (!SavesTheSame(from.Undo, next.Undo))
        {
            return Refuse($"Version {next.Version} saves a different value before it sets one, so Undo couldn't put back what was there before. To use it, remove {id} and add it again from the library.");
        }

        var note = NoteAfterMove(entry, from, next);
        var expected = entry with { Check = next.Check.Trim(), Tweak = next.Id, TweakVersion = next.Version, Note = note ?? entry.Note };
        List<(string Key, string? Value)> keys = [("check", Quote(expected.Check)), ("tweak", Quote(next.Ref.ToString()))];
        if (note is not null)
        {
            keys.Add(("note", Quote(note)));
        }

        if (next.ByHand is not null)
        {
            if (entry.Apply is not null)
            {
                return Refuse($"{id} has its own script, so it isn't moved here; edit it by hand.");
            }

            var (moved, why) = WithKeys(yaml, entry, keys, expected);
            return why is null ? (null, [(path, yaml, moved!)]) : Refuse(why);
        }

        var script = ScriptPath(entry.Id, os);
        if (entry is not { Stage: null, SetupLaunch: null, Expected: null } || !string.Equals(entry.Apply, script, StringComparison.Ordinal)
            || spec.Items.Any(i => i != entry && string.Equals(i.Apply, entry.Apply, StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse($"{id} has more than the library gave it (its own script, stage or expected value), so it isn't moved here; edit it by hand.");
        }

        var scriptFile = RepoPath(script);
        var before = await Context.Transport.ReadFileAsync(scriptFile, ct).ConfigureAwait(false);
        if (SettingScript(from, entry.Profiles, os) is not { } wrote || before is null || RepoSetup.Lf(before) != wrote || SettingScript(next, entry.Profiles, os) is not { } after)
        {
            return Refuse($"{script} isn't the script HermitCrab wrote for {from.Ref} (it's missing or was changed), so it's kept and nothing was written.");
        }

        var (text, problem) = WithKeys(yaml, entry, keys, expected);
        if (problem is not null)
        {
            return Refuse(problem);
        }

        return (null, [(scriptFile, before, after), (path, yaml, text!)]);
    }

    // The add screen writes the setting's title as its note for a choice and on Windows, and its description otherwise. A
    // note that still reads exactly the old title follows the new version's title (a corrected time, say); any other note,
    // a description or one the person wrote or changed, stays. Null when it stays.
    private static string? NoteAfterMove(SpecItem entry, Tweak from, Tweak to) =>
        entry.Note is { } note && string.Equals(note, from.Title, StringComparison.Ordinal) && !string.Equals(from.Title, to.Title, StringComparison.Ordinal)
            ? to.Title : null;

    // Undo puts back what the first apply saved: a new version must save the same value, in the same place.
    private static bool SavesTheSame(TweakUndo? a, TweakUndo? b) => a is null || b is null
        ? a is null && b is null
        : (a.Slot, a.Domain, a.Key, a.CurrentHost) == (b.Slot, b.Domain, b.Key, b.CurrentHost)
            && (a.Registry ?? []).SequenceEqual(b.Registry ?? []);

    // The script HermitCrab writes for a library setting: what was there saved first (for Undo), then the set command,
    // for this setting's machines. A Mac setting written for some profiles only isn't one HermitCrab writes.
    private static string? SettingScript(Tweak tweak, IReadOnlyList<string> profiles, TargetOs os)
    {
        if (os == TargetOs.Windows)
        {
            return WindowsScript(tweak, profiles);
        }

        if (profiles.Count > 0)
        {
            return null;
        }

        var command = tweak.Set.Trim();
        if (tweak.Undo is { } undo)
        {
            command = SettingUndo.SaveScript(undo, os) + "\n" + command;
        }

        return SetScript(command, os);
    }
}
