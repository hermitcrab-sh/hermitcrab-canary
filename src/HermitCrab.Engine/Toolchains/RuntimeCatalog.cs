using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Toolchains;

/// <summary>A command whose output lists the versions one installer put on the machine: each line <see cref="Pattern"/>
/// matches is one, its first group the version.</summary>
/// <param name="Command">The executable and its arguments, with <see cref="RuntimeCatalog.Expand"/>'s placeholders.</param>
/// <param name="Pattern">A regular expression over one line of its output.</param>
public sealed record InstallProbe(IReadOnlyList<string> Command, string Pattern)
{
    /// <summary>Where else its executable may be, tried in turn when the first can't start (a folder an installer has put
    /// on the machine PATH, which this process's PATH may predate).</summary>
    public IReadOnlyList<string> Alternatives { get; set; } = [];
}

/// <summary>An MSI an installer's script installs its tool from, once, as an administrator.</summary>
/// <param name="Url">Where it's downloaded from.</param>
/// <param name="Sha256">Its SHA-256, upper-case hex, which the download must match before <c>msiexec</c> runs it.</param>
public sealed record InstallMsi(string Url, string Sha256)
{
    /// <summary>The file's own name, the last part of <see cref="Url"/>.</summary>
    public string File => Url[(Url.LastIndexOf('/') + 1)..];

    /// <summary>What an administrator runs in PowerShell to install it by hand, a command a line: download it into
    /// <c>%TEMP%</c>, check its SHA-256, and run <c>msiexec</c> quietly, logging beside it, stopping when it fails.</summary>
    public IReadOnlyList<string> AdminCommands =>
    [
        $"$msi = \"$env:TEMP\\{File}\"",
        $"Invoke-WebRequest -UseBasicParsing -Uri {Url} -OutFile $msi",
        $"if ((Get-FileHash -Algorithm SHA256 $msi).Hash -ne '{Sha256}') {{ throw \"$msi isn't the MSI HermitCrab expects\" }}",
        "$installed = Start-Process msiexec.exe -Wait -PassThru -ArgumentList \"/i `\"$msi`\" /qn /l*v `\"$msi.log`\"\"",
        "if ($installed.ExitCode -notin 0, 3010) { throw \"msiexec exited $($installed.ExitCode); its log is $msi.log\" }",
    ];
}

/// <summary>One way a runtime gets onto a machine: a choice the spec can make (<see cref="Via"/>), or an install no
/// choice makes but that's worth finding (Microsoft's <c>.pkg</c> for .NET on a Mac).</summary>
public sealed record RuntimeInstall
{
    /// <summary><c>mise</c>, <c>fnm</c> or <c>official</c>; null for an install that's only ever found.</summary>
    public string? Via { get; set; }

    /// <summary><c>macos</c>, <c>windows</c>, <c>linux</c>.</summary>
    public IReadOnlyList<string> Os { get; set; } = [];

    /// <summary>Which of a choice's installers this is, when it has more than one on an OS (.NET's official is
    /// Microsoft's <c>.pkg</c>, <c>system</c>, or its per-user script, <c>user</c>): the spec's <c>installer:</c>.</summary>
    public string? Variant { get; set; }

    /// <summary>The one an item gets on these OSes when its spec names no <c>installer:</c>.</summary>
    public bool Default { get; set; }

    /// <summary>Who put it there, as a person would say it: "Microsoft's dotnet-install script".</summary>
    public string Owner { get; set; } = "";

    /// <summary>What it does, in a sentence.</summary>
    public string? Description { get; set; }

    /// <summary>The OSes this is the one HermitCrab recommends on, for the runtime: first in the picker, and chosen
    /// until the user picks another.</summary>
    public IReadOnlyList<string> RecommendedOn { get; set; } = [];

    /// <summary>The picker's one line on why to choose it, or not.</summary>
    public string? Why { get; set; }

    /// <summary>How it compares with the runtime's other installers, the same facts for each.</summary>
    public InstallFacts? Facts { get; set; }

    /// <summary>Via mise: the tool's name under mise's <c>[tools]</c>.</summary>
    public string? Mise { get; set; }

    /// <summary>The WinGet package, <c>{version}</c> filled in: the choice is a resource in the WinGet configuration.</summary>
    public string? Winget { get; set; }

    /// <summary>WinGet packages for versions <see cref="Winget"/>'s pattern doesn't name (<c>lts</c> is <c>OpenJS.NodeJS.LTS</c>).</summary>
    public IReadOnlyDictionary<string, string> WingetIds { get; set; } = new Dictionary<string, string>();

    /// <summary>The versions this installer can be given, when it's fewer than the runtime's (WinGet has a package for
    /// some Node majors only); empty means any.</summary>
    public IReadOnlyList<string> Versions { get; set; } = [];

    /// <summary>The installers that put their copy in this one's place (mise's Rust is rustup's <c>~/.cargo</c>): when
    /// one of them is the choice, this isn't another install.</summary>
    public IReadOnlyList<string> SharedWith { get; set; } = [];

    /// <summary>The chezmoi script that installs it (a key of <see cref="RuntimeFile.Scripts"/>).</summary>
    public string? Script { get; set; }

    /// <summary>The tool the installer runs, a key of <see cref="RuntimeFile.Tools"/>: adding the toolchain puts it in the
    /// package file when it isn't there.</summary>
    public string? NeedsTool { get; set; }

    /// <summary>The installer needs an administrator password, which a fix from HermitCrab can't type.</summary>
    public bool Sudo { get; set; }

    /// <summary>What the user's shell profile needs for the runtime to be found, when anything.</summary>
    public string? Shell { get; set; }

    /// <summary>The start of the pkgutil receipts its installer leaves (<c>com.microsoft.dotnet</c>): a copy in its place
    /// with none is some other installer's, and is named as that.</summary>
    public string? Receipt { get; set; }

    /// <summary>How to tell it's there, and at which versions.</summary>
    public InstallProbe? Probe { get; set; }

    /// <summary>Where its files are: a directory ends in a separator and is a prefix, as is a name ending in <c>*</c>
    /// (<c>Python3*</c> for <c>Python313\</c>); anything else is one file.</summary>
    public IReadOnlyList<string> Paths { get; set; } = [];

    /// <summary>How to take it off the machine, with <c>{version}</c>.</summary>
    public string? Remove { get; set; }

    public bool RunsOn(TargetOs os) => Os.Contains(RuntimeCatalog.OsName(os), StringComparer.Ordinal);

    public bool IsRecommendedOn(TargetOs os) => RecommendedOn.Contains(RuntimeCatalog.OsName(os), StringComparer.Ordinal);

    /// <summary>The WinGet package for <paramref name="version"/>, or null when this isn't a WinGet install.</summary>
    public string? WingetFor(string? version) =>
        version is not null && WingetIds.TryGetValue(version, out var id) ? id
        : Winget?.Replace("{version}", version ?? "", StringComparison.Ordinal);

    /// <summary>Whether it can be given <paramref name="version"/>.</summary>
    public bool Takes(string version) => Versions.Count == 0 || Versions.Contains(version, StringComparer.Ordinal);
}

/// <summary>The facts the picker shows for one installer, a short phrase each, so the choices can be compared.</summary>
public sealed record InstallFacts
{
    /// <summary>Where the runtime goes, and whether it's per user or for everyone.</summary>
    public string Where { get; set; } = "";

    /// <summary>How versions are switched: per project, one global, or one version only.</summary>
    public string Versions { get; set; } = "";

    /// <summary>How a newer version gets there.</summary>
    public string Updates { get; set; } = "";

    /// <summary>Whether it needs an administrator password.</summary>
    public string Admin { get; set; } = "";

    /// <summary>How well IDEs and the runtime's own tools find it.</summary>
    public string Tools { get; set; } = "";

    /// <summary>What the shell profile needs.</summary>
    public string Shell { get; set; } = "";
}

/// <summary>A tool that installs many runtimes (Homebrew, mise, fnm): where its copies live and how one goes.</summary>
/// <param name="Name">How a person names it.</param>
/// <param name="Paths">Where its copies live, as <see cref="RuntimeInstall.Paths"/>.</param>
/// <param name="Remove">With <c>{name}</c> (Homebrew's formula), <c>{tool}</c> (mise's) and <c>{version}</c>.</param>
public sealed record InstallTool(string Name, IReadOnlyList<string> Paths, string Remove)
{
    /// <summary>Its own Homebrew formula, when a toolchain needs it installed (fnm, mise).</summary>
    public string? Brew { get; set; }

    /// <summary>Its own WinGet package, likewise.</summary>
    public string? Winget { get; set; }

    /// <summary>Its own install script installs <see cref="Winget"/> with a plain <c>winget install</c>, so it isn't put
    /// in the WinGet configuration. mise: its package depends on the Visual C++ redistributable, and inside <c>winget
    /// configure</c> that failed on two fresh Windows Server 2025 VMs with 0x8A150110, "Failed to install package
    /// dependencies", while a plain <c>winget install</c> worked.</summary>
    public bool WingetByScript { get; set; }
}

/// <summary>A chezmoi script that installs a runtime for every toolchain the spec gives its installer on this machine.
/// Its lines are templates over <c>{version}</c> and <c>{channel}</c> (see <see cref="ToolchainScripts"/>).</summary>
public sealed record InstallScript
{
    /// <summary>The command the lines run, looked for on <see cref="SearchPath"/> when it isn't on PATH.</summary>
    public string? Needs { get; set; }

    public IReadOnlyList<string> SearchPath { get; set; } = [];

    public IReadOnlyList<string> SearchPathWindows { get; set; } = [];

    /// <summary>The <c>sh</c> lines, run for each version; none means there's no script for macOS and Linux.</summary>
    public IReadOnlyList<string> Sh { get; set; } = [];

    /// <summary>The MSI that installs <see cref="Needs"/> when it isn't there: as an administrator, through UAC from a
    /// terminal at the desktop, or else not at all, saying what an administrator runs.</summary>
    public InstallMsi? Msi { get; set; }

    /// <summary>The PowerShell lines, run for each version; none means there's no script for Windows.</summary>
    public IReadOnlyList<string> Ps1 { get; set; } = [];

    /// <summary>PowerShell statements form a single block that handles its own exit codes, instead of one native command per line.</summary>
    public bool Ps1Block { get; set; }

    /// <summary>Lines run once, after every version is in, for the one that's the machine's default (fnm's): the
    /// toolchain marked <c>default: true</c>, or the only one there is.</summary>
    public IReadOnlyList<string> ShDefault { get; set; } = [];

    public IReadOnlyList<string> Ps1Default { get; set; } = [];
}

/// <summary>A dev runtime, and every way it can be installed.</summary>
public sealed record Runtime
{
    /// <summary>The spec's <c>runtime:</c> (<c>node</c>).</summary>
    public string Id { get; set; } = "";

    /// <summary>How a person names it: "Node.js".</summary>
    public string Name { get; set; } = "";

    /// <summary>Its official download page: where a person goes to get it by hand.</summary>
    public string? Page { get; set; }

    /// <summary>The command looked up on PATH (<c>which -a</c>, <c>where.exe</c>).</summary>
    public string Command { get; set; } = "";

    public string? CommandWindows { get; set; }

    /// <summary>The versions the picker offers, newest first; the first is its default.</summary>
    public IReadOnlyList<string> Versions { get; set; } = [];

    /// <summary>How many of a version's dot-separated numbers make its major, for the id the picker suggests: 1 for
    /// .NET's 10 and Node's 22, 2 for Python's 3.13.</summary>
    public int IdParts { get; set; } = 1;

    /// <summary>Homebrew formulae that install it; <c>*</c> matches any text (<c>node@*</c>).</summary>
    public IReadOnlyList<string> Brew { get; set; } = [];

    public IReadOnlyList<string> Casks { get; set; } = [];

    /// <summary>Copies on PATH that aren't an install: a stub the OS ships (<c>/usr/bin/python3</c>).</summary>
    public IReadOnlyList<string> IgnorePaths { get; set; } = [];

    public IReadOnlyList<RuntimeInstall> Installs { get; set; } = [];

    /// <summary>What <paramref name="via"/> means on <paramref name="os"/>: the <paramref name="variant"/> named, or
    /// with none the OS's default (the only one, mostly). Null when it isn't offered there.</summary>
    public RuntimeInstall? Installer(ToolchainInstaller via, TargetOs os, string? variant = null)
    {
        var here = Installs.Where(i => i.Via == RuntimeCatalog.ViaName(via) && i.RunsOn(os)).ToList();
        return variant is not null
            ? here.FirstOrDefault(i => string.Equals(i.Variant, variant, StringComparison.Ordinal))
            : here.FirstOrDefault(i => i.Default) ?? here.FirstOrDefault();
    }

    /// <summary>What <paramref name="item"/>'s choice means on <paramref name="os"/>.</summary>
    public RuntimeInstall? Installer(SpecItem item, TargetOs os) =>
        item.Via is { } via ? Installer(via, os, item.Installer) : null;

    /// <summary>Whether <paramref name="via"/> installs it on any OS at all.</summary>
    public bool Offers(ToolchainInstaller via) => Installs.Any(i => i.Via == RuntimeCatalog.ViaName(via));

    /// <summary>The <c>installer:</c> names <paramref name="via"/> has on any OS; none when there's nothing to choose.</summary>
    public IReadOnlyList<string> Variants(ToolchainInstaller via) =>
        [.. Installs.Where(i => i.Via == RuntimeCatalog.ViaName(via) && i.Variant is not null).Select(i => i.Variant!).Distinct(StringComparer.Ordinal)];

    /// <summary>The installers offered on <paramref name="os"/>, in <see cref="ToolchainInstaller"/> order.</summary>
    public IReadOnlyList<ToolchainInstaller> Offered(TargetOs os) => [.. Enum.GetValues<ToolchainInstaller>().Where(v => Installer(v, os) is not null)];

    /// <summary>Every choice on <paramref name="os"/>, the picker's list: the recommended one first, then the rest of
    /// its installer's, then the others by installer, each installer's OS default before its other variants.</summary>
    public IReadOnlyList<RuntimeInstall> Choices(TargetOs os)
    {
        var recommended = Recommended(os);
        return [.. Offered(os)
            .OrderBy(via => recommended?.Via == RuntimeCatalog.ViaName(via) ? 0 : 1)
            .SelectMany(via => Installs
                .Where(i => i.Via == RuntimeCatalog.ViaName(via) && i.RunsOn(os))
                .OrderBy(i => ReferenceEquals(i, recommended) ? 0 : ReferenceEquals(i, Installer(via, os)) ? 1 : 2))];
    }

    /// <summary>The choice HermitCrab recommends on <paramref name="os"/>, when the catalog names one.</summary>
    public RuntimeInstall? Recommended(TargetOs os) => Installs.FirstOrDefault(i => i.Via is not null && i.RunsOn(os) && i.IsRecommendedOn(os));

    /// <summary>The id the picker suggests for a toolchain at <paramref name="version"/>: the runtime's id with the
    /// version's major (<c>dotnet-10</c> for 10.0.100, <c>python-3.13</c> for 3.13.1), or the bare id when no version
    /// is pinned (<c>latest</c>, <c>lts</c>, <c>stable</c>).</summary>
    public string SuggestedId(string? version)
    {
        var trimmed = version?.Trim() ?? "";
        if (trimmed.Length == 0 || !char.IsAsciiDigit(trimmed[0]))
        {
            return Id;
        }

        var parts = trimmed.Split('.');
        return $"{Id}-{string.Join('.', parts.Take(Math.Max(1, IdParts)))}";
    }

    /// <summary>The OSes <paramref name="via"/> (that <paramref name="variant"/> of it) is offered on.</summary>
    public IReadOnlyList<TargetOs> OsesFor(ToolchainInstaller via, string? variant = null) =>
        [.. Enum.GetValues<TargetOs>().Where(os => Installer(via, os, variant) is not null)];

    /// <summary>mise's name for it.</summary>
    public string? MiseTool => Installs.FirstOrDefault(i => i.Mise is not null)?.Mise;

    public string CommandOn(TargetOs os) => os == TargetOs.Windows ? CommandWindows ?? Command : Command;
}

/// <summary>The catalog file: <c>Toolchains/runtimes.json</c>. Its records have setters rather than <c>init</c>: the
/// source-generated reader sets every <c>init</c> property, so one the file leaves out would lose its default.</summary>
public sealed record RuntimeFile
{
    public IReadOnlyList<string> Notes { get; set; } = [];

    public IReadOnlyDictionary<string, InstallTool> Tools { get; set; } = new Dictionary<string, InstallTool>();

    public IReadOnlyDictionary<string, InstallScript> Scripts { get; set; } = new Dictionary<string, InstallScript>();

    public IReadOnlyList<Runtime> Runtimes { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RuntimeFile))]
internal sealed partial class RuntimeJsonContext : JsonSerializerContext;

/// <summary>
/// The runtimes a toolchain can name and who can install each, per OS, shipped with HermitCrab as data
/// (<c>Toolchains/runtimes.json</c>). Adding a runtime that mise or WinGet installs is a new entry there, not code;
/// one installed by a script of its own also gets that script's lines there.
/// </summary>
public static class RuntimeCatalog
{
    private static readonly Lazy<RuntimeFile> File = new(() =>
    {
        using var stream = typeof(RuntimeCatalog).Assembly.GetManifestResourceStream("HermitCrab.Engine.Toolchains.runtimes.json")!;
        return JsonSerializer.Deserialize(stream, RuntimeJsonContext.Default.RuntimeFile)!;
    });

    public static IReadOnlyList<Runtime> All => File.Value.Runtimes;

    public static IReadOnlyDictionary<string, InstallTool> Tools => File.Value.Tools;

    public static IReadOnlyDictionary<string, InstallScript> Scripts => File.Value.Scripts;

    public static Runtime? Find(string? id) => All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));

    /// <summary>The MSI <paramref name="install"/>'s script installs its tool from, when it has one. An administrator
    /// installs it, once: until one has, a session without an elevated token can't put the toolchain right.</summary>
    public static InstallMsi? MsiFor(RuntimeInstall install) =>
        install.Script is { } name && Scripts.TryGetValue(name, out var script) ? script.Msi : null;

    /// <summary>The spec's name for <paramref name="via"/>: <c>mise</c>, <c>fnm</c>, <c>official</c>.</summary>
    public static string ViaName(ToolchainInstaller via) => via.ToString().ToLowerInvariant();

    /// <summary>How a person names <paramref name="via"/>: "fnm", "the official installer".</summary>
    public static string Describe(ToolchainInstaller via) => via == ToolchainInstaller.Official ? "the official installer" : ViaName(via);

    public static string OsName(TargetOs os) => os.ToString().ToLowerInvariant();

    public static string DisplayOs(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macOS",
        TargetOs.Windows => "Windows",
        _ => "Linux",
    };

    /// <summary>Paths and commands in the catalog name places by placeholder: <c>{home}</c>, <c>{localappdata}</c>
    /// (<c>AppData\Local</c> under it), <c>{appdata}</c> (<c>AppData\Roaming</c>) and <c>{programfiles}</c>.</summary>
    public static string Expand(string text, TargetInfo target) => text
        .Replace("{home}", target.HomeDirectory, StringComparison.Ordinal)
        .Replace("{localappdata}", target.HomeDirectory + "\\AppData\\Local", StringComparison.Ordinal)
        .Replace("{appdata}", target.HomeDirectory + "\\AppData\\Roaming", StringComparison.Ordinal)
        .Replace("{programfiles}", "C:\\Program Files", StringComparison.Ordinal);
}
