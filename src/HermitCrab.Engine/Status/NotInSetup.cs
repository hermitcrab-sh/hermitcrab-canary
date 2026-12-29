using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Status;

/// <summary>A package installed here that this machine's setup doesn't have.</summary>
/// <param name="Package">What its package manager said about it.</param>
/// <param name="Tool">Which package manager: Homebrew, WinGet, mise.</param>
public sealed record UnlistedPackage(InstalledPackage Package, string Tool)
{
    public string Id => Package.Id;

    /// <summary>How the fleet file keeps it among what's left out on this machine (<see cref="NotInSetup.KeyOf"/>).</summary>
    public string Key => NotInSetup.KeyOf(Package.Ref);
}

/// <summary>A package installed here that the spec lists only for other profiles than this machine's.</summary>
/// <param name="Package">The package.</param>
/// <param name="Profiles">The profiles that have it: <c>work</c>, <c>work and home</c>.</param>
/// <param name="File">The file that lists it: <c>Brewfile.work</c>.</param>
public sealed record OtherProfilePackage(UnlistedPackage Package, string Profiles, string File);

/// <summary>How what's installed here stands against the spec.</summary>
/// <param name="Unlisted">Installed, and nothing in the spec has it: what "not in setup" lists.</param>
/// <param name="LeftOut">Installed and not in the spec either, but left out on this machine by a person.</param>
/// <param name="OtherProfiles">Installed, and the spec has it, but only for other profiles.</param>
/// <param name="Problems">Each package manager that couldn't say what's installed, and why, in a line each.</param>
/// <param name="NotReinstallable">On Windows, how many installed programs WinGet can't install again; null when unknown.</param>
public sealed record NotInSetupResult(
    IReadOnlyList<UnlistedPackage> Unlisted,
    IReadOnlyList<UnlistedPackage> LeftOut,
    IReadOnlyList<OtherProfilePackage> OtherProfiles,
    IReadOnlyList<string> Problems,
    int? NotReinstallable);

/// <summary>
/// What's installed here that the spec doesn't have, in any form. Not a state of the spec: nothing here is an item, so
/// it changes no count, no fix and no recorded result. Left out of it:
/// <list type="bullet">
/// <item>a package the repo's files list, matched as the Add screen's search says "already in" a file
/// (<see cref="PackageSearch.Listing"/>: same package manager and kind, by any of its names, a tap's by its short one),
/// in any profile's file and for any OS;</item>
/// <item>either half of a linked pair: a WinGet id a Brewfile line links to (<c># winget: Amazon.AWSCLI</c>);</item>
/// <item>what a toolchain in the spec is installed by (mise, fnm, a WinGet package such as Rustlang.Rustup), its mise
/// tool, and Homebrew's own copies of its runtime, which the toolchain's detail already names;</item>
/// <item>the parts of Windows a draft leaves out too (<see cref="RepoSetup.IsPartOfWindows"/>);</item>
/// <item>HermitCrab itself, if a package manager ever lists it.</item>
/// </list>
/// git, chezmoi, gh and mise aren't left out: a draft lists them like any other package, and a repo that doesn't
/// would not install them on a new machine. A package the spec has only for other profiles is in
/// <see cref="NotInSetupResult.OtherProfiles"/>, saying which, not among the unlisted.
/// </summary>
public static class NotInSetup
{
    /// <summary>Compare what's installed with what the repo lists.</summary>
    /// <param name="scan">What the package managers said is installed.</param>
    /// <param name="repo">Every item the repo's files list, with the packages linked to them (<see cref="Workspace.AllItems"/>),
    /// whatever their profile or OS.</param>
    /// <param name="os">This machine's OS, which decides what a toolchain is installed by.</param>
    /// <param name="profile">This machine's profile; null for none.</param>
    /// <param name="leftOut">What a person left out on this machine (<see cref="KeyOf"/>), from the fleet file.</param>
    public static NotInSetupResult Compare(InstalledScanResult scan, IReadOnlyList<CatalogItem> repo, TargetOs os, string? profile, IReadOnlySet<string> leftOut)
    {
        var linked = repo.Select(i => i.Native?.Link).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toolchains = ToolchainPackages(repo, os);
        var unlisted = new List<UnlistedPackage>();
        var left = new List<UnlistedPackage>();
        var others = new List<OtherProfilePackage>();
        foreach (var tool in scan.Tools)
        {
            foreach (var package in tool.Packages.DistinctBy(p => KeyOf(p.Ref), StringComparer.OrdinalIgnoreCase))
            {
                var hit = new PackageHit(package.Ref, package.Id) { OtherIds = package.OtherIds };
                if (IsHermitCrab(package) || IsWindowsPart(package) || toolchains.Any(t => t(package))
                    || package.Ref.Kind == PackageSourceKind.Winget && linked.Contains(package.Id))
                {
                    continue;
                }

                var entry = new UnlistedPackage(package, tool.Tool);
                // One item per package: the catalog joins every file's line into it, so its profiles are all of them.
                if (PackageSearch.Listing(repo, hit) is { } item)
                {
                    if (!item.Item.AppliesToProfile(profile))
                    {
                        others.Add(new OtherProfilePackage(entry, string.Join(" and ", item.Item.Profiles), PackageSearch.ListedIn(item)));
                    }

                    continue;
                }

                (leftOut.Contains(entry.Key) ? left : unlisted).Add(entry);
            }
        }

        return new NotInSetupResult(Sorted(unlisted), Sorted(left), [.. others.OrderBy(o => o.Package.Id, StringComparer.OrdinalIgnoreCase)],
            [.. scan.Tools.Select(t => t.Problem).OfType<string>()], scan.NotReinstallable);
    }

    /// <summary>How the fleet file names a package left out on this machine: its kind and its name, <c>formula:ripgrep</c>,
    /// <c>cask:firefox</c>, <c>winget:Mozilla.Firefox</c>, <c>mise:node</c>. Any WinGet source is <c>winget</c>.</summary>
    public static string KeyOf(PackageRef package) => $"{KindWord(package.Kind)}:{package.Id}";

    /// <summary>The kind word <see cref="KeyOf"/> starts with.</summary>
    public static string KindWord(PackageSourceKind kind) => kind switch
    {
        PackageSourceKind.BrewFormula => "formula",
        PackageSourceKind.BrewCask => "cask",
        PackageSourceKind.MasApp => "mas",
        PackageSourceKind.Winget => "winget",
        _ => "mise",
    };

    /// <summary>How <paramref name="package"/> would be uninstalled, as the Enter menu's uninstall does an item's
    /// (<see cref="Uninstalls.For"/>), without the note that the spec would install it again: nothing here would. Null
    /// when there's no plan (a mise tool whose version mise didn't say).</summary>
    public static UninstallPlan? UninstallPlan(UnlistedPackage package, TargetOs os)
    {
        var (item, result) = AsItem(package);
        return Uninstalls.For(item, result, os) is { } plan
            ? plan with
            {
                // Every package plan's first note is about its line in the spec's file, which this one hasn't got.
                Notes = ["It isn't in the setup, so nothing installs it again.", .. plan.Notes.Skip(1)],
                InSpec = false,
            }
            : null;
    }

    /// <summary><paramref name="package"/> as an item and an installed result, for what works on an item: the uninstall
    /// plan and its pages. It's never one of the workspace's items.</summary>
    public static (CatalogItem Item, ItemResult Result) AsItem(UnlistedPackage package)
    {
        var p = package.Package;
        var item = new CatalogItem(new SpecItem(p.Id, ItemKind.Package) { Backend = p.Ref.Backend }, new NativeEntry(p.Id) { Subtype = p.Ref.BrewfileWord });
        return (item, new ItemResult(item, ItemState.Ok, "Installed.") { Version = p.Version is { } v ? new PackageVersion(v, null, false) : null });
    }

    private static IReadOnlyList<UnlistedPackage> Sorted(List<UnlistedPackage> packages) =>
        [.. packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)];

    private static bool IsHermitCrab(InstalledPackage package) =>
        package.Id[(package.Id.LastIndexOfAny(['/', '.', ':']) + 1)..].Equals("hermitcrab", StringComparison.OrdinalIgnoreCase);

    private static bool IsWindowsPart(InstalledPackage package) =>
        package.Ref.Kind == PackageSourceKind.Winget && RepoSetup.IsPartOfWindows(package.Id);

    // What each toolchain in the spec brings with it on this OS, as tests on an installed package.
    private static List<Func<InstalledPackage, bool>> ToolchainPackages(IReadOnlyList<CatalogItem> repo, TargetOs os)
    {
        var tests = new List<Func<InstalledPackage, bool>>();
        void Tool(string? name)
        {
            if (name is not null && RuntimeCatalog.Tools.TryGetValue(name, out var tool))
            {
                tests.Add(p => Is(p, PackageSourceKind.BrewFormula, tool.Brew) || Is(p, PackageSourceKind.Winget, tool.Winget));
            }
        }

        foreach (var item in repo.Where(i => i.Kind == ItemKind.Toolchain))
        {
            if (RuntimeCatalog.Find(item.Item.Runtime) is not { } runtime)
            {
                continue;
            }

            // Homebrew's own copies of the runtime (node, node@22): the toolchain's detail already says they're here.
            tests.Add(p => p.Ref.Kind == PackageSourceKind.BrewFormula && runtime.Brew.Any(b => Like(p, b))
                || p.Ref.Kind == PackageSourceKind.BrewCask && runtime.Casks.Any(c => Like(p, c)));
            if (runtime.Installer(item.Item, os) is not { } install)
            {
                continue;
            }

            Tool(install.NeedsTool);
            if (install.Mise is not null && (item.Native?.Id ?? runtime.MiseTool) is { } miseTool)
            {
                tests.Add(p => Is(p, PackageSourceKind.Mise, miseTool));
            }

            if (install.WingetFor(item.Item.Version) is { } id)
            {
                tests.Add(p => Is(p, PackageSourceKind.Winget, id));
            }
        }

        // mise's own WinGet package is installed by the repo's mise script, not its WinGet configuration
        // (InstallTool.WingetByScript): with mise's tools in the repo, it's part of the setup.
        if (os == TargetOs.Windows && repo.Any(i => i.Item.Backend == PackageBackend.Mise)
            && RuntimeCatalog.Tools.TryGetValue("mise", out var mise) && mise.WingetByScript)
        {
            tests.Add(p => Is(p, PackageSourceKind.Winget, mise.Winget));
        }

        return tests;
    }

    private static bool Is(InstalledPackage package, PackageSourceKind kind, string? name) =>
        name is not null && package.Ref.Kind == kind
        && (package.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || package.OtherIds.Contains(name, StringComparer.OrdinalIgnoreCase));

    // The catalog's patterns: a name, or a name ending in * for a family (node@*).
    private static bool Like(InstalledPackage package, string pattern) =>
        new[] { package.Id }.Concat(package.OtherIds).Any(n => pattern.EndsWith('*')
            ? n.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : n.Equals(pattern, StringComparison.OrdinalIgnoreCase));
}
