using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Setup;

public sealed partial class AddItemViewModel
{
    /// <summary>Open the form on a package that's installed here but not in the setup (the Status view's "not in setup"),
    /// as if it had been picked from the search: where it goes, its note, and the offer of the other OS's package, then ↵
    /// writes it, uncommitted, as any add does.</summary>
    public Task AddInstalledAsync(InstalledPackage package)
    {
        StartSearch();
        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        return UseAsync(new PackageHit(package.Ref, package.Name ?? package.Id)
        {
            Version = package.Version,
            Homepage = package.Homepage,
            OtherIds = package.OtherIds,
            Installed = true,
        });
    }
}
