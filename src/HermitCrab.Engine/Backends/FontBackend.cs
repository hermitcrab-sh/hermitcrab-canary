using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks <c>font</c> items: each file the repo's <c>fonts/</c> has for one against the file of that name in this user's
/// fonts folder, by its contents. On Windows the file has to be registered too, or no app sees it; one PowerShell run
/// reads the registry for them all. A font installed for every user, or by another name, doesn't count: the script
/// installs the repo's own.
/// </summary>
public sealed class FontBackend : IBackend
{
    /// <summary>A registry read; one that takes longer than this is hung.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    private const string LocalAppData = "LOCALAPPDATA=";

    public string Name => "fonts";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Font;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var folder = BackendResults.Combine(context.Target.HomeDirectory, RepoFonts.MacFolder, context.Target);
        HashSet<string>? registered = null;
        if (context.Target.Os == TargetOs.Windows)
        {
            var run = await ShellCommand.RunAsync(context, RegistryScript, CheckTimeout, ct).ConfigureAwait(false);
            if (!run.Ok)
            {
                return BackendResults.AllFailed(items, $"Couldn't read which fonts Windows has: {BackendResults.Why(run, "PowerShell")}", run.Stdout + run.Stderr);
            }

            (var localAppData, registered) = Parse(run.Stdout);
            if (localAppData is null)
            {
                return BackendResults.AllFailed(items, "Windows' answer didn't say where this user's fonts are.", run.Stdout);
            }

            folder = BackendResults.Combine(localAppData, RepoFonts.WindowsFolder, context.Target);
        }

        var results = new List<ItemResult>(items.Count);
        foreach (var item in items)
        {
            try
            {
                results.Add(await CheckAsync(item, folder, registered, context, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new ItemResult(item, ItemState.CheckFailed, $"Couldn't compare it with what's installed: {ex.Message}"));
            }
        }

        return results;
    }

    private static async Task<ItemResult> CheckAsync(
        CatalogItem item, string folder, HashSet<string>? registered, CheckContext context, CancellationToken ct)
    {
        if (item.Native is not { Files: { Count: > 0 } files })
        {
            return new ItemResult(item, ItemState.Missing, $"There's no {item.Item.Path} with a font in it in the repo.");
        }

        var detail = new StringBuilder($"Installed in {folder}:");
        var (missing, different, unregistered) = (0, 0, 0);
        foreach (var file in files)
        {
            var name = RepoFonts.FileName(file);
            var installed = BackendResults.Combine(folder, name, context.Target);
            var hash = await context.Transport.HashFileAsync(installed, ct).ConfigureAwait(false);
            string state;
            if (hash is null)
            {
                missing++;
                state = "not installed";
            }
            else if (hash != await context.Transport.HashFileAsync(BackendResults.Combine(context.SourceDirectory, file, context.Target), ct).ConfigureAwait(false))
            {
                different++;
                state = "not the repo's version";
            }
            else if (registered?.Contains(installed) == false)
            {
                unregistered++;
                state = "there, but not registered with Windows";
            }
            else
            {
                state = "ok";
            }

            detail.Append($"\n  {name}: {state}");
        }

        string Files(int count) => files.Count == 1 ? "It" : count == files.Count ? $"All {count} files" : $"{count} of its {files.Count} files";
        string Verb(int count, string one, string many) => count == 1 ? one : many;
        var problems = new List<string>();
        if (missing > 0)
        {
            problems.Add(missing == files.Count && missing > 1
                ? $"None of its {missing} files are installed."
                : $"{Files(missing)} {Verb(missing, "isn't", "aren't")} installed.");
        }

        if (different > 0)
        {
            problems.Add($"{Files(different)} {Verb(different, "differs", "differ")} from the repo's.");
        }

        if (unregistered > 0)
        {
            problems.Add($"{Files(unregistered)} {Verb(unregistered, "isn't", "aren't")} registered with Windows, so no app sees {Verb(unregistered, "it", "them")}.");
        }

        return new ItemResult(item,
            problems.Count == 0 ? ItemState.Ok : missing == files.Count ? ItemState.Missing : ItemState.Drifted,
            problems.Count == 0 ? files.Count == 1 ? "Installed for this user." : $"{files.Count} files, installed for this user." : string.Join(" ", problems))
        {
            Detail = detail.ToString(),
        };
    }

    // Each registered path as base64, since redirected PowerShell writes text in the console's own code page.
    private static string RegistryScript =>
        "function Out([string]$text) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text)) }; "
        + $"'{LocalAppData}' + (Out $env:LOCALAPPDATA); "
        + $"$k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('{RepoFonts.RegistryKey}'); "
        + "if ($k) { foreach ($n in $k.GetValueNames()) { Out ([string]$k.GetValue($n)) } }";

    internal static (string? LocalAppData, HashSet<string> Registered) Parse(string output)
    {
        string? localAppData = null;
        var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var isFolder = line.StartsWith(LocalAppData, StringComparison.Ordinal);
            string text;
            try
            {
                text = Encoding.UTF8.GetString(Convert.FromBase64String(isFolder ? line[LocalAppData.Length..] : line));
            }
            catch (FormatException)
            {
                continue;   // something a profile or a policy printed
            }

            if (!isFolder)
            {
                registered.Add(text);
            }
            else if (text.Length > 0)
            {
                localAppData = text;
            }
        }

        return (localAppData, registered);
    }
}
