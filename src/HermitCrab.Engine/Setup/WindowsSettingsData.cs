using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Picker metadata for one library serial. Ordinary settings own their pins. Administrator
/// choices can only select an existing action by its exact id, never supply any part of it.</summary>
public sealed record WindowsSettingsData(string Revision, IReadOnlyList<string> Categories,
    IReadOnlyList<string> Recommended, IReadOnlyList<string> Notes, IReadOnlyList<WindowsGuidance> Guidance,
    IReadOnlyList<AdministratorChoice> Administrator)
{
    internal static WindowsSettingsData? Read(JsonElement root, LibraryFile library, List<string> skipped)
    {
        if (!root.TryGetProperty("windowsSettings", out var section))
        {
            return null;
        }

        if (root.EnumerateObject().Count(p => p.NameEquals("windowsSettings")) != 1 || section.ValueKind != JsonValueKind.Object)
        {
            skipped.Add("windowsSettings: expected a single object.");
            return null;
        }

        try
        {
            var data = section.Deserialize(WindowsSettingsJsonContext.Default.WindowsSettingsData)!;
            // A nonempty preset may legitimately have no supported choices on this build.
            if (data.Recommended.Count == 0)
            {
                skipped.Add("windowsSettings: no recommendations.");
                return null;
            }

            return data.Validated(library, skipped);
        }
        catch (JsonException ex)
        {
            skipped.Add($"windowsSettings: {ex.Message}");
            return null;
        }
    }

    internal WindowsSettingsData? Validated(LibraryFile library, List<string> skipped)
    {
        WindowsSettingsData? Invalid(string why)
        {
            skipped.Add($"windowsSettings: {why}");
            return null;
        }

        if (Revision.Length != 40 || !Revision.All(char.IsAsciiHexDigit))
        {
            return Invalid("expected a Win11Debloat commit id.");
        }

        var names = new HashSet<string>(["All settings", "Configured", "Needs attention"], StringComparer.OrdinalIgnoreCase);
        if (Categories.Count == 0 || Categories.Any(c => !Text(c, 80) || !names.Add(c)))
        {
            return Invalid("missing, reserved or duplicate category.");
        }

        if (Notes.Count == 0 || Notes.Any(n => !Text(n)))
        {
            return Invalid("missing or invalid notes.");
        }

        // Resolve against the same latest, non-retired choices as Add item, without consulting Current.
        var available = TweakCatalog.For(TargetOs.Windows, library).ToDictionary(t => t.Id, StringComparer.Ordinal);
        var slots = available.Values.Select(t => t.Slot).ToHashSet(StringComparer.Ordinal);
        foreach (var item in Guidance)
        {
            if (item is null || !LibraryRef.IsValidId(item.Slot) || !Text(item.Slot, 200) || !slots.Remove(item.Slot) || !Categories.Contains(item.Category) || !Text(item.Description))
            {
                return Invalid($"invalid or duplicate guidance for {item?.Slot}.");
            }
        }

        // New HC releases can ship more compiled actions. Keep this build's subset and
        // record each omission so LibrarySigning.Plan still refuses an incomplete catalog.
        var bySlot = new Dictionary<string, string>(StringComparer.Ordinal);
        var compiled = MachineSetting.Library.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var actions = new List<AdministratorChoice>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Administrator)
        {
            if (item is null || !ValidId(item.Id) || !ids.Add(item.Id) || available.ContainsKey(item.Id)
                || !(Categories.Contains(item.Category) || item.Category == "Administrator") || !Text(item.Description))
            {
                return Invalid($"invalid or conflicting administrator choice {item?.Id}.");
            }

            if (!compiled.TryGetValue(item.Id, out var action))
            {
                skipped.Add($"windowsSettings: unknown administrator choice {item.Id}.");
                continue;
            }

            if (item.Category == "Administrator" && action.Category != item.Category
                || bySlot.TryGetValue(action.Slot, out var category) && category != item.Category)
            {
                return Invalid($"invalid or conflicting administrator choice {item.Id}.");
            }

            bySlot[action.Slot] = item.Category;
            available.Add(item.Id, action);
            actions.Add(item);
        }

        var selected = new HashSet<string>(StringComparer.Ordinal);
        var recommendations = new List<string>();
        foreach (var id in Recommended)
        {
            if (!ValidId(id))
            {
                return Invalid($"invalid recommendation {id}.");
            }

            if (!available.TryGetValue(id, out var choice))
            {
                if (compiled.ContainsKey(id))
                {
                    return Invalid($"administrator choice {id} is not offered.");
                }

                skipped.Add($"windowsSettings: unknown recommendation {id}.");
                continue;
            }

            if (!LibraryRef.IsValidId(choice.Slot) || !selected.Add(choice.Slot))
            {
                return Invalid($"conflicting recommendation {id}.");
            }

            recommendations.Add(id);
        }

        return actions.Count == Administrator.Count && recommendations.Count == Recommended.Count
            ? this : this with { Administrator = actions, Recommended = recommendations };
    }

    private static bool ValidId(string? id) => Text(id, 200) && LibraryRef.IsValidId(id);

    private static bool Text(string? text, int limit = 1024) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit && text.Trim() == text
        && !text.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    // Keep the compiled cautions alongside replacement descriptions for policies with side effects.
    public static string AdministratorAdvice(Tweak tweak)
    {
        var original = MachineSetting.Library.FirstOrDefault(t => t.Id == tweak.Id);
        return original is not null && original.Description != tweak.Description && original.Slot is
            "windows-widgets" or "windows-search-suggestions" or "windows-ai-service" or "windows-standby-ac"
            or "windows-standby-dc" or "windows-location" or "windows-device-coinstallers" or "windows-firmware-apps"
            ? $"{tweak.Description} {original.Description}" : tweak.Description;
    }

    internal IEnumerable<Tweak> Actions()
    {
        var compiled = MachineSetting.Library.ToDictionary(t => t.Id, StringComparer.Ordinal);
        foreach (var item in Administrator)
        {
            var action = compiled[item.Id];
            yield return action.Category == item.Category && action.Description == item.Description
                ? action : action with { Category = item.Category, Description = item.Description };
        }
    }
}

public sealed record WindowsGuidance(string Slot, string Category, string Description);
public sealed record AdministratorChoice(string Id, string Category, string Description);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(WindowsSettingsData))]
internal sealed partial class WindowsSettingsJsonContext : JsonSerializerContext;
