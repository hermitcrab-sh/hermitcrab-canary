using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>A search result's page: its page on its package manager's site, as an item of it would have
    /// (<see cref="PackagePages.PageFor"/>), else the homepage the search found when it's a web address; null for neither.</summary>
    public static string? PageFor(PackageHit hit, TargetOs os)
    {
        var item = new CatalogItem(new SpecItem(hit.Id, ItemKind.Package) { Backend = hit.Ref.Backend }, new NativeEntry(hit.Id) { Subtype = hit.Ref.BrewfileWord });
        return PackagePages.PageFor(item, os) ?? PackagePages.Web(hit.Homepage);
    }

    /// <summary>Open <paramref name="url"/> in this machine's browser, or give the address over SSH (<see cref="UrlOpener.OpenAsync"/>).</summary>
    public Task<string> OpenPageAsync(string url, CancellationToken ct = default) =>
        UrlOpener.OpenAsync(Context.Transport, Context.Target, url, ct);
}
