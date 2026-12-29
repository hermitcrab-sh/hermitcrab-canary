using System.Runtime.CompilerServices;
using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Catalog;

/// <summary>Where to read about an item on the web.</summary>
/// <param name="Page">The package's page on its package manager's site (formulae.brew.sh, a mise tool's repository), or a
/// toolchain's official download page. For a WinGet package, which has no site, the homepage its manifest names.</param>
/// <param name="Homepage">The project's own homepage, only when it's known and isn't <paramref name="Page"/>.</param>
public sealed record ItemPages(string? Page, string? Homepage)
{
    public static ItemPages None { get; } = new(null, null);

    /// <summary><see cref="Page"/> is the project's own site rather than a package manager's page about it: a WinGet
    /// package's homepage, a toolchain's download page, a mise tool's repository.</summary>
    public bool PageIsSite { get; init; }

    /// <summary>The project's own site: its homepage, else <see cref="Page"/> when that's the project's own. Null while a
    /// homepage isn't known (a Homebrew package's, before the lookup or without HermitCrab's cached index).</summary>
    public string? Site => Homepage ?? (PageIsSite ? Page : null);

    /// <summary>The package manager's page about the item (formulae.brew.sh, npm, mise's registry), when there is one;
    /// null when <see cref="Page"/> is the project's own site.</summary>
    public string? PackagePage => PageIsSite ? null : Page;

    /// <summary>A Homebrew package's homepage isn't known only because HermitCrab has no cached copy of Homebrew's index:
    /// <see cref="BrewIndexWarmer"/> can fetch it, and a lookup after that has the homepage.</summary>
    public bool WantsBrewIndex { get; init; }
}

/// <summary>
/// The web page for each package and toolchain. <see cref="PageFor"/> works from the item alone, so a view can show the
/// link at once; <see cref="LookUpAsync"/> adds what has to be asked for: a WinGet package's homepage from
/// <c>winget show</c>, and a Homebrew package's from the index HermitCrab's search has already cached (never downloaded
/// here).
/// </summary>
public static class PackagePages
{
    /// <summary>mise's registry, for a tool whose id names no backend this knows a site for.</summary>
    public const string MiseRegistry = "https://mise.jdx.dev/registry.html";

    private const string FormulaPages = "https://formulae.brew.sh/";

    private static readonly TimeSpan WingetTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The item's page, from what the catalog already knows: no process, no network. Null when it has no stable
    /// one: a WinGet package (WinGet has no site of its own), a third-party tap's formula, a Mac App Store app (the
    /// Brewfile names it, not its store id), or anything that isn't a package or toolchain.</summary>
    /// <param name="item">The item.</param>
    /// <param name="os">The machine's OS. Every page here is the same on every OS today; it's taken so one that isn't
    /// (an installer page per OS) needs no new signature.</param>
    public static string? PageFor(CatalogItem item, TargetOs os)
    {
        _ = os;
        if (item.Kind == ItemKind.Toolchain)
        {
            return Web(RuntimeCatalog.Find(item.Item.Runtime)?.Page);
        }

        if (item.Kind != ItemKind.Package)
        {
            return null;
        }

        var name = item.Native?.Id ?? item.Id;
        return item.Item.Backend switch
        {
            PackageBackend.Brew => Brew(name, item.Native?.Subtype),
            PackageBackend.Mise => Mise(name),
            _ => null,
        };
    }

    /// <summary><see cref="PageFor"/> as <see cref="ItemPages"/>, saying whether it's the project's own site: a
    /// toolchain's download page and a mise tool's repository (or the URL its id is) are; a Homebrew page and a mise
    /// registry's are not. No homepage: that needs <see cref="LookUpAsync"/>.</summary>
    public static ItemPages PagesFor(CatalogItem item, TargetOs os)
    {
        var page = PageFor(item, os);
        var site = item.Kind == ItemKind.Toolchain
            || item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Mise } && page is not null && !IsMiseRegistryPage(page);
        var pages = new ItemPages(page, null) { PageIsSite = site };

        // A WinGet package has no page of its own; the Homebrew package linked to it has one on formulae.brew.sh.
        return page is null && item.Linked is { } other ? PagesFor(other, os) : pages;
    }

    /// <summary><see cref="PageFor"/>, plus what needs asking: a WinGet package's homepage (its manifest as pairing cached
    /// it, else <c>winget show</c> on Windows), which becomes its <see cref="ItemPages.Page"/>, and a Homebrew package's
    /// homepage from HermitCrab's cached copy of Homebrew's index, when there is one. For an item linked to another OS's
    /// package (<see cref="CatalogItem.Linked"/>) whose own homepage isn't known, the other's, from the same caches.
    /// Nothing is downloaded. Never throws for a lookup that fails: it returns what it has.</summary>
    public static async Task<ItemPages> LookUpAsync(CatalogItem item, CheckContext context, CancellationToken ct = default)
    {
        var own = await OwnPagesAsync(item with { Linked = null }, context, ask: true, ct).ConfigureAwait(false);
        if (item.Linked is not { } other || own.Site is not null)
        {
            return own;
        }

        // The other OS's side is only read from what's cached: winget show is this OS's, and may not be here at all.
        var theirs = await OwnPagesAsync(other, context, ask: false, ct).ConfigureAwait(false);
        var page = own.Page ?? theirs.PackagePage;
        var homepage = theirs.Site is { } site && !Same(site, page ?? "") ? site : null;
        return new ItemPages(page, homepage) { PageIsSite = own.Page is not null && own.PageIsSite, WantsBrewIndex = own.WantsBrewIndex || theirs.WantsBrewIndex };
    }

    // The item's own pages; `ask` lets a WinGet package's be asked of winget itself when the cache doesn't have it.
    private static async Task<ItemPages> OwnPagesAsync(CatalogItem item, CheckContext context, bool ask, CancellationToken ct)
    {
        var pages = PagesFor(item, context.Target.Os);
        var page = pages.Page;
        if (item.Kind != ItemKind.Package)
        {
            return pages;
        }

        var name = item.Native?.Id ?? item.Id;
        switch (item.Item.Backend)
        {
            case PackageBackend.Winget:
                var site = await CachedWingetHomepageAsync(name, context, ct).ConfigureAwait(false)
                    ?? (ask ? await WingetHomepageAsync(name, context, ct).ConfigureAwait(false) : null);
                return site is not null ? new ItemPages(site, null) { PageIsSite = true } : ItemPages.None;

            // Only a package with a page on formulae.brew.sh is in the index: a third-party tap's may share a name with one.
            case PackageBackend.Brew when page?.StartsWith(FormulaPages, StringComparison.Ordinal) == true:
                var (homepage, cached) = await BrewHomepageAsync(ShortName(name), page.StartsWith(FormulaPages + "cask/", StringComparison.Ordinal), context, ct).ConfigureAwait(false);
                return pages with { Homepage = Same(homepage, page) ? null : homepage, WantsBrewIndex = !cached };

            default:
                return pages;
        }
    }

    // A formula or a cask in Homebrew's own taps has a page on formulae.brew.sh; a third-party tap's (user/tap/name)
    // doesn't. A Brewfile entry says which kind it is; a spec-only item says so only by naming the tap in full. A VS Code
    // extension's Marketplace page is its id; a Mac App Store app's needs its store id, which the Brewfile's name isn't.
    private static string? Brew(string name, string? subtype)
    {
        if (subtype == "vscode")
        {
            return name.Split('.') is [{ } publisher, { } extension] && IsPlainName(publisher) && IsPlainName(extension)
                ? $"https://marketplace.visualstudio.com/items?itemName={name}"
                : null;
        }

        var segments = name.Split('/');
        var tap = segments.Length == 3 ? $"{segments[0]}/{segments[1]}".ToLowerInvariant() : null;
        if (segments.Length is not (1 or 3) || tap is not (null or "homebrew/core" or "homebrew/cask") || !IsBrewName(segments[^1]))
        {
            return null;
        }

        var kind = subtype switch
        {
            "brew" => "formula",
            "cask" => "cask",
            null when tap == "homebrew/cask" => "cask",
            null when tap == "homebrew/core" => "formula",
            _ => null,
        };
        return kind is null ? null : $"{FormulaPages}{kind}/{segments[^1]}";
    }

    // node@22, libxml++: a formula's name as formulae.brew.sh's URL takes it.
    private static bool IsBrewName(string text) => IsPlainName(text.Replace('@', '-').Replace('+', '-'));

    private static string ShortName(string name) => name[(name.LastIndexOf('/') + 1)..];

    /// <summary>A mise tool's page. mise's registry (mise.jdx.dev/registry.html) has no anchor per tool; each of its rows
    /// links a "details" page on mise-versions.jdx.dev/tools/&lt;name&gt;, which is where a registry short name goes. A
    /// backend-qualified id goes to the site its backend names: the GitHub or GitLab repository, npm, crates.io, PyPI,
    /// RubyGems or pkg.go.dev. Anything else, the registry.</summary>
    internal static string Mise(string id)
    {
        // Options ride on the id in brackets (ubi:BurntSushi/ripgrep[exe=rg]); they aren't part of the name.
        var bracket = id.IndexOf('[', StringComparison.Ordinal);
        var bare = (bracket >= 0 ? id[..bracket] : id).Trim();
        var colon = bare.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return IsPlainName(bare) ? $"https://mise-versions.jdx.dev/tools/{bare}" : MiseRegistry;
        }

        var backend = bare[..colon].ToLowerInvariant();
        var name = bare[(colon + 1)..];
        return backend switch
        {
            "core" when IsPlainName(name) => $"https://mise-versions.jdx.dev/tools/{name}",
            "aqua" or "ubi" or "github" or "spm" => Repository("https://github.com", name),
            "gitlab" => Repository("https://gitlab.com", name),
            "npm" when IsPackageName(name) => $"https://www.npmjs.com/package/{name}",
            "cargo" when IsPackageName(name) => $"https://crates.io/crates/{name}",
            "pipx" when IsPackageName(name) => $"https://pypi.org/project/{name}/",
            "gem" when IsPackageName(name) => $"https://rubygems.org/gems/{name}",
            "go" when IsPackageName(name) => $"https://pkg.go.dev/{name}",
            _ => null,
        } ?? (Web(name) is { } url ? url : MiseRegistry);
    }

    // The pages Mise gives that are a registry's about the tool, not the tool's own: everything but a repository and a
    // URL id.
    private static readonly string[] MiseRegistryPages =
    [
        "https://mise-versions.jdx.dev/", MiseRegistry, "https://www.npmjs.com/", "https://crates.io/", "https://pypi.org/",
        "https://rubygems.org/", "https://pkg.go.dev/",
    ];

    private static bool IsMiseRegistryPage(string page) =>
        MiseRegistryPages.Any(registry => page.StartsWith(registry, StringComparison.Ordinal));

    // owner/repo, from an id that may go on into a path within it (aqua:kubernetes/kubernetes/kubectl).
    private static string? Repository(string host, string path)
    {
        var parts = path.Split('/');
        return parts.Length >= 2 && IsPlainName(parts[0]) && IsPlainName(parts[1]) ? $"{host}/{parts[0]}/{parts[1]}" : null;
    }

    private static bool IsPlainName(string text) =>
        text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && text is not ("." or "..");

    // A package name as its registry's URL takes it: npm's @scope/name, Go's module path, the rest plain.
    private static bool IsPackageName(string text) =>
        text.Length > 0 && text.Split('/').All(part => IsPlainName(part.TrimStart('@')) && !part[1..].Contains('@'));

    /// <summary>The homepage <c>winget show</c> prints for the package, or null when winget can't say.</summary>
    private static async Task<string?> WingetHomepageAsync(string id, CheckContext context, CancellationToken ct)
    {
        var run = await context.Transport.RunAsync(new CommandRequest("winget",
            ["show", "--id", id, "--exact", "--accept-source-agreements", "--disable-interactivity"]) { Timeout = WingetTimeout }, ct).ConfigureAwait(false);
        return run.Ok ? WingetShowOutput.Homepage(run.Stdout) : null;
    }

    /// <summary>The homepage HermitCrab's cached copy of Homebrew's index gives the formula or cask, however old the
    /// cache; null when there's no cache or it doesn't list it. The cache is the search's (<see cref="BrewSearchSource"/>),
    /// read here and never downloaded or refreshed. It's read and parsed once per workspace, not on every selection.</summary>
    // The homepage, and whether there was a cached index to look in.
    private static async Task<(string? Homepage, bool Cached)> BrewHomepageAsync(string name, bool cask, CheckContext context, CancellationToken ct)
    {
        var loading = BrewHomepages.GetValue(context, c => LoadBrewHomepagesAsync(c));
        var homepages = await loading.WaitAsync(ct).ConfigureAwait(false);
        if (homepages is null)
        {
            // No cache yet: a package search may write it later in this session, so a miss isn't kept.
            BrewHomepages.Remove(context);
        }

        return (homepages is not null && homepages.TryGetValue((cask, name), out var homepage) ? homepage : null, homepages is not null);
    }

    private static readonly ConditionalWeakTable<CheckContext, Task<Dictionary<(bool Cask, string Name), string>?>> BrewHomepages = new();

    /// <summary>The homepage (WinGet's <c>PackageUrl</c>) of the newest manifest pairing has cached for <paramref name="id"/>
    /// (<see cref="WingetManifests"/>), however old; null when there's no cache or it doesn't have one. Read once per
    /// workspace, never downloaded, and held to what a downloaded manifest's URL is, since anyone could have edited it.</summary>
    private static async Task<string?> CachedWingetHomepageAsync(string id, CheckContext context, CancellationToken ct)
    {
        var homepages = await WingetHomepages.GetValue(context, LoadWingetHomepagesAsync).WaitAsync(ct).ConfigureAwait(false);
        if (homepages is null)
        {
            WingetHomepages.Remove(context);   // pairing may write the cache later in this session
        }

        return homepages is not null && homepages.TryGetValue(id, out var homepage) ? homepage : null;
    }

    private static readonly ConditionalWeakTable<CheckContext, Task<Dictionary<string, string>?>> WingetHomepages = new();

    private static async Task<Dictionary<string, string>?> LoadWingetHomepagesAsync(CheckContext context)
    {
        var path = BackendResults.Combine(HermitCrabCache.Directory(context.Target), WingetManifests.CacheName, context.Target);
        WingetManifestFile? file;
        try
        {
            file = await context.Transport.ReadFileAsync(path).ConfigureAwait(false) is { } json
                ? JsonSerializer.Deserialize(json, WingetManifestJsonContext.Default.WingetManifestFile)
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (file is not { Format: WingetManifests.CacheFormat, Manifests: { } manifests })
        {
            return null;
        }

        // The cache keeps the newest last.
        var homepages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests)
        {
            if (manifest?.Id is { } id && WingetManifests.WebUrl(manifest.Homepage) is { } homepage)
            {
                homepages[id] = homepage;
            }
        }

        return homepages;
    }

    // Every formula's and cask's homepage by its name, and by its other names where its own isn't taken: the first
    // listed wins, as a lookup by name and then by other names would find it.
    private static async Task<Dictionary<(bool Cask, string Name), string>?> LoadBrewHomepagesAsync(CheckContext context)
    {
        var path = BackendResults.Combine(HermitCrabCache.Directory(context.Target), BrewSearchSource.CacheName, context.Target);
        BrewIndexFile? index;
        try
        {
            index = await context.Transport.ReadFileAsync(path).ConfigureAwait(false) is { } json
                ? JsonSerializer.Deserialize(json, BrewIndexJsonContext.Default.BrewIndexFile)
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (index is null)
        {
            return null;
        }

        var homepages = new Dictionary<(bool Cask, string Name), string>(new NameComparer());
        foreach (var (cask, entries) in new[] { (false, index.Formulae), (true, index.Casks) })
        {
            foreach (var entry in entries ?? [])
            {
                if (Web(entry.Homepage) is { } homepage)
                {
                    homepages.TryAdd((cask, entry.Name), homepage);
                }
            }

            foreach (var entry in entries ?? [])
            {
                if (Web(entry.Homepage) is { } homepage)
                {
                    foreach (var other in entry.Others)
                    {
                        homepages.TryAdd((cask, other), homepage);
                    }
                }
            }
        }

        return homepages;
    }

    private sealed class NameComparer : IEqualityComparer<(bool Cask, string Name)>
    {
        public bool Equals((bool Cask, string Name) x, (bool Cask, string Name) y) =>
            x.Cask == y.Cask && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((bool Cask, string Name) key) =>
            HashCode.Combine(key.Cask, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name));
    }

    /// <summary>The text when it's an absolute http(s) URL, else null: a page is only ever opened in a browser.</summary>
    internal static string? Web(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? text!.Trim()
            : null;

    private static bool Same(string? a, string b) =>
        a is not null && string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>What <c>winget show --id &lt;id&gt; --exact</c> prints: <c>Key: value</c> lines, nested ones indented under
/// their section (<c>Installer:</c>), with the manifest's homepage on a top-level <c>Homepage:</c> line when it has one.</summary>
public static class WingetShowOutput
{
    /// <summary>The top-level <c>Homepage:</c> line's URL; null when there's none, or it isn't an http(s) URL.</summary>
    public static string? Homepage(string output) =>
        output.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith("Homepage:", StringComparison.Ordinal))
            .Select(line => PackagePages.Web(line["Homepage:".Length..]))
            .FirstOrDefault(url => url is not null);
}
