using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>The counterpart cache file: another OS's package's key, and this OS's package found or added for it
/// (<see cref="Counterparts.Key"/> both).</summary>
internal sealed record CounterpartFile(int Format, Dictionary<string, string> Counterparts);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CounterpartFile))]
internal sealed partial class CounterpartJsonContext : JsonSerializerContext;

/// <summary>
/// Which of this OS's packages was found or added for another OS's, kept in <see cref="HermitCrabCache"/> so What's next
/// can say how many are left without looking anything up, and the list of them all needn't look again for one whose
/// counterpart the repo has. A fact about two packages, not about a repo: <c>cask:firefox</c> is
/// <c>winget:mozilla.firefox</c> wherever. Deleting it only means the next look finds them again. Never an error: a file
/// that won't read is an empty cache.
/// </summary>
public sealed class CounterpartCache(ITransport transport, TargetInfo target)
{
    internal const string CacheName = "counterparts.json";
    internal const int Format = 1;

    /// <summary>The most it keeps, well past a repo's packages; past it, the first ones read are dropped.</summary>
    internal const int Limit = 2000;

    public string CachePath => BackendResults.Combine(HermitCrabCache.Directory(target), CacheName, target);

    /// <summary>Every counterpart known, by the other OS's package's key.</summary>
    public async Task<IReadOnlyDictionary<string, PackageRef>> LoadAsync(CancellationToken ct = default)
    {
        var known = new Dictionary<string, PackageRef>(StringComparer.Ordinal);
        foreach (var (key, value) in await ReadAsync(ct).ConfigureAwait(false))
        {
            // An App Store app is known by its number. Its name may be one an add would refuse (a # in a hand-written mas
            // line), but nothing here is ever written to a Brewfile, only looked for in it.
            if (Counterparts.FromKey(value) is { } package && (package.IsWritable || package is { Kind: PackageSourceKind.MasApp, AppStoreId: > 0 }))
            {
                known[key] = package;
            }
        }

        return known;
    }

    /// <summary>Keeps each of <paramref name="found"/>: another OS's package and this OS's for it. Nothing is written when
    /// they're all known already. False when the file couldn't be written, so they'll be looked for again.</summary>
    public async Task<bool> SaveAsync(IEnumerable<(PackageRef Original, PackageRef Counterpart)> found, CancellationToken ct = default)
    {
        var file = await ReadAsync(ct).ConfigureAwait(false);
        var changed = false;
        foreach (var (original, counterpart) in found)
        {
            var (key, value) = (Counterparts.Key(original), Counterparts.Key(counterpart));
            if (file.GetValueOrDefault(key) != value)
            {
                file[key] = value;
                changed = true;
            }
        }

        if (!changed)
        {
            return true;
        }

        var kept = file.Skip(Math.Max(0, file.Count - Limit)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        try
        {
            await transport.WriteFileAsync(CachePath, JsonSerializer.Serialize(new CounterpartFile(Format, kept), CounterpartJsonContext.Default.CounterpartFile), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(CachePath, ct).ConfigureAwait(false) is { } json
                && JsonSerializer.Deserialize(json, CounterpartJsonContext.Default.CounterpartFile) is { Format: Format, Counterparts: { } counterparts }
                ? new Dictionary<string, string>(counterparts, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
