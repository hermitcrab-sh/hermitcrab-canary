using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What <see cref="OnePassword.FindAsync"/> found. Whether op can reach a vault isn't part of it.</summary>
/// <param name="App">The desktop app is installed.</param>
/// <param name="Cli">op is on PATH.</param>
/// <param name="CliVersion">What <c>op --version</c> said, or null when it didn't answer.</param>
public sealed record OnePasswordInstall(bool App, bool Cli, string? CliVersion)
{
    /// <summary>The guided setup needs both, and op 2.</summary>
    public bool IsComplete => App && Cli && CliVersion?.StartsWith("2.", StringComparison.Ordinal) == true;
}

public static class OnePassword
{
    public static bool Supported(TargetInfo target) =>
        target.HasDesktopSession && target.Os is TargetOs.MacOS or TargetOs.Windows;

    // Check source text without rendering it. A package entry or a note mentioning 1Password isn't a dependency.
    public static async Task<bool> UsedAsync(ITransport transport, string source, CancellationToken ct = default)
    {
        const string Pattern = @"op://[^[:space:]]+"
            + @"|[{][{]([^}]*[[:space:](])?onepassword(Read|Document|DetailsFields|ItemFields)?[[:space:](]"
            + @"|(^|[[:space:];(|])op(\.exe)?[[:space:]]+(read|inject|run|item|document|vault)[[:space:]]";
        var result = await transport.RunAsync(new CommandRequest("git",
            ["-C", source, "grep", "--no-index", "--exclude-standard", "-q", "-I", "-E", "-e", Pattern, "--",
                "*.tmpl", ".chezmoitemplates/*", "*/.chezmoitemplates/*", ".chezmoiscripts/*", "*/.chezmoiscripts/*",
                "run_*", "*/run_*", "*.sh", "*.ps1"])
            { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result.Ok;
    }

    /// <summary>Why HermitCrab can't guide 1Password setup on <paramref name="target"/>; null where it can.</summary>
    public static string? Unsupported(TargetInfo target) =>
        Supported(target) ? null
        : target.Os is not (TargetOs.MacOS or TargetOs.Windows)
            ? "HermitCrab sets up 1Password on Macs and Windows PCs. Here, install the 1Password CLI and sign in with op signin."
        : target.Session == SessionKind.Ssh
            ? "HermitCrab can't set up 1Password over SSH: the desktop app has to approve access at the computer itself. Run hermitcrab 1password there, or sign in here with op signin."
            : "HermitCrab sets up 1Password only from a desktop session, where the desktop app can approve access. Run hermitcrab 1password there, or sign in here with op signin.";

    /// <summary>Whether chezmoi stopped because a template needs 1Password: op isn't installed, isn't signed in, or
    /// wasn't allowed. What chezmoi said can name the secret's reference (its vault and item), so say
    /// <see cref="TemplateNeedsIt"/> instead of echoing it.</summary>
    public static bool NeededBy(CliResult run) =>
        run.Failure == CliFailure.ExitCode && (run.Stderr.Contains("error calling onepassword", StringComparison.OrdinalIgnoreCase)
            || run.Stderr.Contains("<onepassword", StringComparison.OrdinalIgnoreCase)
            || run.Stderr.Contains("exec: \"op\"", StringComparison.OrdinalIgnoreCase));

    /// <summary>What to say when <see cref="NeededBy"/>: in plain words, and where to set it up.</summary>
    public static string TemplateNeedsIt(TargetInfo target) =>
        Supported(target)
            ? "A chezmoi template needs 1Password, and chezmoi couldn't use it. Set up 1Password with hermitcrab 1password, or in HermitCrab from Settings › 1Password, then check again."
            : "A chezmoi template needs 1Password, and chezmoi couldn't use it. Sign in with op signin on this machine, then check again.";

    /// <summary>What's installed, without asking 1Password anything: a file check for the desktop app and
    /// <c>op --version</c>. Neither can make 1Password ask for Touch ID, a password or approval, so whether op can
    /// reach a vault isn't known here. Runs nothing where <see cref="Supported"/> is false.</summary>
    public static async Task<OnePasswordInstall> FindAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        if (!Supported(target))
        {
            return new OnePasswordInstall(false, false, null);
        }

        var (desktop, op) = await Prerequisites.FindOnePasswordAsync(transport, target, ct).ConfigureAwait(false);
        return Install(desktop, op);
    }

    internal static OnePasswordInstall Install(CliResult desktop, CliResult op) =>
        new(desktop.Ok, op.Failure != CliFailure.NotStarted,
            op.Ok && op.Stdout.Trim() is { Length: > 0 } version ? ToolText.Line(version) : null);

    // A desktop integration can authorize access even when there's no manual shell session.
    // No terminal or progress callback. Vault names and diagnostics stay out of the log.
    // environment reads a variable; the process's own when null.
    internal static async Task<bool> HasAccessAsync(ITransport transport, CancellationToken ct = default, Func<string, string?>? environment = null)
    {
        // With no account (a new Mac, the app integration not on yet), op vault list asks on the terminal whether to add
        // one, though its stdin is closed, and nothing typed reaches it. op account list answers without asking.
        if (await HasNoAccountAsync(transport, environment ?? Environment.GetEnvironmentVariable, ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = await transport.RunAsync(new CommandRequest("op", ["vault", "list"])
            { Timeout = TimeSpan.FromMinutes(2) }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result.Ok;
    }

    /// <summary>Only when op says so, as <c>[]</c> or nothing at all: an error, or output that isn't a list, leaves it to
    /// the vault check.
    /// A service account or Connect server signs in from the environment, with no account listed.</summary>
    private static async Task<bool> HasNoAccountAsync(ITransport transport, Func<string, string?> environment, CancellationToken ct)
    {
        if (environment("OP_SERVICE_ACCOUNT_TOKEN") is { Length: > 0 } || environment("OP_CONNECT_TOKEN") is { Length: > 0 })
        {
            return false;
        }

        var result = await transport.RunAsync(new CommandRequest("op", ["account", "list", "--format", "json"])
            { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Ok)
        {
            return false;
        }

        // Without --format json, op 2.42 prints nothing for no account; an op that ignored the flag would too.
        if (string.IsNullOrWhiteSpace(result.Stdout))
        {
            return true;
        }

        try
        {
            using var accounts = JsonDocument.Parse(result.Stdout);
            return accounts.RootElement.ValueKind == JsonValueKind.Array && accounts.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public static partial class Prerequisites
{
    internal const string OnePasswordCli = "1Password CLI";

    private const string WindowsApp = """
        $app = @("$env:LOCALAPPDATA\1Password\app\8\1Password.exe", "$env:ProgramFiles\1Password\app\8\1Password.exe") |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (!$app) {
            $package = Get-AppxPackage -Name 'Agilebits.1Password' -ErrorAction SilentlyContinue |
                Where-Object { $_.PackageFamilyName -eq 'Agilebits.1Password_amwd9z03whsfe' -and $_.Status -eq 'Ok' } |
                Select-Object -First 1
            if (!$package) { exit 1 }
        }
        """;

    // WinGet's MSIX registers several apps, including browser and SSH helpers. Activate only the desktop entry.
    private const string WindowsLaunch = """
        if ($app) {
            Start-Process -FilePath $app -ErrorAction Stop
        } else {
            $manifest = Get-AppxPackageManifest -Package $package.PackageFullName -ErrorAction Stop
            $entry = $manifest.Package.Applications.Application |
                Where-Object { $_.Executable -eq '1Password.exe' } | Select-Object -First 1
            if (!$entry.Id) { exit 1 }
            $target = 'shell:AppsFolder\' + $package.PackageFamilyName + '!' + $entry.Id
            Start-Process -FilePath explorer.exe -ArgumentList $target -ErrorAction Stop
        }
        """;

    internal static CommandRequest OnePasswordApp(TargetInfo target, bool launch) =>
        (target.Os == TargetOs.Windows
            ? new CommandRequest("powershell", ["-NoProfile", "-NonInteractive", "-Command",
                launch ? WindowsApp + "\n" + WindowsLaunch : WindowsApp])
            : launch ? CommandRequest.Of("/usr/bin/open", "-a", "1Password")
            : CommandRequest.Of("/bin/sh", "-c", "test -d /Applications/1Password.app || test -d \"$HOME/Applications/1Password.app\""))
        with { Timeout = ProbeTimeout };

    // The app's folder and op --version, nothing that signs in. op is probed on the same PATH chezmoi will inherit,
    // including after the installers have run.
    internal static async Task<(CliResult Desktop, CliResult Op)> FindOnePasswordAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var desktop = await transport.RunAsync(OnePasswordApp(target, launch: false), ct).ConfigureAwait(false);
        var op = await transport.RunAsync(new CommandRequest("op", ["--version"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        return (desktop, op);
    }

    internal static async Task<PrerequisitePlan> DetectOnePasswordAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        const string App = "1Password";
        var (desktop, op) = await FindOnePasswordAsync(transport, target, ct).ConfigureAwait(false);
        var mac = target.Os == TargetOs.MacOS;
        var manager = mac ? Homebrew : WinGet;
        var needsInstall = !desktop.Ok || op.Failure == CliFailure.NotStarted;
        var canInstall = needsInstall && await VersionAsync(transport, mac ? ToolLocator.Brew : ["winget"], ct).ConfigureAwait(false) is not null;

        Prerequisite Missing(string name, string cask, string id)
        {
            if (!canInstall)
            {
                return new Prerequisite(name, PrerequisiteState.CantInstall, $"Needs {manager} first.", []);
            }

            var install = mac
                ? new InstallCommand($"brew install --cask {cask}", ToolLocator.Brew, ["install", "--cask", cask]) { UsesTerminal = true }
                : new InstallCommand($"winget install --id {id} {string.Join(' ', WingetFlags)}", ["winget"], ["install", "--id", id, .. WingetFlags]);
            return new Prerequisite(name, PrerequisiteState.Missing, $"Through {manager}.", [install]);
        }

        return new PrerequisitePlan([
            desktop.Ok ? Present(App, "installed") : Missing(App, "1password", "AgileBits.1Password"),
            op.Failure == CliFailure.NotStarted ? Missing(OnePasswordCli, "1password-cli", "AgileBits.1Password.CLI")
                : op.Ok && op.Stdout.TrimStart().StartsWith("2.", StringComparison.Ordinal) ? Present(OnePasswordCli, "version 2")
                : new Prerequisite(OnePasswordCli, PrerequisiteState.CantInstall, "Check that op on PATH is 1Password CLI 2.", []),
        ]);
    }
}

public sealed partial class SetupRun
{
    private bool CanGuide(TargetInfo target, SetupOptions options) =>
        !options.OnePassword && !options.Yes && host.HasTerminal && OnePassword.Supported(target);

    /// <summary>Resume a clone that stopped while rendering its config. Never clone or apply here.</summary>
    public async Task<bool> ResumeAfterOnePasswordAsync(string source, string? profile, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (!await RepoSetup.IsRepoAsync(transport, target, source, ct).ConfigureAwait(false)
            || !await SetUpOnePasswordAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = profile is null
            ? await RepoSetup.ResumeInitAsync(transport, target, source, ct).ConfigureAwait(false)
            : await RepoSetup.ChooseProfileAsync(transport, target, source, profile, ct).ConfigureAwait(false);
        if (result.ProfileChoices is { } choices)
        {
            profile ??= host.Choose("The repo has profiles. Which kind of machine is this?", choices);
            if (profile is null)
            {
                host.Say("No profile selected. Initialization paused.");
                return false;
            }

            result = await RepoSetup.ChooseProfileAsync(transport, target, source, profile, ct).ConfigureAwait(false);
        }

        host.Say(result.Problem ?? "Finished initializing the repo.");
        return result.Ok;
    }

    /// <summary>Check the active CLI account before asking the user to install or sign in.</summary>
    public async Task<bool> SetUpOnePasswordAsync(CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (!host.HasTerminal || !OnePassword.Supported(target))
        {
            host.Say("Set up 1Password in a local terminal on a Mac or Windows desktop.");
            return false;
        }

        Task<PrerequisitePlan> Detect(CancellationToken token) => Prerequisites.DetectOnePasswordAsync(transport, target, token);
        var plan = await DetectAsync(target, Detect, ct).ConfigureAwait(false);
        var hasCli = plan.Items.Any(i => i.Name == Prerequisites.OnePasswordCli && i.State == PrerequisiteState.Present);
        if (hasCli && await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
        {
            host.Say("1Password CLI is ready.");
            return true;
        }

        if (!plan.IsComplete)
        {
            plan = await OfferAsync(plan, "== Set up 1Password", false, Detect, ct).ConfigureAwait(false);
            if (!plan.IsComplete)
            {
                host.Say("1Password setup stopped. Check the desktop app and op on PATH, then try again.");
                return false;
            }
        }

        if (!hasCli && await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
        {
            host.Say("1Password CLI is ready.");
            return true;
        }

        host.Say("Couldn't verify access. Sign in or unlock in the 1Password app. In Settings > Developer, turn on “Integrate with 1Password CLI”.");
        if (host.Confirm("Open 1Password now?"))
        {
            var opened = await transport.RunAsync(Prerequisites.OnePasswordApp(target, launch: true), ct).ConfigureAwait(false);
            if (!opened.Ok)
            {
                host.Say("Couldn't open 1Password. Open it yourself to continue.");
            }
        }

        host.Say("Approve the request in 1Password. HermitCrab checks access with op vault list and discards the output.");
        var question = "Ready to check access?";
        while (host.Confirm(question))
        {
            if (await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
            {
                host.Say("1Password CLI is ready.");
                return true;
            }

            host.Say("Couldn't verify 1Password access.");
            question = "Check the account, unlock the app and confirm CLI integration. Try again?";
        }

        host.Say("1Password access wasn't verified.");
        return false;
    }
}
