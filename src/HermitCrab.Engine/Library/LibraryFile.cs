using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Library;

/// <summary>
/// The settings and recipes library: every published version of every entry, so a spec that pins one keeps getting
/// exactly it. <c>library.json</c> ships inside HermitCrab; a newer one can replace it at load
/// (<see cref="LibraryLoader"/>). See <c>src/HermitCrab.Engine/Library/README.md</c> for the format.
/// </summary>
/// <param name="Format">The file format. A HermitCrab refuses a format it doesn't know, as a whole.</param>
/// <param name="Serial">Goes up with every published change, so the newer of two files is the one with the higher serial.</param>
/// <param name="Settings">Settings, each version its own entry.</param>
/// <param name="Recipes">Recipes, each version its own entry.</param>
/// <param name="Skipped">What was left out and why: an entry of a kind, or with a field, this HermitCrab doesn't know, or
/// one that isn't valid. The rest of the file is still used.</param>
public sealed record LibraryFile(int Format, long Serial, IReadOnlyList<Tweak> Settings, IReadOnlyList<Recipe> Recipes, IReadOnlyList<string> Skipped)
{
    /// <summary>The one format this HermitCrab reads.</summary>
    public const int SupportedFormat = 1;

    public WindowsSettingsData? WindowsSettings { get; private init; }
    internal WindowsAppSnapshot? WindowsApps { get; private init; }

    private static readonly string[] Oses = ["macos", "windows", "linux"];
    private static readonly string[] Backends = ["brew", "winget", "mise"];

    /// <summary>Reads a library file. Refused as a whole when it isn't JSON, isn't a library, or is a format this HermitCrab
    /// doesn't know; otherwise each entry stands alone, and one it can't use is skipped (<see cref="Skipped"/>).</summary>
    public static LibraryParse Parse(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8);
        }
        catch (JsonException ex)
        {
            return LibraryParse.Refuse($"It isn't valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var formatNumber))
            {
                return LibraryParse.Refuse("It isn't a HermitCrab library: it has no format number.");
            }

            if (formatNumber != SupportedFormat)
            {
                return LibraryParse.Refuse(string.Create(CultureInfo.InvariantCulture,
                    $"It's library format {formatNumber}, and this HermitCrab reads format {SupportedFormat}. A newer HermitCrab can read it."));
            }

            if (!root.TryGetProperty("serial", out var serial) || serial.ValueKind != JsonValueKind.Number || !serial.TryGetInt64(out var serialNumber) || serialNumber < 0)
            {
                return LibraryParse.Refuse("It has no serial number.");
            }

            var skipped = new List<string>();
            var settings = new List<Tweak>();
            var recipes = new List<Recipe>();
            WindowsAppSnapshot? windowsApps = null;
            var sawWindowsApps = false;
            foreach (var section in root.EnumerateObject())
            {
                switch (section.Name)
                {
                    case "format" or "serial" or "sources" or "windowsSettings":
                        break;
                    case "settings" when section.Value.ValueKind == JsonValueKind.Array:
                        Read(section.Value, "settings", LibraryJsonContext.Default.Tweak, SettingProblem, settings, s => s.Ref, skipped);
                        break;
                    case "recipes" when section.Value.ValueKind == JsonValueKind.Array:
                        Read(section.Value, "recipes", LibraryJsonContext.Default.Recipe, RecipeProblem, recipes, r => r.Ref, skipped);
                        break;
                    case "settings" or "recipes":
                        return LibraryParse.Refuse($"Its {section.Name} aren't a list.");
                    case "windowsApps":
                        if (sawWindowsApps)
                        {
                            windowsApps = null;
                            skipped.Add("windowsApps: listed twice.");
                            break;
                        }

                        sawWindowsApps = true;
                        windowsApps = WindowsAppSnapshot.Read(section.Value, skipped);
                        break;
                    default:
                        skipped.Add($"{section.Name}: a kind of entry this HermitCrab doesn't know.");
                        break;
                }
            }

            var library = new LibraryFile(formatNumber, serialNumber, settings, recipes, skipped)
            {
                WindowsApps = windowsApps,
            };
            return new LibraryParse(library with { WindowsSettings = WindowsSettingsData.Read(root, library, skipped) }, null);
        }
    }

    // Each entry on its own, so one this build can't read leaves the rest. A field it doesn't know could change what the
    // entry means, so an entry with one is left out rather than half-read.
    private static void Read<T>(JsonElement list, string kind, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        Func<T, string?> problem, List<T> into, Func<T, LibraryRef> key, List<string> skipped)
    {
        var seen = new HashSet<LibraryRef>();
        var index = 0;
        foreach (var element in list.EnumerateArray())
        {
            var at = $"{kind}[{index++}]";
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || !element.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number < 1)
            {
                skipped.Add($"{at}: no id and version.");
                continue;
            }

            at = string.Create(CultureInfo.InvariantCulture, $"{at} {id.GetString()}@{number}");
            T entry;
            try
            {
                entry = element.Deserialize(type)!;
            }
            catch (JsonException ex)
            {
                skipped.Add($"{at}: {ex.Message}");
                continue;
            }

            if (problem(entry) is { } why)
            {
                skipped.Add($"{at}: {why}");
            }
            else if (!seen.Add(key(entry)))
            {
                skipped.Add($"{at}: listed twice; the first is used.");
            }
            else
            {
                into.Add(entry);
            }
        }
    }

    // Administrator actions are HermitCrab's own (MachineSetting): nothing in a library file can add one or stand in for one.
    private static string? SettingProblem(Tweak t) =>
        !LibraryRef.IsValidId(t.Id) ? "its id isn't one." :
        !Oses.Contains(t.Os) ? $"`{t.Os}` isn't an OS." :
        string.IsNullOrWhiteSpace(t.Check) || string.IsNullOrWhiteSpace(t.Set) == t.ByHand is null
            ? "it needs a check, and either a set command or what a person does by hand." :
        t.ByHand is { } hand && (t.Os != "windows" || t.Undo is not null || !LibraryRef.IsValidId(hand.Slot)
                || !SettingsPage.IsValid(hand.Page) || string.IsNullOrWhiteSpace(hand.Instructions))
            ? "one done by hand is for Windows, with a slot, an ms-settings: page, instructions and no undo." :
        t.MachineSlot is not null || MachineSetting.Library.Any(m => m.Id == t.Id || t.Os == "windows" && m.Slot == t.Slot)
            ? "administrator actions are built into HermitCrab." :
        null;

    private static string? RecipeProblem(Recipe r) =>
        !LibraryRef.IsValidId(r.Id) ? "its id isn't one." :
        r.Packages.Count == 0 ? "it's for no package." :
        r.Packages.FirstOrDefault(p => !Oses.Contains(p.Os) || !Backends.Contains(p.Backend) || string.IsNullOrWhiteSpace(p.Id)) is { } bad
            ? $"its package `{bad.Id}` needs an OS ({string.Join(", ", Oses)}) and a backend ({string.Join(", ", Backends)})." :
        r.Packages.Any(p => p.Check.Count == 0 || p.Check.Any(line => line is null) || p.Launch?.Any(line => line is null) == true)
            ? "each package needs a setup check." :
        r.Packages.GroupBy(p => (p.Os, p.Backend, p.Id)).Any(g => g.Count() > 1) ? "it lists a package twice." :
        null;

    /// <summary>Keep pinned setting and recipe versions. Refresh each valid Windows catalog independently.</summary>
    internal LibraryFile With(LibraryFile newer)
    {
        if (newer.Serial <= Serial)
        {
            return this;
        }

        var skipped = new List<string>(Skipped);
        skipped.AddRange(newer.Skipped);
        var merged = new LibraryFile(Format, newer.Serial,
            [.. Settings, .. newer.Settings.Where(s => !Settings.Any(o => o.Ref == s.Ref))],
            [.. Recipes, .. newer.Recipes.Where(r => !Recipes.Any(o => o.Ref == r.Ref))], skipped);
        return merged with
        {
            WindowsApps = newer.WindowsApps ?? WindowsApps,
            WindowsSettings = newer.WindowsSettings?.Validated(merged, skipped) ?? WindowsSettings,
        };
    }
}

/// <summary>A library file read, or why it was refused.</summary>
public sealed record LibraryParse(LibraryFile? Library, string? Refused)
{
    internal static LibraryParse Refuse(string why) => new(null, why);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Tweak))]
[JsonSerializable(typeof(Recipe))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
