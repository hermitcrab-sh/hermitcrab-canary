using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Status;

/// <summary>
/// Decides, BEFORE any check runs, which items can't be checked on this target. Running a Mac-only check on
/// Windows, or a <c>defaults</c> read for a GUI app over SSH, would fail or misreport; deciding up front means
/// "can't check here" always says why and is never a failing command in disguise.
/// </summary>
public static class Applicability
{
    /// <summary>A <see cref="ItemState.CantCheckHere"/> result for <paramref name="item"/>, or null when it can be
    /// checked on <paramref name="target"/>, a machine of <paramref name="profile"/> (null: no profile).</summary>
    public static ItemResult? CantCheckHere(CatalogItem item, TargetInfo target, string? profile = null) =>
        WhyNot(item.Item, target, profile) is { } reason ? new ItemResult(item, ItemState.CantCheckHere, reason) : null;

    internal static string? WhyNot(SpecItem item, TargetInfo target, string? profile = null)
    {
        if (!item.AppliesTo(target.Os))
        {
            return $"Only for {string.Join(" and ", item.Os.Select(Name))}; this machine runs {Name(target.Os)}.";
        }

        if (!item.AppliesToProfile(profile))
        {
            var only = $"Only for the {string.Join(" and ", item.Profiles)} profile{(item.Profiles.Count == 1 ? "" : "s")}";
            return profile is null
                ? $"{only}; this machine has no profile set."
                : $"{only}; this machine is {profile}.";
        }

        if (item.Kind == ItemKind.Package && item.Backend is { } backend && !Runs(backend, target.Os))
        {
            return backend switch
            {
                PackageBackend.Brew => $"Homebrew packages are checked on macOS and Linux; this machine runs {Name(target.Os)}.",
                PackageBackend.Winget => $"WinGet packages are checked on Windows; this machine runs {Name(target.Os)}.",
                _ => $"{backend} packages can't be checked on {Name(target.Os)}.",
            };
        }

        // fnm on every OS, but official means something different on each, and isn't offered everywhere.
        if (item.Kind == ItemKind.Toolchain && RuntimeCatalog.Find(item.Runtime) is { } runtime && item.Via is { } via
            && runtime.Installer(item, target.Os) is null)
        {
            var oses = runtime.OsesFor(via, item.Installer);
            var here = runtime.Offered(target.Os).Select(RuntimeCatalog.ViaName).ToList();
            return $"{runtime.Name} through {RuntimeCatalog.Describe(via)}{(item.Installer is { } variant ? $" ({variant})" : "")} is set up for {string.Join(" and ", oses.Select(Name))}; this machine runs {Name(target.Os)}."
                + (here.Count > 0 ? $" Here it's {string.Join(" or ", here)}." : "");
        }

        if (item.Session == SessionRequirement.Local && !target.HasDesktopSession)
        {
            return $"Needs a logged-in desktop session. {target.SessionDetail}";
        }

        return null;
    }

    private static bool Runs(PackageBackend backend, TargetOs os) => backend switch
    {
        PackageBackend.Brew => os is TargetOs.MacOS or TargetOs.Linux,
        PackageBackend.Winget => os is TargetOs.Windows,
        PackageBackend.Mise => os is TargetOs.MacOS or TargetOs.Linux or TargetOs.Windows,
        _ => false,
    };

    private static string Name(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macOS",
        TargetOs.Windows => "Windows",
        _ => "Linux",
    };
}
