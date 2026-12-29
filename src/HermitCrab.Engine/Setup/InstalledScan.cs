using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>One package a package manager says is installed here, in the form its file would list it.</summary>
/// <param name="Ref">What adding it writes: the kind and the name its file uses (a tap's formula in full).</param>
public sealed record InstalledPackage(PackageRef Ref)
{
    public string Id => Ref.Id;

    /// <summary>The version installed, as the tool printed it, made printable; null when it didn't say.</summary>
    public string? Version { get; init; }

    /// <summary>Its homepage, only from what the tool printed about it here (Homebrew's local copy of its index); never
    /// looked up.</summary>
    public string? Homepage { get; init; }

    /// <summary>A cask's own name for itself (<c>Claude Code</c>); null for the rest.</summary>
    public string? Name { get; init; }

    /// <summary>Other names a repo file may list it by: a formula's short name, aliases and old names, a cask's old tokens.</summary>
    public IReadOnlyList<string> OtherIds { get; init; } = [];
}

/// <summary>What one package manager said is installed.</summary>
/// <param name="Tool">How the screen names it: Homebrew, WinGet, mise.</param>
/// <param name="Packages">What it listed; empty when it failed.</param>
/// <param name="Problem">Why it couldn't say, in a line; null when it answered.</param>
public sealed record InstalledToolScan(string Tool, IReadOnlyList<InstalledPackage> Packages, string? Problem = null);

/// <summary>What the package managers on this machine said is installed. A tool that isn't here isn't in
/// <see cref="Tools"/> at all.</summary>
public sealed record InstalledScanResult(IReadOnlyList<InstalledToolScan> Tools)
{
    /// <summary>On Windows, how many programs <c>winget export</c> said no source has, so WinGet can't install them
    /// again; null where that isn't known.</summary>
    public int? NotReinstallable { get; init; }
}

/// <summary>
/// Asks this machine's package managers what's installed, without changing anything: Homebrew's formulae installed on
/// request and its casks (<c>brew info --json=v2 --installed</c>, which reads Homebrew's local files only), what
/// <c>winget export</c> can name (what WinGet can install again), and mise's global tools (<c>mise ls --global</c>).
/// Each tool answers on its own: one that fails is a <see cref="InstalledToolScan.Problem"/> beside the others'
/// packages. Nothing is downloaded; Homebrew's auto-update is off for every call. <see cref="RepoSetup.ScanAsync"/>,
/// which drafts a repo, runs Homebrew and WinGet through the same helpers.
/// </summary>
public static class InstalledScan
{
    public const string Homebrew = "Homebrew";
    public const string WinGet = "WinGet";
    public const string Mise = "mise";

    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    internal static readonly Dictionary<string, string> QuietBrew = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1",   // a scan must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    /// <summary>Left out of the environment of a Homebrew call that only reads. Under tmux, when the clipboard doesn't
    /// work (tmux over SSH), <c>brew services</c> refuses to run, and <c>brew bundle dump</c> and <c>brew bundle
    /// check</c> ask it which services are started. <c>bin/brew</c> copies TMUX into HOMEBREW_TMUX, which is what it
    /// checks. Only for calls that list or check: one that installs, starts or stops anything keeps the refusal.</summary>
    internal static readonly string[] NotUnderTmux = ["TMUX", "HOMEBREW_TMUX"];

    private static readonly Dictionary<string, string> QuietMise = new() { ["NO_COLOR"] = "1" };

    // winget export prints this for each installed program no source has, and leaves it out of the file.
    private const string NoSource = "Installed package is not available from any source";

    /// <summary>Every package manager here that Settings hasn't turned off: Homebrew off Windows, WinGet on it, mise on
    /// both, asked at the same time.</summary>
    public static async Task<InstalledScanResult> ScanAsync(CheckContext context, CancellationToken ct = default)
    {
        var target = context.Target;
        var off = context.DisabledBackends;
        var brew = target.Os != TargetOs.Windows && !off.Contains("brew") ? BrewAsync(context.Transport, ct) : Task.FromResult<InstalledToolScan?>(null);
        var winget = target.Os == TargetOs.Windows && !off.Contains("winget")
            ? WingetAsync(context.Transport, target, ct)
            : Task.FromResult<(InstalledToolScan?, int?)>((null, null));
        var mise = !off.Contains("mise") ? MiseAsync(context.Transport, target, ct) : Task.FromResult<InstalledToolScan?>(null);

        var (wingetScan, notReinstallable) = await winget.ConfigureAwait(false);
        IReadOnlyList<InstalledToolScan?> tools = [await brew.ConfigureAwait(false), wingetScan, await mise.ConfigureAwait(false)];
        return new InstalledScanResult([.. tools.OfType<InstalledToolScan>()]) { NotReinstallable = notReinstallable };
    }

    /// <summary>Homebrew's formulae installed on request and its casks; null when Homebrew isn't here.</summary>
    internal static async Task<InstalledToolScan?> BrewAsync(ITransport transport, CancellationToken ct)
    {
        var run = await ToolLocator.RunAsync(transport, ToolLocator.Brew,
            exe => new CommandRequest(exe, ["info", "--json=v2", "--installed"])
            {
                Environment = QuietBrew,
                RemovedEnvironment = NotUnderTmux,
                Timeout = Timeout,
            }, ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            return null;
        }

        if (!run.Ok)
        {
            return new InstalledToolScan(Homebrew, [], $"Homebrew couldn't list what's installed: {BrewErrorLine(run)}");
        }

        return ParseBrewInfo(run.Stdout) is { } packages
            ? new InstalledToolScan(Homebrew, packages)
            : new InstalledToolScan(Homebrew, [], "Homebrew's list of what's installed wasn't the JSON HermitCrab reads.");
    }

    /// <summary>What WinGet can install again, and how many installed programs it can't; null when WinGet isn't here.</summary>
    internal static async Task<(InstalledToolScan? Scan, int? NotReinstallable)> WingetAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        if (await ExportWingetAsync(transport, target, includeVersions: true, ct).ConfigureAwait(false) is not { } exported)
        {
            return (null, null);
        }

        if (exported.Json is null)
        {
            return (new InstalledToolScan(WinGet, [], $"winget export didn't write its list: {exported.Problem}"), null);
        }

        return ParseWingetExport(exported.Json) is { } packages
            ? (new InstalledToolScan(WinGet, packages), CountNotReinstallable(exported.Output))
            : (new InstalledToolScan(WinGet, [], "winget export's list wasn't the JSON HermitCrab reads."), null);
    }

    /// <summary>mise's global tools; null when mise isn't here.</summary>
    internal static async Task<InstalledToolScan?> MiseAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var run = await ToolLocator.RunAsync(transport, ToolLocator.Mise(target),
            exe => new CommandRequest(exe, ["ls", "--global", "--json"]) { Environment = QuietMise, Timeout = Timeout }, ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            return null;
        }

        var listed = MiseList.Parse(run);
        return listed.Failure is { } failure
            ? new InstalledToolScan(Mise, [], $"mise couldn't list its tools: {failure}")
            : new InstalledToolScan(Mise, MiseTools(listed));
    }

    /// <summary>The formulae installed on request (a dependency nobody asked for isn't one) and every cask, from
    /// <c>brew info --json=v2 --installed</c>; null when the text isn't that.</summary>
    public static IReadOnlyList<InstalledPackage>? ParseBrewInfo(string json)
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

            var packages = new List<InstalledPackage>();
            foreach (var formula in formulae.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object))
            {
                if (!formula.TryGetProperty("installed", out var kegs) || kegs.ValueKind != JsonValueKind.Array
                    || !kegs.EnumerateArray().Any(k => k.ValueKind == JsonValueKind.Object && True(k, "installed_on_request"))
                    || Text(formula, "name") is not { } name)
                {
                    continue;
                }

                // A tap's formula is written in full in a Brewfile (depot/tap/depot); Homebrew's own by its short name.
                var full = Text(formula, "full_name") ?? name;
                var version = Text(formula, "linked_keg")
                    ?? kegs.EnumerateArray().Select(k => k.ValueKind == JsonValueKind.Object ? Text(k, "version") : null).LastOrDefault(v => v is not null);
                packages.Add(new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, full))
                {
                    Version = version,
                    Homepage = PackagePages.Web(Text(formula, "homepage")),
                    OtherIds = [.. new[] { name }.Concat(Texts(formula, "aliases")).Concat(Texts(formula, "oldnames")).Where(n => n != full).Distinct(StringComparer.OrdinalIgnoreCase)],
                });
            }

            foreach (var cask in casks.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
            {
                if (Text(cask, "token") is not { } token)
                {
                    continue;
                }

                var full = Text(cask, "full_token") ?? token;
                var id = full.StartsWith("homebrew/cask/", StringComparison.OrdinalIgnoreCase) ? token : full;
                packages.Add(new InstalledPackage(new PackageRef(PackageSourceKind.BrewCask, id))
                {
                    Version = Text(cask, "installed"),
                    Homepage = PackagePages.Web(Text(cask, "homepage")),
                    Name = Texts(cask, "name").FirstOrDefault(),
                    OtherIds = [.. new[] { token, full }.Concat(Texts(cask, "old_tokens")).Where(n => n != id).Distinct(StringComparer.OrdinalIgnoreCase)],
                });
            }

            return packages;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The packages in the JSON <c>winget export --include-versions</c> writes, each with its source
    /// (<c>winget</c>, <c>msstore</c>) and version; null when the text isn't that.</summary>
    public static IReadOnlyList<InstalledPackage>? ParseWingetExport(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var packages = new List<InstalledPackage>();
            foreach (var source in sources.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object))
            {
                var channel = source.TryGetProperty("SourceDetails", out var details) && details.ValueKind == JsonValueKind.Object
                    ? Text(details, "Name") ?? "winget"
                    : "winget";
                if (!source.TryGetProperty("Packages", out var listed) || listed.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var package in listed.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
                {
                    if (Text(package, "PackageIdentifier") is { } id)
                    {
                        packages.Add(new InstalledPackage(new PackageRef(PackageSourceKind.Winget, id) { Channel = channel })
                        {
                            Version = Text(package, "Version"),
                        });
                    }
                }
            }

            return packages;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>How many programs <c>winget export</c> said no source has, from what it printed.</summary>
    public static int CountNotReinstallable(string output) =>
        output.Split('\n').Count(l => l.TrimStart().StartsWith(NoSource, StringComparison.OrdinalIgnoreCase));

    // Each global tool once, at the first version mise has installed (or, with none installed, the first it lists).
    private static IReadOnlyList<InstalledPackage> MiseTools(MiseList listed) =>
        [.. listed.Tools
            .Where(t => t.Value.Count > 0)
            .OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
            .Select(t => new InstalledPackage(new PackageRef(PackageSourceKind.Mise, Printable(t.Key)))
            {
                Version = Printable((t.Value.FirstOrDefault(v => v.Installed) ?? t.Value[0]).Version),
            })];

    /// <summary>Run <c>winget export</c> into a temporary file, read it back and delete it. Null when winget isn't here;
    /// a null Json, with the problem, when it wrote nothing; Output is what it printed. winget exits non-zero when some
    /// packages have no source, and still writes the rest, so its exit code decides nothing.</summary>
    internal static async Task<(string? Json, string Output, string? Problem)?> ExportWingetAsync(
        ITransport transport, TargetInfo target, bool includeVersions, CancellationToken ct)
    {
        var file = BackendResults.Combine(target.TempDirectory, $"hermitcrab-export-{Guid.NewGuid():N}.json", target);
        try
        {
            var export = await transport.RunAsync(new CommandRequest("winget",
                ["export", "-o", file, .. includeVersions ? ["--include-versions"] : Array.Empty<string>(), "--accept-source-agreements", "--disable-interactivity"])
            {
                Timeout = Timeout,
            }, ct).ConfigureAwait(false);
            if (export.Failure == CliFailure.NotStarted)
            {
                return null;
            }

            var json = await transport.ReadFileAsync(file, ct).ConfigureAwait(false);
            return (json, export.Stdout + "\n" + export.Stderr, json is null ? BackendResults.FirstLine(export.Message("it failed.")) : null);
        }
        finally
        {
            await transport.DeleteFileAsync(file, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // Homebrew prints progress and warnings before the line that matters. When a brew it ran fails, its own error says
    // only "Failure while executing; `brew …` exited with 1. Here's the output:", and the reason is that brew's Error
    // line, after it or (when only its stdout was kept) before it.
    internal static string BrewErrorLine(CliResult run)
    {
        var errors = run.Stderr.Split('\n')
            .Where(l => l.StartsWith("Error:", StringComparison.Ordinal))
            .Select(l => l["Error:".Length..].Trim())
            .ToList();
        return errors.LastOrDefault(e => !e.EndsWith("Here's the output:", StringComparison.Ordinal))
            ?? errors.LastOrDefault()
            ?? BackendResults.FirstLine(run.Message("it failed."));
    }

    private static string Printable(string text) => ToolText.Printable(text).Replace('\n', ' ').Trim();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text
            && Printable(text) is { Length: > 0 } clean
            ? clean
            : null;

    private static IEnumerable<string> Texts(JsonElement element, string name) =>
        element.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => Printable(v.GetString() ?? "")).Where(v => v.Length > 0).ToList()
            : [];

    private static bool True(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
