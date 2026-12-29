using System.Text.Encodings.Web;
using System.Text.Json;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

/// <summary><c>hermitcrab status</c>: every item and its state, grouped with what needs fixing first.</summary>
internal static class StatusCommand
{
    public static async Task<int> RunAsync(ITransport transport, Options options)
    {
        if (options.Error is { } error || options.Ids.Count > 0 || options.All || options.DryRun || options.Yes)
        {
            Console.Error.WriteLine(options.Error ?? "status takes only --source and --json [--verbose].");
            return 2;
        }

        if (options.Verbose && !options.Json)
        {
            Console.Error.WriteLine("status --verbose requires --json.");
            return 2;
        }

        var workspace = await LoadAsync(transport, options.Source, quiet: options.Json);
        if (workspace is null)
        {
            return 2;
        }

        var results = await Checker.Default().CheckAllAsync(workspace.Items, workspace.Context);
        await workspace.RecordAsync(results, DateTimeOffset.UtcNow);

        if (options.Json)
        {
            await WriteJsonAsync(workspace, results, options.Verbose);
        }
        else
        {
            WriteText(workspace, results);
        }

        return results.Any(r => r.State.IsProblem()) ? 1 : 0;
    }

    /// <summary>Load the workspace, printing its diagnostics to stderr. Null when it can't be loaded. With
    /// <paramref name="quiet"/>, only errors are printed: JSON output carries the warnings itself.</summary>
    public static async Task<Workspace?> LoadAsync(ITransport transport, string? source, bool quiet = false)
    {
        var load = await Workspace.LoadAsync(transport, source);
        // On Windows, a window opened before WinGet installed chezmoi has the PATH it had then: read it again, as a new
        // window would, and load again.
        if (load.ChezmoiNotFound && OperatingSystem.IsWindows()
            && await Prerequisites.PathAsync(transport, await transport.DescribeAsync(), Environment.GetEnvironmentVariable("PATH"), CancellationToken.None) is { } path)
        {
            Environment.SetEnvironmentVariable("PATH", path);
            load = await Workspace.LoadAsync(transport, source);
        }

        foreach (var diagnostic in load.Diagnostics)
        {
            if (!quiet || diagnostic.Severity == DiagnosticSeverity.Error)
            {
                Console.Error.WriteLine(diagnostic.Location is null ? diagnostic.ToString() : $"{load.Source}:{diagnostic}");
            }
        }

        return load.Workspace;
    }

    private static void WriteText(Workspace workspace, IReadOnlyList<ItemResult> results)
    {
        var target = workspace.Context.Target;
        var profile = workspace.HasProfiles ? $" · {(workspace.Profile is { } p ? Profiles.Printable(p) : "no")} profile" : "";
        Console.WriteLine($"{target.Hostname} · {target.OsName}{profile} · {workspace.Context.SourceDirectory}");

        var width = Math.Min(40, results.Select(r => r.Id.Length).DefaultIfEmpty(0).Max());
        foreach (var group in results.GroupBy(r => r.State))
        {
            Console.WriteLine();
            Console.WriteLine($"{Title(group.Key)} ({group.Count()})");
            foreach (var result in group)
            {
                Console.WriteLine($"  {result.Id.PadRight(width)}  {result.Summary}{UpdateNote(result.Version)}");
                if (group.Key is not (ItemState.Ok or ItemState.CantCheckHere) && result.Item.Item.Note is { Length: > 0 } note)
                {
                    Console.WriteLine($"  {new string(' ', width)}  note: {note}");
                }
            }
        }

        Console.WriteLine();
        var counts = ItemStates.DisplayOrder
            .Select(state => (state, count: results.Count(r => r.State == state)))
            .Where(c => c.count > 0)
            .Select(c => $"{c.count} {c.state.Label()}");
        Console.WriteLine($"{results.Count} items: {string.Join(", ", counts)}.");

        if (results.Any(r => r.State.IsFixable()))
        {
            Console.WriteLine("Run `hermitcrab fix --all --dry-run` to see what a fix would do.");
        }
    }

    private static async Task WriteJsonAsync(Workspace workspace, IReadOnlyList<ItemResult> results, bool verbose)
    {
        using var stdout = Console.OpenStandardOutput();
        using var json = new Utf8JsonWriter(stdout, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.WriteStartObject();
        json.WriteString("host", workspace.Context.Target.Hostname);
        json.WriteString("source", workspace.Context.SourceDirectory);
        if (workspace.HasProfiles)
        {
            json.WriteString("profile", workspace.Profile);
        }

        json.WriteStartArray("warnings");
        foreach (var warning in workspace.Diagnostics)
        {
            json.WriteStringValue(warning.ToString());
        }

        json.WriteEndArray();
        json.WriteStartArray("items");
        foreach (var result in results)
        {
            json.WriteStartObject();
            json.WriteString("id", result.Id);
            json.WriteString("kind", result.Item.Kind.ToString().ToLowerInvariant());
            json.WriteString("state", result.State.Key());
            json.WriteString("summary", result.Summary);
            if (result.Item.Item.Note is { } note)
            {
                json.WriteString("note", note);
            }

            // The other OS's package for the same app, which has no item of its own.
            if (result.Item.Linked is { Native: { } linked } other)
            {
                json.WriteStartObject("linked");
                json.WriteString("id", other.Id);
                json.WriteString("backend", other.Item.Backend?.ToString().ToLowerInvariant());
                json.WriteString("file", linked.File ?? (other.Item.Backend == PackageBackend.Winget ? Workspace.WingetConfigurationName : Workspace.BrewfileName));
                json.WriteEndObject();
            }

            if (result.Version is { } version)
            {
                json.WriteString("installed", version.Installed);
                if (version.Newest is { } newest)
                {
                    json.WriteString("newest", newest);
                }

                json.WriteBoolean("updateAvailable", version.UpdateAvailable);
                json.WriteBoolean("updatesItself", version.UpdatesItself);
                if (version.Recorded is { } recorded)
                {
                    json.WriteString("recorded", recorded);
                }
            }

            if (verbose)
            {
                await WriteFindingsAsync(json, result, workspace.Context);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
        json.Flush();
        stdout.WriteByte((byte)'\n');
    }

    private static async Task WriteFindingsAsync(Utf8JsonWriter json, ItemResult result, CheckContext context)
    {
        if (result.Detail is { } detail)
        {
            json.WriteString("detail", detail);
        }

        if (result.Item.Kind == ItemKind.Dotfile && result.State.IsFixable()
            && await ChezmoiBackend.DiffAsync(result.Item, context) is { } diff)
        {
            json.WriteString("diff", ToolText.Printable(diff));
        }

        if (result.Version is { } version)
        {
            json.WriteBoolean("pinned", version.Pinned);
            if (version.Index.Length > 0)
            {
                json.WriteString("index", version.Index);
            }

            if (version.IndexUpdatedAt is { } updatedAt)
            {
                json.WriteString("indexUpdatedAt", updatedAt);
            }
        }

        if (result.Toolchain is { } toolchain)
        {
            json.WriteStartObject("toolchain");
            json.WriteString("installer", toolchain.Installer.Key());
            json.WriteStartArray("others");
            foreach (var other in toolchain.Others)
            {
                json.WriteStartObject();
                json.WriteString("owner", other.Owner);
                json.WriteString("what", other.What);
                json.WriteString("remove", other.Remove);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        if (result.NeedsPerson is { } person)
        {
            json.WriteString("needsPerson", person.ToString().ToLowerInvariant());
        }
    }

    private static string UpdateNote(PackageVersion? version) =>
        version is { UpdateAvailable: true } v ? $" {v.Installed}; {v.Newest} available{(v.Pinned ? ", but it's pinned." : ".")}" : "";

    private static string Title(ItemState state)
    {
        var label = state.Label();
        return char.ToUpperInvariant(label[0]) + label[1..];
    }
}
