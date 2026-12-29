using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Setup;

internal sealed record WindowsApp(string Category, string Title, string[] Names, string? Warning = null, bool Manual = false);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(WindowsApp))]
internal sealed partial class WindowsAppJsonContext : JsonSerializerContext;

internal sealed class WindowsAppSnapshot
{
    private readonly Dictionary<string, WindowsApp> _byName = new(StringComparer.OrdinalIgnoreCase);

    private WindowsAppSnapshot(WindowsApp[] apps) => Apps = Array.AsReadOnly(apps);

    internal IReadOnlyList<WindowsApp> Apps { get; }

    internal WindowsApp? ByName(string name) => _byName.GetValueOrDefault(name);

    private static bool Label(string text) =>
        text.Length > 0 && text.Trim() == text && !text.Contains('\n') && ToolText.IsPrintable(text);

    internal static bool PackageName(string? name) => name is { Length: >= 3 and <= 50 }
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && name.Any(char.IsAsciiLetterOrDigit);

    // The array is one snapshot. Never activate just the readable part of a newer catalog.
    internal static WindowsAppSnapshot? Read(JsonElement section, List<string> skipped)
    {
        if (section.ValueKind != JsonValueKind.Array || section.GetArrayLength() == 0)
        {
            skipped.Add("windowsApps: expected a non-empty list.");
            return null;
        }

        var apps = new WindowsApp[section.GetArrayLength()];
        var snapshot = new WindowsAppSnapshot(apps);
        var i = 0;
        foreach (var entry in section.EnumerateArray())
        {
            WindowsApp? app;
            try
            {
                app = entry.Deserialize(WindowsAppJsonContext.Default.WindowsApp);
            }
            catch (JsonException ex)
            {
                skipped.Add($"windowsApps[{i}]: {ex.Message}");
                return null;
            }

            if (app is null || !Label(app.Category) || !Label(app.Title)
                || (app.Warning is { } warning ? !Label(warning) : app.Manual || entry.TryGetProperty("warning", out _)))
            {
                skipped.Add($"windowsApps[{i}]: expected single-line labels and a warning for manual removal.");
                return null;
            }

            if (app.Names.Length == 0)
            {
                skipped.Add($"windowsApps[{i}]: expected at least one Appx package name.");
                return null;
            }

            foreach (var name in app.Names)
            {
                if (!PackageName(name) || !snapshot._byName.TryAdd(name, app))
                {
                    skipped.Add($"windowsApps[{i}]: expected unique, exact Appx package names.");
                    return null;
                }
            }

            apps[i++] = app;
        }

        return snapshot;
    }
}
