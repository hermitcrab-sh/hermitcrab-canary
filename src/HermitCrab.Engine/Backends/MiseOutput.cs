using System.Text.Json;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>One version record of <c>mise ls --json</c>.</summary>
/// <param name="Version">The version it resolves to (<c>22.11.0</c>).</param>
/// <param name="Requested">What a config asks for (<c>22</c>, <c>latest</c>); null for an installed version no config asks for.</param>
/// <param name="Installed">It's on disk. A requested version that isn't is still listed, with this false.</param>
public sealed record MiseToolVersion(string Version, string? Requested, bool Installed)
{
    /// <summary>Where mise says it is (<c>install_path</c>). Its .NET's is a link into the root every SDK shares, which
    /// may be <c>DOTNET_ROOT</c>.</summary>
    public string? InstallPath { get; init; }
}

/// <summary>
/// What <c>mise ls --global --json</c> says: an object keyed by tool, each an array of version records with
/// <c>version</c>, <c>requested_version</c> (only when a config asks for it), <c>installed</c> and <c>active</c>. A
/// requested version that isn't installed has <c>installed: false</c>; there's no separate "missing" field.
/// </summary>
/// <param name="Tools">Each tool's versions, by the name mise keys it under.</param>
/// <param name="Failure">Why there's no verdict at all, or null when there is one.</param>
public sealed record MiseList(IReadOnlyDictionary<string, IReadOnlyList<MiseToolVersion>> Tools, string? Failure)
{
    public static MiseList Parse(CliResult result)
    {
        if (!result.Ok)
        {
            return Failed(result.Failure == CliFailure.ExitCode
                ? BackendResults.FirstLine(result.Message("mise ls failed."))
                : BackendResults.Why(result, "mise"));
        }

        try
        {
            using var document = JsonDocument.Parse(result.Stdout);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Failed("mise ls didn't print the JSON HermitCrab reads.");
            }

            var tools = new Dictionary<string, IReadOnlyList<MiseToolVersion>>(StringComparer.OrdinalIgnoreCase);
            foreach (var tool in document.RootElement.EnumerateObject())
            {
                if (tool.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                tools[tool.Name] = [.. tool.Value.EnumerateArray()
                    .Where(v => v.ValueKind == JsonValueKind.Object && MiseJson.String(v, "version") is not null)
                    .Select(v => new MiseToolVersion(
                        MiseJson.String(v, "version")!,
                        MiseJson.String(v, "requested_version"),
                        v.TryGetProperty("installed", out var installed) && installed.ValueKind == JsonValueKind.True)
                    {
                        InstallPath = MiseJson.String(v, "install_path"),
                    })];
            }

            return new MiseList(tools, null);
        }
        catch (JsonException)
        {
            return Failed("mise ls didn't print the JSON HermitCrab reads.");
        }
    }

    /// <summary>The records for the config's <paramref name="tool"/>; empty when mise lists none.</summary>
    public IReadOnlyList<MiseToolVersion> Find(string tool) => MiseJson.Find(Tools, tool) ?? [];

    private static MiseList Failed(string why) => new(new Dictionary<string, IReadOnlyList<MiseToolVersion>>(), why);
}

/// <summary>One tool <c>mise outdated --json</c> lists.</summary>
/// <param name="Current">The version installed; null when none is.</param>
/// <param name="Latest">The newest the request allows.</param>
public sealed record MiseOutdatedTool(string? Current, string? Latest);

/// <summary>
/// What <c>mise outdated --json</c> says: an object keyed by tool, listing only the tools with a newer version
/// within what the config asks for (<c>name</c>, <c>requested</c>, <c>current</c>, <c>latest</c>, <c>bump</c>,
/// <c>source</c>). A tool it leaves out is up to date. Without <c>--bump</c>, "newest" stays inside the request.
/// </summary>
public sealed class MiseOutdated
{
    private readonly Dictionary<string, MiseOutdatedTool> _tools = new(StringComparer.OrdinalIgnoreCase);

    private MiseOutdated()
    {
    }

    /// <summary>Null when the text isn't <c>mise outdated --json</c> output.</summary>
    public static MiseOutdated? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var outdated = new MiseOutdated();
            foreach (var tool in document.RootElement.EnumerateObject().Where(t => t.Value.ValueKind == JsonValueKind.Object))
            {
                outdated._tools[tool.Name] = new MiseOutdatedTool(MiseJson.String(tool.Value, "current"), MiseJson.String(tool.Value, "latest"));
            }

            return outdated;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The config's <paramref name="tool"/>, or null when mise counts it up to date.</summary>
    public MiseOutdatedTool? Find(string tool) => MiseJson.Find(_tools, tool);
}

internal static class MiseJson
{
    public static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? PackageVersion.Printable(text)
            : null;

    /// <summary>A tool by the config's name for it. mise may key a registry tool by its backend's full name
    /// (<c>aqua:jqlang/jq</c> for <c>jq</c>) or the config may: then the short names are matched, the part after the
    /// backend and any owner (<c>jq</c>).</summary>
    public static T? Find<T>(IReadOnlyDictionary<string, T> tools, string tool) where T : class =>
        tools.TryGetValue(tool, out var exact) ? exact
        : tools.Where(t => string.Equals(Short(t.Key), Short(tool), StringComparison.OrdinalIgnoreCase)).Select(t => t.Value).FirstOrDefault();

    private static string Short(string tool)
    {
        var name = tool[(tool.IndexOf(':') + 1)..];
        return name[(name.LastIndexOf('/') + 1)..];
    }
}
