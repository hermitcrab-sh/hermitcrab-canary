using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>
/// A highlighted package in full, as both the package search's footer and a list's choices show it, so the two say the
/// same about a package: its name, source, version and installs; its description; what's worth knowing before picking
/// it; and its page, with the key that opens it.
/// </summary>
/// <param name="package">The highlighted result.</param>
/// <param name="os">This machine's OS, which picks the page (<see cref="RepoActions.PageFor"/>).</param>
/// <param name="pageKey">The key that opens the page from where the keys are: <c>o</c> or <c>^o</c>.</param>
public sealed class PackageDetails(PackageHit package, TargetOs os, string pageKey)
{
    private const string Separator = " · ";

    public PackageHit Package => package;

    /// <summary>Name, source, version and installs: <c>ripgrep · Homebrew formula · 15.2.0 · 82k installs/30d</c>.</summary>
    public string Title => Fit(int.MaxValue);

    /// <summary>Its description, which the view wraps to two lines and trims after them.</summary>
    public string? Description => package.Description;

    /// <summary>What's worth knowing before picking it: deprecated, already listed, or why it can't be added.</summary>
    public string? Note => string.Join("  ", new[]
    {
        package.Deprecated ? "Deprecated: it still installs, but may stop." : null,
        package.ListedIn is { } file ? $"Already in {file}." : null,
        RepoActions.WingetRefusal(package.Ref),
    }.OfType<string>()) is { Length: > 0 } note ? note : null;

    /// <summary>Its page (<see cref="RepoActions.PageFor"/>); null when it has none.</summary>
    public string? Page => RepoActions.PageFor(package, os);

    /// <summary>The page without its scheme: <c>formulae.brew.sh/formula/ripgrep</c>.</summary>
    public string? Link => Page is { } url ? Bare(url) : null;

    /// <summary>The project's homepage as its index gives it, when that isn't <see cref="Page"/>: a formula's own site
    /// beside its page on formulae.brew.sh. Null when the index has none (WinGet's search gives none) or it's the
    /// page.</summary>
    public string? Homepage => Uri.TryCreate(package.Homepage?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
        && package.Homepage!.Trim() is var home && !string.Equals(home.TrimEnd('/'), Page?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            ? home
            : null;

    public bool HasPage => Page is not null;

    public string PageKey => pageKey;

    private static string Bare(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url["https://".Length..]
        : url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? url["http://".Length..] : url;

    /// <summary>
    /// <see cref="Title"/> in <paramref name="width"/> columns. The installs come last but are never what's cut: a long
    /// name or version is (<c>Google Chrome (google-chrome) · Homebrew cask · 159.0.81… · 100k installs/30d</c>).
    /// </summary>
    public string Fit(int width)
    {
        var lead = string.Join(Separator, new[] { Named(package), package.Ref.SourceLabel, package.Version }.OfType<string>());
        if (AddItemViewModel.Popularity(package.Installs) is not { } installs)
        {
            return Trim(lead, width);
        }

        var tail = Separator + installs;
        return width - tail.Length is var room && room > 0 ? Trim(lead, room) + tail : Trim(installs, width);
    }

    /// <summary>The page in <paramref name="width"/> columns, its middle cut out (<see cref="AddItemViewModel.TrimMiddle"/>),
    /// then the homepage when there's one: <c>formulae.brew.sh/formula/awscli · aws.amazon.com/cli</c>. Short of room, the
    /// homepage loses its middle, and goes when too little of it would show; the page stays whole while it fits.</summary>
    public string FitLink(int width)
    {
        width = Math.Max(0, width);
        if (Link is not { } link)
        {
            return "";
        }

        var home = Homepage is { } homepage ? Bare(homepage) : null;
        var room = width - Separator.Length;
        if (home is null || room < 2)
        {
            return AddItemViewModel.TrimMiddle(link, width);
        }

        if (link.Length + home.Length <= room)
        {
            return link + Separator + home;
        }

        // The page is what the key opens, so it's never cut to make room: the homepage takes what's left, or goes.
        return room - link.Length is var homeRoom && homeRoom >= MinHomepage
            ? link + Separator + AddItemViewModel.TrimMiddle(home, homeRoom)
            : AddItemViewModel.TrimMiddle(link, width);
    }

    // Fewer columns than this and a homepage cut in its middle says too little to be worth the line.
    private const int MinHomepage = 12;

    internal static string Named(PackageHit hit) => hit.Name.Equals(hit.Id, StringComparison.OrdinalIgnoreCase) ? hit.Id : $"{hit.Name} ({hit.Id})";

    private static string Trim(string text, int width) =>
        text.Length <= width ? text : width <= 0 ? "" : string.Concat(text.AsSpan(0, width - 1), "…");
}
