using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>One command an uninstall (or a setting's undo) runs: a program and its arguments, never a shell line.</summary>
public sealed record UninstallCommand(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>The command line as a person would type it, an argument quoted only where a shell would need it.</summary>
    [JsonIgnore]
    public string Display => string.Join(' ', new[] { Program }.Concat(Arguments).Select(Quote));

    private static string Quote(string word) =>
        word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || "@%+=:,./_-".Contains(c))
            ? word
            : $"'{word.Replace("'", "'\\''", StringComparison.Ordinal)}'";
}

/// <summary>What uninstalling one item would do, for a person to read before saying yes.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="What">What it removes, in one short line: "Homebrew formula ripgrep 14.1.1".</param>
/// <param name="Commands">What runs, in order. Empty when there's no single safe command: then <paramref name="ManualSteps"/>
/// says what a person does themselves.</param>
/// <param name="Notes">More to know, in plain words: that the spec still lists it, so the next apply puts it back.</param>
/// <param name="ManualSteps">The steps a person takes by hand, when nothing is run.</param>
/// <param name="Link">Where the installer's owner documents removing it.</param>
public sealed record UninstallPlan(
    string ItemId, string What, IReadOnlyList<UninstallCommand> Commands, IReadOnlyList<string> Notes, string? ManualSteps = null, string? Link = null)
{
    /// <summary>There's something to run; otherwise the plan is only <see cref="ManualSteps"/>.</summary>
    [JsonIgnore]
    public bool CanRun => Commands.Count > 0;

    /// <summary>The spec has the item, so the next apply would install it again; false for a package the Status view
    /// lists as not in the setup (<see cref="Status.NotInSetup.UninstallPlan"/>).</summary>
    public bool InSpec { get; init; } = true;
}

/// <summary>How an uninstall went, in plain words.</summary>
public sealed record UninstallOutcome(bool Ok, string Summary);

/// <summary>
/// How a package or toolchain HermitCrab can see installed comes off the machine, as data beside how each backend knows
/// it. Only ever for one item a person picked: nothing here is part of apply, fix, setup or sync, an item leaving the spec
/// never leads here, and there's no verb or flag for it (docs/how-it-works.md, "Nothing is removed automatically").
/// </summary>
public static class Uninstalls
{
    private const string DotnetMacDoc = "https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions?pivots=os-macos";
    private const string DotnetLinuxDoc = "https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions?pivots=os-linux";

    /// <summary>The plan for uninstalling <paramref name="item"/>, or null when there's nothing to uninstall: it isn't a
    /// package or a toolchain, or its latest <paramref name="result"/> doesn't show it installed (missing, never checked,
    /// a check that failed).</summary>
    public static UninstallPlan? For(CatalogItem item, ItemResult? result, TargetOs os)
    {
        if (result is null || !Installed(item, result))
        {
            return null;
        }

        return item.Kind switch
        {
            ItemKind.Package => Package(item, result),
            ItemKind.Toolchain => WithOthers(Toolchain(item, result, os), result),
            _ => null,
        };
    }

    // Uninstalling a toolchain runs its chosen installer's command only: every other install of the runtime the check
    // found stays, and the person is told which, with how to remove each, as the detail pane says it.
    private static UninstallPlan? WithOthers(UninstallPlan? plan, ItemResult result) =>
        plan is null || result.Toolchain?.Others is not { Count: > 0 } others
            ? plan
            : plan with
            {
                Notes = [.. plan.Notes, .. others.Select(o => $"This leaves {o.Owner}'s {o.What} where it is; to remove that too: {o.Remove}")],
            };

    // What its latest check saw. A toolchain's own installer's part counts, not other installs: fnm with the version but
    // another default has it; a probe that found other versions doesn't have the one the spec names.
    private static bool Installed(CatalogItem item, ItemResult result)
    {
        if (item.Kind == ItemKind.Toolchain && result.Toolchain is { } findings)
        {
            return findings.Installer == ItemState.Ok
                || findings.Installer == ItemState.Drifted && item.Item.Via == ToolchainInstaller.Fnm;
        }

        return result.State is ItemState.Ok or ItemState.Drifted;
    }

    private static UninstallPlan? Package(CatalogItem item, ItemResult result)
    {
        var version = result.Version?.Installed is { Length: > 0 } v ? PackageVersion.Printable(v) : null;
        var andVersion = version is null ? "" : $" {version}";
        switch (item.Item.Backend)
        {
            case PackageBackend.Brew:
            {
                var name = item.Native?.Id ?? item.Id;
                var kind = item.Native?.Subtype ?? "brew";
                var notes = new List<string>
                {
                    "Its line in the Brewfile stays until you remove it from the spec; the next apply would install it again.",
                };
                switch (kind)
                {
                    case "brew":
                        notes.Add($"brew refuses while other formulae depend on it; brew uses --installed {name} lists them.");
                        return new(item.Id, $"Homebrew formula {name}{andVersion}", [new("brew", ["uninstall", name])], notes);
                    case "cask":
                        return new(item.Id, $"Homebrew cask {name}{andVersion}", [new("brew", ["uninstall", "--cask", name])], notes);
                    case "vscode":
                        return new(item.Id, $"VS Code extension {name}{andVersion}", [new("code", ["--uninstall-extension", name])], notes);
                    case "mas":
                        return new(item.Id, $"Mac App Store app {name}{andVersion}", [], notes,
                            ManualSteps: $"The App Store has no uninstall command HermitCrab trusts to run. In Finder, open Applications and move {name} to the Bin; it asks for your password if it needs it.");
                    default:
                        return new(item.Id, $"Brewfile {kind} entry {name}{andVersion}", [], notes,
                            ManualSteps: $"HermitCrab doesn't know a safe single command that uninstalls a Brewfile {kind} entry; remove it with {kind}'s own tool.");
                }
            }

            case PackageBackend.Winget:
            {
                var id = item.Native?.Id ?? item.Id;
                return new(item.Id, $"WinGet package {id}{andVersion}", [Winget(id)],
                    ["Its resource in the WinGet configuration stays until you remove it from the spec; the next apply would install it again."]);
            }

            case PackageBackend.Mise:
            {
                if (version is null)
                {
                    return null;
                }

                var tool = item.Native?.Id ?? item.Id;
                return new(item.Id, $"mise tool {tool} {version}", [Mise(tool, version)], [MiseNote]);
            }

            default:
                return null;
        }
    }

    private const string MiseNote = "Its line in mise's config stays until you remove it from the spec; the next apply would install it again.";

    private const string ToolchainNote = "The toolchain stays in the spec until you remove it from there; the next apply would install it again.";

    private static UninstallCommand Winget(string id) => new("winget", ["uninstall", "--id", id, "--exact"]);

    private static UninstallCommand Mise(string tool, string version) => new("mise", ["uninstall", $"{tool}@{version}"]);

    private static UninstallPlan? Toolchain(CatalogItem item, ItemResult result, TargetOs os)
    {
        var spec = item.Item;
        if (RuntimeCatalog.Find(spec.Runtime) is not { } runtime || runtime.Installer(spec, os) is not { } install)
        {
            return null;
        }

        var wanted = spec.Version ?? "";
        switch (spec.Via)
        {
            case ToolchainInstaller.Mise:
            {
                // What mise has installed for it, as its check read it: no version known, nothing to name.
                if (result.Version?.Installed is not { Length: > 0 } installed)
                {
                    return null;
                }

                var version = PackageVersion.Printable(installed);
                var tool = item.Native?.Id ?? runtime.MiseTool ?? runtime.Id;
                return new(item.Id, $"{runtime.Name} {version}, installed by mise", [Mise(tool, version)], [MiseNote]);
            }

            case ToolchainInstaller.Fnm:
                return new(item.Id, $"{runtime.Name} {wanted}, installed by fnm", [new("fnm", ["uninstall", wanted])],
                    [ToolchainNote, $"fnm takes off the one {runtime.Name} {wanted} it has; when it has more than one, it asks for the exact version (fnm list names them)."]);

            case ToolchainInstaller.Official when runtime.Id == "rust":
                // rustup's own toolchain, whether rustup came from its script or through WinGet: rustup itself stays.
                return new(item.Id, $"rustup toolchain {wanted}", [new("rustup", ["toolchain", "uninstall", wanted])],
                    [ToolchainNote, "rustup itself stays; rustup self uninstall removes it and every toolchain it has."]);

            case ToolchainInstaller.Official when install.WingetFor(spec.Version) is { } id:
                return new(item.Id, $"{runtime.Name} {wanted}, WinGet package {id}", [Winget(id)], [ToolchainNote]);

            case ToolchainInstaller.Official when install.Script == "install-python-manager":
                // The install manager asks before it uninstalls (its `confirm` setting, true by default), so no --yes:
                // the person answers it in the terminal. A tag without its platform matches it: 3.14 is 3.14-64.
                return new(item.Id, $"{runtime.Name} {wanted}, installed by the Python install manager", [new("pymanager", ["uninstall", wanted])],
                    [ToolchainNote, "The install manager asks you to confirm before it removes anything."]);

            case ToolchainInstaller.Official when runtime.Id == "dotnet" && install.Variant == "system":
                return new(item.Id, $".NET {wanted}, installed by {install.Owner}", [], [ToolchainNote],
                    ManualSteps: DotnetPkgSteps, Link: DotnetMacDoc);

            case ToolchainInstaller.Official:
                return new(item.Id, $"{runtime.Name} {wanted}, installed by {install.Owner}", [], [ToolchainNote],
                    ManualSteps: install.Remove is { Length: > 0 } remove
                        ? $"There's no single safe command for it, so HermitCrab doesn't run anything. To do it yourself: {remove.Replace("{version}", wanted, StringComparison.Ordinal).TrimEnd('.')}."
                        : $"HermitCrab doesn't know a safe way to uninstall what {install.Owner} installed; see its own instructions.",
                    Link: runtime.Id == "dotnet" ? os == TargetOs.MacOS ? DotnetMacDoc : DotnetLinuxDoc : null);

            default:
                return null;
        }
    }

    /// <summary>Microsoft's documented steps for one version from its <c>.pkg</c> (the page at <see cref="DotnetMacDoc"/>).</summary>
    private const string DotnetPkgSteps = """
        Microsoft's .pkg has no uninstaller, and its steps need an administrator, so HermitCrab doesn't run them. For each version to remove, in a terminal:
          version="<the SDK or runtime version>"
          sudo rm -rf /usr/local/share/dotnet/sdk/$version
          sudo rm -rf /usr/local/share/dotnet/shared/Microsoft.NETCore.App/$version
          sudo rm -rf /usr/local/share/dotnet/shared/Microsoft.AspNetCore.All/$version
          sudo rm -rf /usr/local/share/dotnet/shared/Microsoft.AspNetCore.App/$version
          sudo rm -rf /usr/local/share/dotnet/host/fxr/$version
        Then forget its installer receipts: pkgutil --pkgs | grep com.microsoft.dotnet lists them, and sudo pkgutil --forget <receipt> forgets each one.
        Microsoft's .NET Uninstall Tool (dotnet-core-uninstall) can do the same.
        """;
}

/// <summary>
/// Runs an <see cref="UninstallPlan"/>, with the terminal: only when the person who picked the item has confirmed it.
/// Each command gets the terminal (<see cref="CommandRequest.Interactive"/>), as <see cref="Fix.Fixer.ApplyAllAsync"/> gives
/// chezmoi, so an uninstaller's own question or a password prompt reaches the person. So it runs from a plain terminal,
/// after the TUI has handed it back, never under the TUI.
/// </summary>
public static class Uninstaller
{
    /// <summary>An uninstall can take as long as an install: a cask's own uninstaller, an SDK's files.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(30);

    /// <summary>Run each command in turn, stopping at the first that fails. Refused, with nothing run, unless
    /// <paramref name="confirmedByPerson"/> and the plan has commands.</summary>
    public static async Task<UninstallOutcome> RunAsync(ITransport transport, UninstallPlan plan, bool confirmedByPerson, CancellationToken ct = default)
    {
        if (!confirmedByPerson)
        {
            return new UninstallOutcome(false, $"Nothing was uninstalled: {plan.ItemId} is uninstalled only when a person picks it and says yes.");
        }

        if (!plan.CanRun)
        {
            return new UninstallOutcome(false, $"Nothing was uninstalled: HermitCrab has no command that safely uninstalls {plan.ItemId}, so it's yours to do.");
        }

        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (await RunEachAsync(transport, target, plan.Commands, ct).ConfigureAwait(false) is { } failure)
        {
            return new UninstallOutcome(false, failure.Done == 0 ? $"{plan.ItemId} wasn't uninstalled: {failure.Why}" : $"{plan.ItemId} is only partly uninstalled: {failure.Why}");
        }

        return new UninstallOutcome(true, $"Uninstalled {plan.ItemId}.");
    }

    /// <summary>Where a person-confirmed run stopped: how many commands had finished, and why the next failed.</summary>
    internal sealed record Failure(int Done, string Why);

    /// <summary>Run each command in turn with the terminal, stopping at the first that fails; null when all of them
    /// worked. Shared with <see cref="Undoer"/>, which is confirmed the same way.</summary>
    internal static async Task<Failure?> RunEachAsync(ITransport transport, TargetInfo target, IReadOnlyList<UninstallCommand> commands, CancellationToken ct)
    {
        for (var done = 0; done < commands.Count; done++)
        {
            var command = commands[done];
            var run = await ToolLocator.RunAsync(transport, Candidates(command.Program, target), exe =>
                new CommandRequest(exe, command.Arguments)
                {
                    Timeout = CommandTimeout,
                    Interactive = true,
                }, ct).ConfigureAwait(false);
            if (!run.Ok)
            {
                return new Failure(done, run.Failure switch
                {
                    CliFailure.NotStarted => $"{command.Program} couldn't be started; it may not be installed here.",
                    CliFailure.TimedOut => $"{command.Display} didn't finish in time and was stopped.",
                    CliFailure.Canceled => $"{command.Display} was cancelled.",
                    _ => $"{command.Display} failed (exit code {run.ExitCode}); what it said is above.",
                });
            }
        }

        return null;
    }

    // Where a tool may be when it isn't on PATH, as its backend finds it: the planned program is tried first.
    private static IReadOnlyList<string> Candidates(string program, TargetInfo target) => program switch
    {
        "brew" => ToolLocator.Brew,
        "mise" => ToolLocator.Mise(target),
        "fnm" => ToolLocator.Fnm(target),
        // PowerShell 7 when it's there, as a setting's check and script prefer, else Windows PowerShell, which every Windows has.
        "pwsh" => ["pwsh", "powershell.exe"],
        // Where the install manager's MSI and the Store put it, as its install script looks (runtimes.json's searchPathWindows).
        "pymanager" => ["pymanager", .. RuntimeCatalog.Scripts.Values.Where(s => s.Needs == "pymanager")
            .SelectMany(s => s.SearchPathWindows).Distinct().Select(dir => RuntimeCatalog.Expand(dir, target) + "\\pymanager.exe")],
        _ => [program],
    };
}
