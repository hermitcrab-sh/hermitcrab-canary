using System.Globalization;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>A package the repo lists for another OS's package manager, which can't install here: a Homebrew formula or
/// cask on Windows, a WinGet package on a Mac or Linux. Its counterpart is this OS's package for the same app.</summary>
/// <param name="Item">Its item.</param>
/// <param name="Package">What its file lists.</param>
/// <param name="Where">The file that lists it: the shared one, or a profile's. Its counterpart goes in this OS's file for
/// the same machines.</param>
public sealed record ForeignPackage(CatalogItem Item, PackageRef Package, PackageDestination Where)
{
    /// <summary>As its file has it: <c>cask "firefox"</c>, <c>Mozilla.Firefox (from winget)</c>.</summary>
    public string Entry => Package.Kind == PackageSourceKind.Winget ? Package.Id : RepoActions.PackageEntry(Package);

    /// <summary>The name a search for its counterpart starts from: a tap's formula by its own name
    /// (<c>tursodatabase/tap/turso</c> is <c>turso</c>), a WinGet id without its publisher (<c>Mozilla.Firefox</c> is
    /// <c>Firefox</c>, <c>JetBrains.Toolbox.Beta</c> is <c>Toolbox Beta</c>).</summary>
    public string PlainName => Counterparts.PlainName(Package);

    /// <summary>Its key in <see cref="CounterpartCache"/>.</summary>
    public string Key => Counterparts.Key(Package);
}

/// <summary>
/// What finding this OS's packages for another OS's needs to know about the repo's items, without asking anyone:
/// which items are another OS's (<see cref="Of"/>), and which a person has marked as having no version for this OS
/// (<see cref="IsMarked"/>).
/// <para>The mark is the item's own <c>os</c> list in <c>hermitcrab.yaml</c>, with this OS taken out: a Homebrew
/// package with no Windows version is <c>os: [macos, linux]</c>, a WinGet package with no Homebrew version
/// <c>os: [windows]</c>. Only OSes its package manager doesn't run on are taken out, so on its own OS it's checked and
/// installed exactly as before. An <c>os</c> list written by hand that leaves this OS out counts the same.</para>
/// </summary>
public static class Counterparts
{
    private static readonly TargetOs[] Every = [TargetOs.MacOS, TargetOs.Windows, TargetOs.Linux];

    /// <summary><paramref name="item"/> as another OS's package, or null when it isn't one: anything but a Homebrew
    /// formula or cask on Windows, or a WinGet package on a Mac or Linux. A cask on Linux isn't one: Homebrew checks it
    /// there, and pairing has no Linux package to offer for it. Nor is a <c>mas</c>, <c>tap</c>, <c>vscode</c> or
    /// <c>whalebrew</c> line, which isn't a package of its own.</summary>
    public static ForeignPackage? Of(CatalogItem item, TargetOs os)
    {
        if (item.Kind != ItemKind.Package || item.Native is not { } native)
        {
            return null;
        }

        PackageRef? package = item.Item.Backend switch
        {
            PackageBackend.Brew when os == TargetOs.Windows && native.Subtype is null or "brew" => new PackageRef(PackageSourceKind.BrewFormula, native.Id),
            PackageBackend.Brew when os == TargetOs.Windows && native.Subtype == "cask" => new PackageRef(PackageSourceKind.BrewCask, native.Id),
            PackageBackend.Winget when os != TargetOs.Windows => new PackageRef(PackageSourceKind.Winget, native.Id) { Channel = "winget" },
            _ => null,
        };
        if (package is null)
        {
            return null;
        }

        var shared = package.Backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName;
        return new ForeignPackage(item, package, new PackageDestination(native.File ?? shared, native.Profile, ThisMachine: false));
    }

    /// <summary>The item's <c>os</c> list leaves <paramref name="os"/> out: marked as having no version for it, or
    /// written so by hand.</summary>
    public static bool IsMarked(CatalogItem item, TargetOs os) => item.Item.Os.Count > 0 && !item.Item.Os.Contains(os);

    /// <summary>The OSes marking takes out of a package's <c>os</c> list on <paramref name="os"/>: Windows for a Homebrew
    /// package, Homebrew's macOS and Linux for a WinGet package. None of them is one its own package manager runs on.</summary>
    public static IReadOnlyList<TargetOs> Taken(PackageRef package, TargetOs os) =>
        package.Backend == PackageBackend.Winget ? [TargetOs.MacOS, TargetOs.Linux] : [os];

    /// <summary>The <c>os</c> list <paramref name="current"/> becomes when marked on <paramref name="os"/>: every OS, or
    /// the ones it names, without <see cref="Taken"/>. Null when nothing would be left, as for a WinGet package whose list
    /// names only macOS, which can't be written as a mark.</summary>
    public static IReadOnlyList<TargetOs>? Marked(IReadOnlyList<TargetOs> current, PackageRef package, TargetOs os)
    {
        var taken = Taken(package, os);
        var left = (current.Count > 0 ? current : Every).Where(o => !taken.Contains(o)).ToList();
        return left.Count > 0 ? left : null;
    }

    /// <summary>The <c>os</c> list <paramref name="current"/> becomes when the mark comes off: <see cref="Taken"/> back
    /// in it, in the usual order, and empty (no <c>os</c> at all) when that's every OS.</summary>
    public static IReadOnlyList<TargetOs> Unmarked(IReadOnlyList<TargetOs> current, PackageRef package, TargetOs os)
    {
        var taken = Taken(package, os);
        var all = Every.Where(o => current.Contains(o) || taken.Contains(o)).ToList();
        return all.Count == Every.Length ? [] : all;
    }

    /// <summary>An <c>os</c> list as <c>hermitcrab.yaml</c> has it: <c>[macos, linux]</c>.</summary>
    public static string OsText(IReadOnlyList<TargetOs> os) => $"[{string.Join(", ", os.Select(o => o.ToString().ToLowerInvariant()))}]";

    /// <summary>Where a mark changes nothing, its package manager's own OSes: "Windows" for a WinGet package, "macOS and
    /// Linux" for a Homebrew one.</summary>
    public static string HomeOs(PackageRef package) => package.Backend == PackageBackend.Winget ? "Windows" : "macOS and Linux";

    /// <summary>"Windows", "macOS", "Linux".</summary>
    public static string OsName(TargetOs os) => RuntimeCatalog.DisplayOs(os);

    /// <summary>See <see cref="ForeignPackage.PlainName"/>.</summary>
    public static string PlainName(PackageRef package)
    {
        var id = package.Id;
        if (package.Kind != PackageSourceKind.Winget)
        {
            return id[(id.LastIndexOf('/') + 1)..];
        }

        var dot = id.IndexOf('.');
        return dot > 0 && dot < id.Length - 1 ? id[(dot + 1)..].Replace('.', ' ') : id;
    }

    /// <summary>A package's key in <see cref="CounterpartCache"/>: <c>cask:firefox</c>, <c>winget:mozilla.firefox</c>.
    /// An App Store app's has its store number too, <c>mas:497799835:xcode</c>, since that's what it's installed and
    /// listed by.</summary>
    public static string Key(PackageRef package) => $"{package.Kind switch
    {
        PackageSourceKind.BrewFormula => "formula",
        PackageSourceKind.BrewCask => "cask",
        PackageSourceKind.MasApp => string.Create(CultureInfo.InvariantCulture, $"mas:{package.AppStoreId}"),
        PackageSourceKind.Mise => "mise",
        _ => "winget",
    }}:{package.Id.ToLowerInvariant()}";

    /// <summary>The package a <see cref="Key"/> names; null when it isn't one.</summary>
    public static PackageRef? FromKey(string key)
    {
        var colon = key.IndexOf(':');
        if (colon <= 0 || colon == key.Length - 1)
        {
            return null;
        }

        var id = key[(colon + 1)..];
        return key[..colon] switch
        {
            "formula" => new PackageRef(PackageSourceKind.BrewFormula, id),
            "cask" => new PackageRef(PackageSourceKind.BrewCask, id),
            "winget" => new PackageRef(PackageSourceKind.Winget, id) { Channel = "winget" },
            "mise" => new PackageRef(PackageSourceKind.Mise, id),
            "mas" => AppFromKey(id),
            _ => null,
        };
    }

    // 497799835:xcode. Only the first colon ends the number: a name can have its own.
    private static PackageRef? AppFromKey(string text)
    {
        var colon = text.IndexOf(':');
        return colon > 0 && colon < text.Length - 1 && long.TryParse(text.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? new PackageRef(PackageSourceKind.MasApp, text[(colon + 1)..]) { AppStoreId = number }
            : null;
    }
}
