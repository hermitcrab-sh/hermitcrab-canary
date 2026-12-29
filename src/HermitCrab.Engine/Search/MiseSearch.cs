using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

// One tool of `mise registry --json` (RegistryToolOutput in mise's src/cli/registry.rs): description, url and aliases
// are left out when a tool has none.
internal sealed record MiseRegistryTool(string? Short, IReadOnlyList<string>? Backends, string? Description, string? Url, IReadOnlyList<string>? Aliases);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IReadOnlyList<MiseRegistryTool>))]
internal sealed partial class MiseRegistryJsonContext : JsonSerializerContext;

/// <summary>
/// Searches mise's registry: the tools mise knows by a short name (<c>ripgrep</c>, <c>node</c>), each with the backends
/// it installs them through. <c>mise registry --json</c> lists them all, from mise's own binary, so it's read once and
/// searched here; a mise without <c>--json</c> gets its plain table instead, which has names and backends but no
/// descriptions. With no mise at all, the results say so. What's installed comes from <c>mise ls --installed --json</c>.
/// </summary>
public sealed class MiseSearchSource(ITransport transport, TargetInfo target) : IPackageSource
{
    internal const int Limit = 30;

    private readonly Lock _gate = new();
    private Task<(IReadOnlyList<PackageHit>? Tools, SourceResult? Problem)>? _registry;
    private Task<IReadOnlySet<string>?>? _installed;

    public string Name => "mise";

    public TimeSpan Timeout => TimeSpan.FromSeconds(20);

    public Task WarmAsync(CancellationToken ct = default) => Task.WhenAll(Registry(), Installed()).WaitAsync(ct);

    public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var (tools, problem) = await Registry().WaitAsync(ct).ConfigureAwait(false);
        if (tools is null)
        {
            return problem!;
        }

        var installed = await Installed().WaitAsync(ct).ConfigureAwait(false);
        return new SourceResult(Name, SearchOutcome.Answered, [.. SearchText.Best(tools, query, t => (t.Name, t.OtherIds, t.Description), Limit)
            .Select(t => t with { Installed = installed is null ? null : new[] { t.Id }.Concat(t.OtherIds).Any(installed.Contains) })]);
    }

    private Task<(IReadOnlyList<PackageHit>?, SourceResult?)> Registry()
    {
        lock (_gate)
        {
            return _registry ??= ReadRegistryAsync();
        }
    }

    private Task<IReadOnlySet<string>?> Installed()
    {
        lock (_gate)
        {
            return _installed ??= ListInstalledAsync();
        }
    }

    private async Task<(IReadOnlyList<PackageHit>?, SourceResult?)> ReadRegistryAsync()
    {
        var json = await MiseAsync(["registry", "--json"]).ConfigureAwait(false);
        if (json.Failure == CliFailure.NotStarted)
        {
            return (null, SourceResult.Unavailable(Name, "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row."));
        }

        if (json.Ok && MiseRegistryOutput.ParseJson(json.Stdout) is { } tools)
        {
            return (tools, null);
        }

        // An older mise refuses the flag; its table still has every name.
        var table = json.Failure == CliFailure.ExitCode ? await MiseAsync(["registry"]).ConfigureAwait(false) : json;
        return table.Ok && MiseRegistryOutput.ParseTable(table.Stdout) is { Count: > 0 } listed
            ? (listed, null)
            : (null, SourceResult.Failed(Name, $"mise registry didn't list its tools: {BackendResults.Why(table, "mise")}"));
    }

    private async Task<IReadOnlySet<string>?> ListInstalledAsync()
    {
        var run = await MiseAsync(["ls", "--installed", "--json"]).ConfigureAwait(false);
        var list = MiseList.Parse(run);
        return list.Failure is null ? list.Tools.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
    }

    // From the home directory, so a project's mise.toml doesn't count, as the mise backend runs it.
    private Task<CliResult> MiseAsync(IReadOnlyList<string> arguments) =>
        ToolLocator.RunAsync(transport, ToolLocator.Mise(target), exe => new CommandRequest(exe, arguments)
        {
            WorkingDirectory = target.HomeDirectory,
            Timeout = Timeout,
        }, CancellationToken.None);
}

/// <summary>What <c>mise registry</c> prints. Constructed from mise's source, not recorded: see tests/…/Fixtures/mise.</summary>
public static class MiseRegistryOutput
{
    /// <summary><c>mise registry --json</c>: an array of <c>{short, backends, description?, url?, aliases?}</c>. A
    /// tool's other names are its aliases and its backends (<c>aqua:BurntSushi/ripgrep</c>), which a config may use in
    /// place of the short name. Null when it isn't that JSON.</summary>
    public static IReadOnlyList<PackageHit>? ParseJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, MiseRegistryJsonContext.Default.IReadOnlyListMiseRegistryTool) is { } tools
                ? [.. tools.Select(t => Hit(t.Short, [.. t.Aliases ?? [], .. t.Backends ?? []], t.Description, t.Url)).OfType<PackageHit>()]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><c>mise registry</c>: a <c>Tool  Backends</c> header, then a tool per line, its backends after it,
    /// separated by spaces.</summary>
    public static IReadOnlyList<PackageHit> ParseTable(string output) =>
        [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words is not ["Tool", "Backends", ..])
            .Select(words => Hit(words[0], words[1..], null, null))
            .OfType<PackageHit>()];

    private static PackageHit? Hit(string? name, IEnumerable<string> others, string? description, string? url) =>
        SearchText.Clean(name) is { } tool
            ? new PackageHit(new PackageRef(PackageSourceKind.Mise, tool), tool)
            {
                Description = SearchText.Clean(description),
                Homepage = SearchText.Clean(url),
                OtherIds = [.. others.Select(SearchText.Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            }
            : null;
}
