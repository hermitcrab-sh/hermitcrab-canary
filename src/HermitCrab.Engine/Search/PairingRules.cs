using System.Text;
using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Search;

/// <summary>Why two packages, one from each OS's package manager, are the same thing: the kind of evidence their
/// addresses give, strongest first by <see cref="PairingRules.Weight"/>.</summary>
internal enum PairOrigin
{
    /// <summary>Both come from the same source repository.</summary>
    Repository,

    /// <summary>Both have the same homepage.</summary>
    Homepage,

    /// <summary>Both homepages are on the same site (one that isn't a code host, where everyone's are).</summary>
    Host,

    /// <summary>Both download from the same site (not a code host).</summary>
    Download,

    /// <summary>The homepage's domain is the WinGet package's publisher.</summary>
    Publisher,
}

/// <summary>A Homebrew formula or cask, with what the rules compare already worked out.</summary>
internal sealed class BrewSide
{
    public BrewSide(BrewIndexEntry entry, PackageSourceKind kind)
    {
        Entry = entry;
        Kind = kind;
        Token = entry.Name[(entry.Name.LastIndexOf('/') + 1)..];
        var at = Token.IndexOf('@', StringComparison.Ordinal);
        Base = at < 0 ? Token : Token[..at];
        Suffix = at < 0 ? "" : Token[(at + 1)..];
        TokenNorm = PairingRules.Norm(Token);
        BaseNorm = PairingRules.Norm(Base);
        Names = [TokenNorm];
        if (kind == PackageSourceKind.BrewCask && entry.Title is { } title)
        {
            Names.Add(PairingRules.Norm(title));
        }

        if (Suffix.Length == 0)
        {
            Names.Add(PairingRules.Norm(PairingRules.AppSuffix().Replace(Base, "")));
        }

        Names.Remove("");
        TokenWords = PairingRules.Words(Token);
        SuffixWords = PairingRules.Words(Suffix.Replace("developer-edition", "developeredition", StringComparison.Ordinal));
        Repositories = PackageMatcher.Repositories(new PackageHit(new PackageRef(kind, entry.Name), entry.Name) { Homepage = entry.Homepage, SourceUrl = entry.Source });
        HomeKey = PairingRules.UrlKey(entry.Homepage);
        HomeHost = PairingRules.Host(entry.Homepage);
        DownloadHost = PairingRules.Host(entry.Source);
        HomeLabel = PairingRules.DomainLabel(HomeHost);
        Major = Suffix.Length > 0 && char.IsAsciiDigit(Suffix[0]) ? Suffix : PairingRules.LeadingNumber().Match(entry.Version ?? "") is { Success: true } m ? m.Value : null;
    }

    public BrewIndexEntry Entry { get; }

    public PackageSourceKind Kind { get; }

    /// <summary>The name without its tap: <c>temurin@17</c>.</summary>
    public string Token { get; }

    /// <summary>The name before any <c>@</c>: <c>temurin</c>.</summary>
    public string Base { get; }

    /// <summary>What follows the <c>@</c>: a version (<c>17</c>) or a channel (<c>nightly</c>); empty when there's none.</summary>
    public string Suffix { get; }

    public string TokenNorm { get; }

    public string BaseNorm { get; }

    /// <summary>Every name it goes by, normalized: its token, a cask's own name, and its base with <c>-app</c> or
    /// <c>-desktop</c> taken off.</summary>
    public HashSet<string> Names { get; }

    public HashSet<string> TokenWords { get; }

    public HashSet<string> SuffixWords { get; }

    public IReadOnlyList<string> Repositories { get; }

    public string? HomeKey { get; }

    public string? HomeHost { get; }

    public string? DownloadHost { get; }

    public string? HomeLabel { get; }

    /// <summary>Its major version: the suffix when that's a number, else the newest version's first number.</summary>
    public string? Major { get; }
}

/// <summary>A WinGet package from the index, with what the rules compare already worked out.</summary>
internal sealed class WingetSide
{
    public WingetSide(WingetIndexEntry entry, bool localeVariant)
    {
        Entry = entry;
        Segments = entry.Id.Split('.');
        NameNorm = PairingRules.Norm(entry.Name);
        LastNorm = PairingRules.Norm(Segments[^1]);
        RestNorm = PairingRules.Norm(string.Concat(Segments.Skip(1)));
        MonikerNorm = PairingRules.Norm(entry.Moniker);
        PublisherNorm = PairingRules.Norm(Segments[0]);
        PublisherAndName = PublisherNorm + NameNorm;
        Number = PairingRules.IdNumber(Segments);
        Words = PairingRules.Words(PairingRules.Phrases(entry.Id.ToLowerInvariant() + " " + entry.Name.ToLowerInvariant()));
        IdWords = PairingRules.Words(entry.Id.ToLowerInvariant());
        Tags = [.. entry.Tags.Select(PairingRules.Norm)];
        Commands = [.. entry.Commands.Select(PairingRules.Norm)];
        Publishers = [.. entry.Publishers, PublisherNorm];
        LocaleVariant = localeVariant;
    }

    public WingetIndexEntry Entry { get; }

    public string[] Segments { get; }

    public string NameNorm { get; }

    public string LastNorm { get; }

    /// <summary>The id after its first segment, run together: <c>Temurin17JDK</c>, normalized.</summary>
    public string RestNorm { get; }

    public string MonikerNorm { get; }

    public string PublisherNorm { get; }

    /// <summary>The id's first segment and the name run together: a cask named "Mozilla Firefox" for one called
    /// Firefox.</summary>
    public string PublisherAndName { get; }

    /// <summary>The version an id carries as a segment (<c>EclipseAdoptium.Temurin.17.JDK</c>: 17), or null.</summary>
    public string? Number { get; }

    /// <summary>The words of its id and name: what says it's a channel (<c>beta</c>) or an MSIX build.</summary>
    public HashSet<string> Words { get; }

    public HashSet<string> IdWords { get; }

    public HashSet<string> Tags { get; }

    public HashSet<string> Commands { get; }

    public HashSet<string> Publishers { get; }

    /// <summary>A locale's build of another package in the index (<c>Mozilla.Firefox.de</c>).</summary>
    public bool LocaleVariant { get; }
}

/// <summary>
/// The rules that say a Homebrew package and a WinGet package are the same thing, measured against 165 hand-checked
/// pairs, 163 the other way and 80 unseen packages (tests/…/Fixtures/pairing). A pair needs both a name signal (the
/// same name, moniker, id or command) and an origin signal (<see cref="PairOrigin"/>): a name alone pairs Cloudflare's
/// WARP with the Warp terminal, and a repository alone the BLAKE3 library with its b3sum command. Channels must agree
/// (no beta for a stable package), a version in a WinGet id must be the Homebrew one's, and MSIX builds and locale
/// variants are never offered. Two equally good answers are no answer.
/// </summary>
internal static partial class PairingRules
{
    private static readonly HashSet<string> CodeHosts = new(StringComparer.Ordinal)
    {
        "github.com", "gitlab.com", "sourceforge.net", "downloads.sourceforge.net", "codeberg.org", "bitbucket.org", "aka.ms", "gnu.org",
        "ftpmirror.gnu.org", "objects.githubusercontent.com", "github.io", "pypi.org", "files.pythonhosted.org", "npmjs.com", "crates.io",
    };

    private static readonly string[] ChannelWords =
    [
        "beta", "canary", "nightly", "dev", "development", "insiders", "insider", "preview", "eap", "alpha", "rc", "prerelease", "twilight",
        "esr", "developeredition", "lts", "nightlybuild",
    ];

    private static readonly string[] VariantWords =
    [
        "msix", "portable", "x86", "arm64", "exe", "user", "machine", "cli", "sdk", "helppack", "agent", "free", "jre", "classic", "shared",
        "essentials", "mono", "gnu",
    ];

    public static int Weight(PairOrigin origin) => origin switch
    {
        PairOrigin.Repository or PairOrigin.Homepage => 3,
        PairOrigin.Host or PairOrigin.Download => 2,
        _ => 1,
    };

    /// <summary>How strongly the names say they're the same: 3 the same name; 2 the moniker is the token, or the id
    /// ends with the name, or the name is the id's version taken off; 1 a formula's command; 0 not at all.</summary>
    public static int NameSignal(BrewSide brew, WingetSide winget)
    {
        if (winget.NameNorm.Length > 0 && (brew.Names.Contains(winget.NameNorm) || brew.Names.Contains(winget.PublisherAndName)))
        {
            return 3;
        }

        if (winget.MonikerNorm.Length > 0 && winget.MonikerNorm == brew.TokenNorm)
        {
            return 2;
        }

        if (brew.Names.Contains(winget.LastNorm) || brew.Names.Contains(winget.RestNorm))
        {
            return 2;
        }

        // A name or moniker with the version taken off: "Microsoft .NET SDK 11.0" or dotnet-sdk-11.
        if (winget.Number is { } number)
        {
            var bare = number.Replace(".", "", StringComparison.Ordinal);
            foreach (var name in new[] { winget.NameNorm, winget.MonikerNorm })
            {
                if (name.Length > bare.Length && name.EndsWith(bare, StringComparison.Ordinal)
                    && name[..^bare.Length] is var stem && (brew.Names.Contains(stem) || stem == brew.BaseNorm))
                {
                    return 2;
                }
            }
        }

        return brew.Kind == PackageSourceKind.BrewFormula && winget.Commands.Contains(brew.TokenNorm) ? 1 : 0;
    }

    /// <summary>What says the two come from the same place, the strongest first, with what matched; null when nothing
    /// does.</summary>
    public static (PairOrigin Origin, string What)? Origin(BrewSide brew, WingetSide winget, WingetManifest manifest)
    {
        var installers = manifest.InstallerUrls;
        var theirs = new[] { manifest.Homepage, manifest.ReleaseNotesUrl, manifest.PublisherUrl }.Concat(installers).Select(PackageMatcher.Repository).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (brew.Repositories.FirstOrDefault(theirs.Contains) is { } repository)
        {
            return (PairOrigin.Repository, repository);
        }

        if (brew.HomeKey is { } key && (key == UrlKey(manifest.Homepage) || key == UrlKey(manifest.PublisherUrl)))
        {
            return (PairOrigin.Homepage, key);
        }

        var home = brew.HomeHost;
        if (home is not null && !CodeHosts.Contains(home) && (home == Host(manifest.Homepage) || home == Host(manifest.PublisherUrl)))
        {
            return (PairOrigin.Host, home);
        }

        if (brew.DownloadHost is { } download && !CodeHosts.Contains(download) && installers.Any(i => Host(i) == download))
        {
            return (PairOrigin.Download, download);
        }

        return brew.HomeLabel is { Length: > 3 } label && !CodeHosts.Contains(home!) && Norm(label) is { Length: > 0 } owner
            && winget.Publishers.Any(p => p.StartsWith(owner, StringComparison.Ordinal))
            ? (PairOrigin.Publisher, home!)
            : null;
    }

    /// <summary>The channels agree (a stable package for a stable one, a beta for a beta; LTS may be extra), and it's
    /// neither an MSIX build nor a locale's.</summary>
    public static bool ChannelAgrees(BrewSide brew, WingetSide winget)
    {
        if (winget.Words.Contains("msix") || winget.LocaleVariant)
        {
            return false;
        }

        var want = brew.SuffixWords;
        var have = ChannelWords.Where(winget.Words.Contains).ToHashSet(StringComparer.Ordinal);
        if (have.Any(c => !want.Contains(c) && c != "lts"))
        {
            return false;
        }

        if (want.Any(w => w != "esr") && !want.Overlaps(have))
        {
            return false;
        }

        return !want.Contains("esr") || winget.Words.Contains("esr");
    }

    /// <summary>A version in the WinGet id (Temurin's 17) is the Homebrew package's.</summary>
    public static bool VersionAgrees(BrewSide brew, WingetSide winget)
    {
        if (winget.Number is not { } number)
        {
            return true;
        }

        if (brew.Major is not { } major)
        {
            return false;
        }

        return number == major || (number.Split('.')[0] == major.Split('.')[0] && (brew.Suffix.Length == 0 || number == brew.Suffix));
    }

    /// <summary>How many variant words (portable, x86, cli…) the WinGet id has that the Homebrew name doesn't.</summary>
    public static int Variants(BrewSide brew, WingetSide winget) => VariantWords.Count(w => winget.IdWords.Contains(w) && !brew.TokenWords.Contains(w));

    /// <summary>Lowercase letters and digits only, <c>+</c> spelled out, and a locale, architecture or scope in
    /// parentheses dropped: "Mozilla Firefox (en-US)" is <c>mozillafirefox</c>.</summary>
    public static string Norm(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var plain = Qualifier().Replace(text, "").ToLowerInvariant().Replace("+", "plus", StringComparison.Ordinal);
        var builder = new StringBuilder(plain.Length);
        foreach (var c in plain)
        {
            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Runs of lowercase letters.</summary>
    public static HashSet<string> Words(string text) => [.. LowerWord().Matches(text).Select(m => m.Value)];

    /// <summary>Two-word channel names as one word.</summary>
    public static string Phrases(string lower) =>
        lower.Replace("pre-release", "prerelease", StringComparison.Ordinal).Replace("developer edition", "developeredition", StringComparison.Ordinal);

    /// <summary>The version an id carries as a segment: <c>17</c>, <c>3.13</c> (<c>Python.3.13</c>), <c>3.13</c>
    /// (<c>3_13</c>).</summary>
    public static string? IdNumber(string[] segments)
    {
        var at = Array.FindIndex(segments, s => IdVersion().IsMatch(s));
        if (at < 0)
        {
            return null;
        }

        var number = segments[at];
        if (at + 1 < segments.Length && segments[at + 1].Length > 0 && segments[at + 1].All(char.IsAsciiDigit))
        {
            number += "." + segments[at + 1];
        }

        return number.Replace('_', '.');
    }

    public static bool IsLocale(string segment) => LocaleSegment().IsMatch(segment);

    /// <summary>An address's host, lowercase, without <c>www.</c>; null when it isn't an absolute address.</summary>
    public static string? Host(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? WithoutWww(uri.Host.ToLowerInvariant()) : null;

    /// <summary>An address as a page to compare: host without <c>www.</c> and path, lowercase, without a trailing
    /// slash, <c>index.html</c> or <c>/en-us</c>.</summary>
    public static string? UrlKey(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return null;
        }

        var path = TrailingPage().Replace(uri.AbsolutePath.TrimEnd('/'), "").ToLowerInvariant();
        return WithoutWww(uri.Host.ToLowerInvariant()) + path;
    }

    /// <summary>The name a host is registered under: <c>mozilla</c> for <c>www.mozilla.org</c>, <c>bbc</c> for
    /// <c>bbc.co.uk</c>.</summary>
    public static string? DomainLabel(string? host)
    {
        if (host is null)
        {
            return null;
        }

        var parts = host.Split('.');
        if (parts.Length >= 3 && parts[^2] is "co" or "com" or "org" or "net" && parts[^1].Length == 2)
        {
            return parts[^3];
        }

        return parts.Length >= 2 ? parts[^2] : parts[0];
    }

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;

    [GeneratedRegex(@"\((?:[a-z]{2}(?:-[a-z]{2,4})?|x64|x86|64-bit|32-bit|user|machine)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Qualifier();

    [GeneratedRegex("[a-z]+")]
    private static partial Regex LowerWord();

    [GeneratedRegex(@"^[0-9]+(_[0-9]+)?$")]
    private static partial Regex IdVersion();

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z0-9]{2,8})*$")]
    private static partial Regex LocaleSegment();

    [GeneratedRegex("-(app|desktop)$")]
    internal static partial Regex AppSuffix();

    [GeneratedRegex("^[0-9]+")]
    internal static partial Regex LeadingNumber();

    [GeneratedRegex(@"/(index\.html?|en(-us)?)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingPage();
}
