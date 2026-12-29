using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Catalog;

/// <summary>One item the machine should have, wherever it is listed.</summary>
/// <param name="Item">The spec entry, or for something only a native file lists, an entry made up from it (no
/// note, no location).</param>
/// <param name="Native">Where a native file lists it; null for settings, manual steps and wishes, and for a
/// spec package or dotfile no native file lists.</param>
public sealed record CatalogItem(SpecItem Item, NativeEntry? Native)
{
    public string Id => Item.Id;

    public ItemKind Kind => Item.Kind;

    /// <summary>The spec mentions this item (it may also be in a native file).</summary>
    public bool InSpec { get; init; }

    /// <summary>The other OS's package for the same app, which the Brewfile links this one to
    /// (<see cref="PackageLinks"/>): the WinGet package of a Homebrew item on a Mac or Linux, the Homebrew one of a WinGet
    /// item on Windows. It has no item of its own in <see cref="ItemCatalogResult.Items"/>; null for an item with no
    /// link.</summary>
    public CatalogItem? Linked { get; init; }

    /// <summary>What the package's recipe (<see cref="SpecItem.Recipe"/>) gives it on this machine's OS; null for an item
    /// that names none, or whose recipe gives it nothing here (<see cref="RecipeProblem"/>).</summary>
    public RecipeSetup? Recipe { get; init; }

    /// <summary>Why the recipe the item names gives it nothing here, in words for the person: the library hasn't got that
    /// recipe or version, or it has nothing for this package on this OS. Such an item can't be checked, and so never counts
    /// as set up.</summary>
    public string? RecipeProblem { get; init; }

    /// <summary>For a library setting only a person can change: what to open and choose. Like a recipe's part, it comes
    /// from the library and never from the spec.</summary>
    public TweakByHand? ByHand { get; init; }

    /// <summary>The setup check: the spec's own <c>setup-check</c>, else its recipe's, else the check of a setting done by
    /// hand.</summary>
    public string? SetupCheck => Item.SetupCheck ?? Recipe?.Check ?? (ByHand is null ? null : Item.Check);

    /// <summary>What setup offers to open: the spec's own <c>setup-launch</c>, else its recipe's, else the settings page of a
    /// setting done by hand.</summary>
    public string? SetupLaunch => Item.SetupLaunch ?? Recipe?.Launch ?? (ByHand is null ? null : SettingsPage.Command(ByHand.Page));
}

/// <summary>Every item, merged, plus what didn't line up.</summary>
/// <param name="Items">One per app: an item linked to another OS's package stands for both
/// (<see cref="CatalogItem.Linked"/>).</param>
/// <param name="Diagnostics">What didn't line up.</param>
public sealed record ItemCatalogResult(IReadOnlyList<CatalogItem> Items, IReadOnlyList<SpecDiagnostic> Diagnostics);

/// <summary>
/// Merges the spec with the native files. Packages and dotfiles live in their native files; a spec entry for
/// one adds metadata and optional package setup, alongside the spec's own settings, manual steps and wishes.
/// </summary>
public static class ItemCatalog
{
    /// <param name="spec">The parsed spec.</param>
    /// <param name="sources">The native files read, shared and profiles'.</param>
    /// <param name="profile">This machine's profile. Where several files list a package, its item is checked against
    /// this profile's file first, then the shared one.</param>
    /// <param name="os">This machine's OS, which decides what a toolchain's "official" installer is here and which part of
    /// a recipe a package gets; null leaves a toolchain only mise's entry and recipes unread (tests that don't care which OS).</param>
    /// <param name="library">Where recipes come from; null for <see cref="LibraryLoader.Current"/>.</param>
    public static ItemCatalogResult Build(MachineSpec spec, IReadOnlyList<NativeSource> sources, string? profile = null, TargetOs? os = null,
        LibraryFile? library = null)
    {
        var items = new List<CatalogItem>();
        var diagnostics = new List<SpecDiagnostic>();
        var claimed = new HashSet<NativeEntry>(ReferenceEqualityComparer.Instance);

        // fnm has one default Node: the toolchain marked so, or the only one this machine has.
        var soleFnm = spec.Items
            .Where(i => i is { Kind: ItemKind.Toolchain, Via: ToolchainInstaller.Fnm } && (os is not { } here || i.AppliesTo(here)) && i.AppliesToProfile(profile))
            .GroupBy(i => i.Runtime, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .Select(g => g.Single())
            .ToHashSet(ReferenceEqualityComparer.Instance);

        foreach (var item in spec.Items)
        {
            if (item.Kind == ItemKind.Toolchain)
            {
                items.Add(Toolchain(soleFnm.Contains(item) ? item with { Default = true } : item, sources, profile, os, claimed, diagnostics));
                continue;
            }

            if (item.Kind is not (ItemKind.Package or ItemKind.Dotfile or ItemKind.Font))
            {
                items.Add(new CatalogItem(item, null) { InSpec = true });
                continue;
            }

            var relevant = sources.Where(s => s.Supplies == (item.Kind, item.Kind == ItemKind.Package ? item.Backend : null)).ToList();
            var matching = relevant
                .SelectMany(s => s.Entries)
                .Where(entry => !claimed.Contains(entry) && Matches(item, entry))
                .ToList();
            var native = matching
                .Where(entry => ForItsProfiles(item, entry))
                .OrderBy(entry => Preference(entry, profile))
                .FirstOrDefault();

            if (native is null)
            {
                // Only a source that was actually read can be missing something. The WinGet YAML isn't read on a
                // Mac, so a winget package there is "can't check here", not "not in the file".
                if (relevant.Count > 0)
                {
                    diagnostics.Add(new SpecDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Item `{item.Id}` is in {SpecLoader.FileName} but not in {string.Join(" or ", relevant.Select(s => s.Name))}, so nothing installs it.",
                        item.Location));
                }

                items.Add(new CatalogItem(item, null) { InSpec = true });
                continue;
            }

            // The item stands for the package in every file that lists it, so none of them becomes a second item with
            // the same id (two results for one id in the fleet file, the last one winning).
            claimed.UnionWith(matching);
            if (item.Profiles.Count > 0 && matching.FirstOrDefault(e => !ForItsProfiles(item, e)) is { } elsewhere)
            {
                diagnostics.Add(new SpecDiagnostic(
                    DiagnosticSeverity.Warning,
                    $"Item `{item.Id}` is for the {string.Join(" and ", item.Profiles)} profile{(item.Profiles.Count == 1 ? "" : "s")} in {SpecLoader.FileName}, but {elsewhere.File} lists it too; it's checked only where {SpecLoader.FileName} says.",
                    item.Location));
            }

            var merged = native.Session == SessionRequirement.Local ? item with { Session = SessionRequirement.Local } : item;
            if (merged.Os.Count == 0 && native.Os.Count > 0)
            {
                merged = merged with { Os = native.Os };
            }

            if (merged.Profiles.Count == 0 && ProfilesOf(matching) is { Count: > 0 } listedFor)
            {
                merged = merged with { Profiles = listedFor };
            }

            items.Add(new CatalogItem(merged, native) { InSpec = true });
        }

        // What only the native files list: one item per package, however many files list it. A package in the shared
        // file is everyone's; one only in profiles' files is theirs, checked against this machine's when it's one.
        var unclaimed = sources
            .SelectMany(source => source.Entries.Where(e => !claimed.Contains(e)).Select(entry => (source.Supplies, entry)))
            .GroupBy(x => (x.Supplies.Kind, x.Supplies.Backend, x.Supplies.Kind == ItemKind.Dotfile ? x.entry.Id : x.entry.Id.ToLowerInvariant()));
        foreach (var group in unclaimed)
        {
            var (kind, backend, _) = group.Key;
            var entries = group.Select(x => x.entry).ToList();
            var entry = entries.OrderBy(e => Preference(e, profile)).First();
            var item = kind == ItemKind.Dotfile
                ? new SpecItem(entry.Id, kind) { Path = "~/" + entry.Id, Session = entry.Session }
                : kind == ItemKind.Font
                ? new SpecItem(entry.Id, kind) { Path = entry.Id, Os = entry.Os }
                : new SpecItem(entry.Id, kind) { Backend = backend, Session = entry.Session, Profiles = ProfilesOf(entries), Os = entry.Os };
            items.Add(new CatalogItem(item, entry));
        }

        // A recipe's part is per OS, so it's read once the machine is known.
        for (var i = 0; i < items.Count && os is { } target; i++)
        {
            if (items[i].Item.Recipe is not null)
            {
                var (setup, problem) = RecipeCatalog.Resolve(items[i].Item, target, library);
                items[i] = items[i] with { Recipe = setup, RecipeProblem = problem };
            }
            else if (TweakCatalog.ByHandFor(items[i].Item, target, library) is { } byHand)
            {
                items[i] = items[i] with { ByHand = byHand };
            }
        }

        return new ItemCatalogResult(Link(items, sources, os), diagnostics);
    }

    /// <summary>
    /// Folds each pair the Brewfile links (<see cref="PackageLinks"/>) into one item: this OS's package, with the other
    /// OS's as its <see cref="CatalogItem.Linked"/>. On Windows that's the WinGet item, elsewhere the Homebrew one. Each
    /// keeps its own id, so fleet files, notes and spec entries name it as before. Only a formula's or cask's link counts,
    /// to a WinGet package the repo lists (a toolchain's WinGet resource isn't one), and each package is in one pair at
    /// most, the first line's. Without an OS (tests that don't care which) nothing is folded.
    /// </summary>
    private static List<CatalogItem> Link(List<CatalogItem> items, IReadOnlyList<NativeSource> sources, TargetOs? os)
    {
        if (os is not { } here)
        {
            return items;
        }

        var winget = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.Where(i => i is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Winget, Native: not null }))
        {
            winget.TryAdd(item.Native!.Id, item);
        }

        var brewfiles = sources.Where(s => s.Kind == NativeSourceKind.Brewfile).SelectMany(s => s.Entries).ToList();
        var pairs = new Dictionary<CatalogItem, CatalogItem>(ReferenceEqualityComparer.Instance);
        var folded = new HashSet<CatalogItem>(ReferenceEqualityComparer.Instance);
        foreach (var brew in items.Where(i => i is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Brew, Native.Subtype: null or "brew" or "cask" }))
        {
            // The line the item is checked against first, then any other file's line for it.
            var link = brew.Native!.Link
                ?? brewfiles.FirstOrDefault(e => e.Link is not null && e.Subtype == brew.Native.Subtype && Matches(brew.Item, e))?.Link;
            if (link is null || !winget.TryGetValue(link, out var package) || folded.Contains(package))
            {
                continue;
            }

            var (main, other) = here == TargetOs.Windows ? (package, brew) : (brew, package);
            pairs[main] = other;
            folded.Add(package);
            folded.Add(brew);
        }

        return [.. items
            .Where(i => !folded.Contains(i) || pairs.ContainsKey(i))
            .Select(i => pairs.TryGetValue(i, out var other) ? i with { Linked = other } : i)];
    }

    /// <summary>A toolchain whose choice is an entry in a native file stands for that entry, so the file's own backend
    /// checks it and it isn't a second item: mise's <c>[tools]</c> entry for <c>via: mise</c>, and the WinGet resource
    /// for <c>via: official</c>, which is the official installer on Windows. That resource is claimed on every OS, so a
    /// Mac doesn't list it as a WinGet package beside the toolchain, but it's the item's own only on Windows.</summary>
    private static CatalogItem Toolchain(
        SpecItem item, IReadOnlyList<NativeSource> sources, string? profile, TargetOs? os, HashSet<NativeEntry> claimed, List<SpecDiagnostic> diagnostics)
    {
        var runtime = RuntimeCatalog.Find(item.Runtime)!;
        var (backend, name) = item.Via switch
        {
            ToolchainInstaller.Mise => ((PackageBackend?)PackageBackend.Mise, runtime.MiseTool),
            ToolchainInstaller.Official => (PackageBackend.Winget, runtime.Installer(ToolchainInstaller.Official, TargetOs.Windows, item.Installer)?.WingetFor(item.Version)),
            _ => (null, (string?)null),
        };

        if (backend is null || name is null)
        {
            return new CatalogItem(item, null) { InSpec = true };
        }

        var relevant = sources.Where(s => s.Supplies == (ItemKind.Package, backend)).ToList();
        var matching = relevant
            .SelectMany(s => s.Entries)
            .Where(entry => !claimed.Contains(entry) && Matches(item with { Id = name }, entry))
            .ToList();
        claimed.UnionWith(matching);

        // A WinGet resource is the item's own only where WinGet is the official installer.
        var ownHere = backend == PackageBackend.Mise || os == TargetOs.Windows;
        if (!ownHere)
        {
            return new CatalogItem(item, null) { InSpec = true };
        }

        var native = matching.Where(entry => ForItsProfiles(item, entry)).OrderBy(entry => Preference(entry, profile)).FirstOrDefault();
        if (native is null)
        {
            if (relevant.Count > 0)
            {
                diagnostics.Add(new SpecDiagnostic(
                    DiagnosticSeverity.Warning,
                    $"Toolchain `{item.Id}` is installed by {(backend == PackageBackend.Mise ? "mise" : "WinGet")}, but {string.Join(" or ", relevant.Select(s => s.Name))} doesn't list {name}, so nothing installs it.",
                    item.Location));
            }

            return new CatalogItem(item with { Backend = backend }, null) { InSpec = true };
        }

        // mise installs what its config asks for, so a different version in the spec would be read and never installed.
        if (backend == PackageBackend.Mise && native.Requested.Count > 0 && !native.Requested.Contains(item.Version, StringComparer.Ordinal))
        {
            diagnostics.Add(new SpecDiagnostic(
                DiagnosticSeverity.Warning,
                $"Toolchain `{item.Id}` asks for {runtime.Name} \"{item.Version}\" in {SpecLoader.FileName}, but mise's config asks for {string.Join(" and ", native.Requested.Select(r => $"\"{r}\""))}; mise installs what its config says.",
                item.Location));
        }

        var merged = item with { Backend = backend };
        if (merged.Os.Count == 0 && native.Os.Count > 0)
        {
            merged = merged with { Os = native.Os };
        }

        return new CatalogItem(merged, native) { InSpec = true };
    }

    // This machine's profile's file first, then the shared one, then another profile's.
    private static int Preference(NativeEntry entry, string? profile) =>
        entry.Profile is null ? 1 : entry.Profile == profile ? 0 : 2;

    // The profiles that list a package; none when the shared file does, since that's every profile.
    private static IReadOnlyList<string> ProfilesOf(IEnumerable<NativeEntry> entries)
    {
        var all = entries.ToList();
        return all.Any(e => e.Profile is null) ? [] : [.. all.Select(e => e.Profile!).Distinct(StringComparer.Ordinal)];
    }

    // An item for some profiles is checked against the shared file or one of theirs, never another profile's.
    private static bool ForItsProfiles(SpecItem item, NativeEntry entry) =>
        entry.Profile is null || item.Profiles.Count == 0 || item.Profiles.Contains(entry.Profile, StringComparer.Ordinal);

    private static bool Matches(SpecItem item, NativeEntry entry)
    {
        if (item.Kind == ItemKind.Dotfile)
        {
            return item.Path is { } path && DotfilePaths.Normalize(path) == entry.Id;
        }

        if (item.Kind == ItemKind.Font)
        {
            return string.Equals(item.Path, entry.Id, StringComparison.OrdinalIgnoreCase);
        }

        // Package names are case-insensitive in both Homebrew and WinGet. A Brewfile may name a tap's package in
        // full (homebrew/cask/ghostty) while the spec just says ghostty, and the other way round.
        return SamePackage(entry.Id, item.Id);
    }

    /// <summary>Whether two names are one package: the same, ignoring case, or the same once one names the tap and the
    /// other doesn't (<c>homebrew/cask/ghostty</c> and <c>ghostty</c>).</summary>
    internal static bool SamePackage(string one, string other) =>
        string.Equals(one, other, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ShortName(one), ShortName(other), StringComparison.OrdinalIgnoreCase) && (!one.Contains('/') || !other.Contains('/'));

    private static string ShortName(string id) => id[(id.LastIndexOf('/') + 1)..];
}
