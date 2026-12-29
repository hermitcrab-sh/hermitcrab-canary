using System.Globalization;
using System.Text.Json;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// What <c>brew info --json=v2 --installed</c> says about every installed formula and cask: the version installed,
/// the newest in Homebrew's index, and whether Homebrew counts it outdated. One command answers for the whole
/// machine; only the Brewfile's own entries are looked up in it, so the dozens of outdated dependencies a machine
/// has never reach the status list. Output recorded on a real Mac is in tests/…/Fixtures/brew.
///
/// <para>Each entry's own <c>outdated</c> is what <c>brew outdated</c> reports (checked against it on a Mac with
/// 96 outdated formulae and 7 casks), so the versions and the mark come from the same run.</para>
/// </summary>
public sealed class BrewInfo
{
    private readonly Dictionary<string, PackageVersion> _formulae = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackageVersion> _casks = new(StringComparer.OrdinalIgnoreCase);

    private BrewInfo()
    {
    }

    /// <summary>Null when the text isn't <c>brew info --json=v2</c> output.</summary>
    public static BrewInfo? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("formulae", out var formulae) || formulae.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("casks", out var casks) || casks.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var info = new BrewInfo();
            foreach (var formula in formulae.EnumerateArray())
            {
                if (Formula(formula) is { } version)
                {
                    info.Add(info._formulae, version, formula, "name", "full_name", "aliases", "oldnames");
                }
            }

            foreach (var cask in casks.EnumerateArray())
            {
                if (Cask(cask) is { } version)
                {
                    info.Add(info._casks, version, cask, "token", "full_token", "old_tokens");
                }
            }

            return info;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The versions of a Brewfile entry, or null when it isn't installed or isn't a formula or cask
    /// (<c>mas</c>, <c>vscode</c>). A Brewfile may name a tap's package in full or short.</summary>
    public PackageVersion? Find(NativeEntry entry)
    {
        var table = entry.Subtype switch
        {
            "brew" => _formulae,
            "cask" => _casks,
            _ => null,
        };
        if (table is null)
        {
            return null;
        }

        return table.GetValueOrDefault(entry.Id) ?? table.GetValueOrDefault(entry.Id[(entry.Id.LastIndexOf('/') + 1)..]);
    }

    /// <summary>The same entry with the index's freshness filled in.</summary>
    public BrewInfo WithIndexUpdatedAt(DateTimeOffset? at)
    {
        var info = new BrewInfo();
        foreach (var (key, value) in _formulae)
        {
            info._formulae[key] = value with { IndexUpdatedAt = at };
        }

        foreach (var (key, value) in _casks)
        {
            info._casks[key] = value with { IndexUpdatedAt = at };
        }

        return info;
    }

    // installed[] lists every keg on disk, oldest first; the linked one is what runs. "Newest" is written the way
    // brew writes an installed version, with the formula's revision (1.1_7), so the two compare as brew shows them.
    private static PackageVersion? Formula(JsonElement formula)
    {
        if (!formula.TryGetProperty("installed", out var installed) || installed.ValueKind != JsonValueKind.Array
            || installed.GetArrayLength() == 0)
        {
            return null;
        }

        var version = String(formula, "linked_keg")
            ?? installed.EnumerateArray().Select(k => String(k, "version")).LastOrDefault(v => v is not null);
        if (version is null)
        {
            return null;
        }

        var stable = formula.TryGetProperty("versions", out var versions) ? String(versions, "stable") : null;
        var revision = formula.TryGetProperty("revision", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
        return new PackageVersion(
            version,
            stable is null ? null : revision > 0 ? $"{stable}_{revision}" : stable,
            Bool(formula, "outdated"))
        {
            Pinned = Bool(formula, "pinned"),
            Index = "Homebrew",
        };
    }

    private static PackageVersion? Cask(JsonElement cask)
    {
        if (String(cask, "installed") is not { } recorded)
        {
            return null;
        }

        var newest = String(cask, "version");
        var updatesItself = Bool(cask, "auto_updates");
        var inApp = updatesItself ? AppVersion(cask, newest, recorded) : null;
        return new PackageVersion(inApp ?? recorded, newest, Bool(cask, "outdated"))
        {
            Pinned = Bool(cask, "pinned"),
            UpdatesItself = updatesItself,
            Recorded = inApp is null ? null : recorded,
            Index = "Homebrew",
        };
    }

    // The version in the app's own Info.plist, which brew reads for a cask's first app; like brew, only a cask with
    // exactly one app is trusted. A cask may write it as the short version, the build, or both ("1.5.3,6604",
    // "27.1.0-58756"), so when it's the newest or the recorded version it's given in the cask's own form. A build that
    // matches neither isn't shown alone: 15212 beside a newest of 1.4.0 says less than Homebrew's labelled record.
    private static string? AppVersion(JsonElement cask, string? newest, string recorded)
    {
        if (!cask.TryGetProperty("artifacts", out var artifacts) || artifacts.ValueKind != JsonValueKind.Array
            || artifacts.EnumerateArray().Count(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("app", out _)) != 1)
        {
            return null;
        }

        var version = BundleVersion(cask, "bundle_short_version");
        var build = BundleVersion(cask, "bundle_version");
        string?[] forms = [version, build, $"{version},{build}", $"{version}-{build}"];
        return new[] { newest, recorded }.FirstOrDefault(v => v is not null && forms.Contains(v)) ?? version;
    }

    // 0 and 0.0 are placeholders some apps ship with; brew ignores them too.
    private static string? BundleVersion(JsonElement cask, string name) =>
        String(cask, name) is { } version and not ("0" or "0.0") ? version : null;

    private void Add(Dictionary<string, PackageVersion> table, PackageVersion version, JsonElement entry, string name, string fullName, params string[] otherNames)
    {
        foreach (var key in new[] { name, fullName })
        {
            if (String(entry, key) is { } value)
            {
                table.TryAdd(value, version);
            }
        }

        foreach (var key in otherNames)
        {
            if (entry.TryGetProperty(key, out var names) && names.ValueKind == JsonValueKind.Array)
            {
                foreach (var alias in names.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String))
                {
                    table.TryAdd(alias.GetString()!, version);
                }
            }
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? PackageVersion.Printable(text)
            : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>
/// When Homebrew's index was last refreshed, so "newest" can say how old it is. <c>brew update</c> touches
/// <c>.git/FETCH_HEAD</c> in Homebrew's repository and rewrites the API files in its cache; the newest of those is
/// the answer. HermitCrab never runs <c>brew update</c> itself.
/// </summary>
public static class BrewIndex
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // $@ is the candidate brews (ToolLocator.Brew); the first that exists is asked where its repository and cache are.
    // GNU stat takes -c, BSD stat -f; each prints the file's mtime as seconds since the epoch.
    internal const string Script = """
        for b in "$@"; do command -v "$b" >/dev/null 2>&1 && break; done
        r=$("$b" --repository) && c=$("$b" --cache) || exit 1
        for f in "$r/.git/FETCH_HEAD" "$c"/api/internal/*.jws.json "$c"/api/formula.jws.json "$c"/api/cask.jws.json; do
          [ -f "$f" ] && { stat -c %Y "$f" 2>/dev/null || stat -f %m "$f"; }
        done
        exit 0
        """;

    public static CommandRequest Request(IReadOnlyDictionary<string, string> environment) =>
        new("/bin/sh", ["-c", Script, "sh", .. ToolLocator.Brew]) { Environment = environment, Timeout = Timeout };

    /// <summary>The newest of the times the probe printed, or null when it printed none.</summary>
    public static DateTimeOffset? Parse(CliResult result)
    {
        if (!result.Ok)
        {
            return null;
        }

        var newest = result.Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => long.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? seconds : (long?)null)
            .Max();
        return newest is { } s ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
    }
}
