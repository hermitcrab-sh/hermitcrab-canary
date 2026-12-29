using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Where one prerequisite stands.</summary>
public enum PrerequisiteState
{
    /// <summary>It's here and runs.</summary>
    Present,

    /// <summary>It isn't here, and the plan installs it.</summary>
    Missing,

    /// <summary>It isn't here, and HermitCrab can't install it: <see cref="Prerequisite.Detail"/> says how to get it.</summary>
    CantInstall,
}

/// <summary>One command an install runs.</summary>
/// <param name="Shown">The command as a person would type it, for the plan.</param>
/// <param name="Executables">What to run, tried in turn until one starts: Homebrew isn't on PATH right after it's
/// installed.</param>
/// <param name="Arguments">Its arguments.</param>
public sealed record InstallCommand(string Shown, IReadOnlyList<string> Executables, IReadOnlyList<string> Arguments)
{
    /// <summary>Extra environment for the command.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>It runs with the terminal, because it asks for a password there (<c>sudo -v</c>). Every other install
    /// command's output is collected and handed to <see cref="IInstallProgress.Output"/>, so the screen shows a tidy
    /// line for it instead of an installer's hundreds; what it runs through <c>sudo</c> uses the password the command
    /// before it took.</summary>
    public bool UsesTerminal { get; init; }

    /// <summary>Its exit code says nothing for sure, so how it went is judged by detecting again: <c>winget configure
    /// --enable</c> can end with "operation aborted" (<c>0x80004004</c>) when the update it runs closes winget itself, with
    /// the feature on all the same. A failure is reported only when what it was for still isn't here.</summary>
    public bool JudgedByDetecting { get; init; }
}

/// <summary>How an install is going, for the screen and the log: each command as it starts, each line a collected one
/// prints, and how each prerequisite's install ended. Called from one command at a time; <see cref="Output"/> from the
/// command's output readers.</summary>
public interface IInstallProgress
{
    /// <summary><paramref name="command"/>, one of <paramref name="item"/>'s, is about to run.</summary>
    void Starting(Prerequisite item, InstallCommand command);

    /// <summary>A line the running command printed. Never called for one that <see cref="InstallCommand.UsesTerminal"/>.</summary>
    void Output(string line);

    /// <summary><paramref name="item"/>'s commands are done: <paramref name="failure"/> is null when they all
    /// succeeded, else what failed, for a person.</summary>
    void Ended(Prerequisite item, string? failure);
}

/// <summary>A tool HermitCrab needs before it can do anything else, and how it would be installed.</summary>
/// <param name="Name">Homebrew, WinGet, git or chezmoi.</param>
/// <param name="State">See <see cref="PrerequisiteState"/>.</param>
/// <param name="Detail">Its version when it's here; otherwise how it's installed, or why it can't be and how to get it.</param>
/// <param name="Install">The commands that install it, in order; empty when it's here, can't be installed, or another
/// prerequisite's install brings it (git with Homebrew's, through the Xcode Command Line Tools).</param>
public sealed record Prerequisite(string Name, PrerequisiteState State, string Detail, IReadOnlyList<InstallCommand> Install)
{
    /// <summary>Its install asks for an administrator password.</summary>
    public bool NeedsPassword { get; init; }

    /// <summary>It's a feature of a tool that's here, turned on rather than installed: WinGet's configuration.</summary>
    public bool Feature { get; init; }
}

/// <summary>What's here and what an install would do, in the order it would do it.</summary>
public sealed record PrerequisitePlan(IReadOnlyList<Prerequisite> Items)
{
    public bool IsComplete => Items.All(i => i.State == PrerequisiteState.Present);

    public IReadOnlyList<Prerequisite> NotPresent => [.. Items.Where(i => i.State != PrerequisiteState.Present)];

    /// <summary>The ones the plan installs.</summary>
    public IReadOnlyList<Prerequisite> ToInstall => [.. Items.Where(i => i.State == PrerequisiteState.Missing)];

    public bool NeedsPassword => ToInstall.Any(i => i.NeedsPassword);

    /// <summary>chezmoi and git are what everything after this needs; without them nothing else can run.</summary>
    public bool CanSetUp => Items.Where(i => i.Name is Prerequisites.Chezmoi or Prerequisites.Git).All(i => i.State == PrerequisiteState.Present);
}

/// <summary>How an install went.</summary>
/// <param name="After">What's here now, detected again.</param>
/// <param name="Failures">Each command that failed, with what it said, for a person.</param>
/// <param name="Path">The PATH this process should use from now on, so what was just installed is found by what it starts
/// (chezmoi, and the scripts chezmoi runs); null when it needn't change.</param>
public sealed record PrerequisiteOutcome(PrerequisitePlan After, IReadOnlyList<string> Failures, string? Path);

/// <summary>
/// HermitCrab's own prerequisites: the package manager (Homebrew on macOS, WinGet on Windows), git and chezmoi, and optional
/// tools for WinGet configuration, GitHub and 1Password. This is the one exception to HermitCrab never installing anything (docs/HermitCrab — Spec.md, Principles): each is installed
/// (or turned on) with its own official installer or switch, only after the user has seen the plan and said yes.
/// Everything else still goes through chezmoi.
///
/// <para>Installs run only in a plain terminal, before the TUI starts: <c>sudo</c> asks for the password there, with
/// the terminal (<see cref="InstallCommand.UsesTerminal"/>), and the installers after it run with their output
/// collected (<see cref="IInstallProgress"/>), using the password <c>sudo -v</c> took.</para>
/// </summary>
public static partial class Prerequisites
{
    public const string Homebrew = "Homebrew";
    public const string WinGet = "WinGet";
    public const string Git = "git";
    public const string Chezmoi = "chezmoi";
    public const string BrewRequirements = "Homebrew's requirements";

    /// <summary>WinGet's configuration feature, which every WinGet package's check needs (<c>winget configure test</c>).
    /// Optional: setup goes on without it.</summary>
    public const string WingetConfigure = "WinGet configure";

    /// <summary>GitHub's command-line tool, for keeping the spec repo on GitHub. Optional, and never part of
    /// <see cref="PrerequisitePlan.CanSetUp"/>.</summary>
    public const string GitHubCli = "GitHub CLI";

    /// <summary>What <c>winget configure</c> fails with while App Installer is the stub package, which has no configuration:
    /// <c>APPINSTALLER_CLI_ERROR_PACKAGE_IS_STUB</c>, from <c>VerifyIsFullPackage</c>, which <c>configure</c>, <c>test</c>,
    /// <c>validate</c>, <c>show</c> and <c>list</c> run first (winget-cli's <c>MSStoreInstallerHandler.cpp</c>, read
    /// 2026-12-26).</summary>
    public const int WingetPackageIsStub = unchecked((int)0x8A150069);

    /// <summary>Homebrew's official one-line installer (https://brew.sh).</summary>
    public const string HomebrewInstaller = "/bin/bash -c \"$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)\"";

    // Homebrew's installer can download the Xcode Command Line Tools, and WinGet's installers are hundreds of megabytes.
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);

    private static readonly string[] WingetFlags = ["-e", "--source", "winget", "--accept-package-agreements", "--accept-source-agreements"];

    /// <summary>What Microsoft documents for getting WinGet where it's missing.</summary>
    public const string WingetHelp =
        "WinGet comes with App Installer. On Windows 10 and 11, install or update App Installer from the Microsoft Store "
        + "(https://apps.microsoft.com/detail/9nblggh4nns1); Windows Server 2025 gets it through Windows Update. Where there's no "
        + "Store, Microsoft documents this PowerShell for Windows Sandbox: Install-PackageProvider -Name NuGet -Force; "
        + "Install-Module -Name Microsoft.WinGet.Client -Force -Repository PSGallery; Repair-WinGetPackageManager -AllUsers. "
        + "See https://learn.microsoft.com/windows/package-manager/winget/. Then run HermitCrab again.";

    /// <summary>What's here on <paramref name="target"/>, and what an install would run for what isn't.
    /// <paramref name="optional"/> also plans what setup can go on without (<see cref="WingetConfigure"/> on Windows),
    /// for a run that can ask about it.</summary>
    public static async Task<PrerequisitePlan> DetectAsync(ITransport transport, TargetInfo target, CancellationToken ct = default, bool optional = false) => target.Os switch
    {
        TargetOs.MacOS => await DetectMacAsync(transport, target, ct).ConfigureAwait(false),
        TargetOs.Windows => await DetectWindowsAsync(transport, target, optional, ct).ConfigureAwait(false),
        _ => await DetectLinuxAsync(transport, target, ct).ConfigureAwait(false),
    };

    private static async Task<PrerequisitePlan> DetectMacAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var brew = await VersionAsync(transport, ToolLocator.Brew, ct).ConfigureAwait(false);
        var unwritable = brew is null ? null : await UnwritableBrewAsync(transport, target, ct).ConfigureAwait(false);
        var chezmoi = await VersionAsync(transport, ToolLocator.Chezmoi(target), ct).ConfigureAwait(false);

        // /usr/bin/git is a stub until the Command Line Tools are installed: run without them, it opens Apple's install
        // dialog. So ask xcode-select whether they're there before running it, or find Homebrew's git.
        var tools = await transport.RunAsync(new CommandRequest("xcode-select", ["-p"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        var git = await VersionAsync(transport, tools.Ok ? ["git"] : ["/opt/homebrew/bin/git", "/usr/local/bin/git"], ct).ConfigureAwait(false);

        var items = new List<Prerequisite>
        {
            unwritable is not null ? new Prerequisite(Homebrew, PrerequisiteState.CantInstall, unwritable, [])
            : brew is not null
                ? Present(Homebrew, brew)
                : new Prerequisite(Homebrew, PrerequisiteState.Missing,
                    "Homebrew's official installer. It asks for your password, and installs the Xcode Command Line Tools, which include git.",
                    [
                        SudoV,
                        // NONINTERACTIVE: the plan has already been confirmed, so the installer doesn't ask again; it uses the
                        // password sudo -v has just taken.
                        new InstallCommand(HomebrewInstaller, ["/bin/bash"], ["-c", HomebrewInstaller]) { Environment = new Dictionary<string, string> { ["NONINTERACTIVE"] = "1" } },
                    ]) { NeedsPassword = true },
        };

        // A Homebrew this user can't write to installs nothing, so nothing is planned through it.
        const string NeedsWritable = "Through Homebrew, once this user can write to it.";
        items.Add(git is not null ? Present(Git, git)
            : brew is null ? new Prerequisite(Git, PrerequisiteState.Missing, "Comes with the Xcode Command Line Tools, which Homebrew's installer installs.", [])
            : unwritable is not null ? new Prerequisite(Git, PrerequisiteState.CantInstall, NeedsWritable, [])
            : new Prerequisite(Git, PrerequisiteState.Missing, "Through Homebrew.", [BrewInstall("git")]));

        items.Add(chezmoi is not null ? Present(Chezmoi, chezmoi)
            : unwritable is not null ? new Prerequisite(Chezmoi, PrerequisiteState.CantInstall, NeedsWritable, [])
            : new Prerequisite(Chezmoi, PrerequisiteState.Missing, "Through Homebrew.", [BrewInstall("chezmoi")]));
        return new PrerequisitePlan(items);
    }

    private static async Task<PrerequisitePlan> DetectWindowsAsync(ITransport transport, TargetInfo target, bool optional, CancellationToken ct)
    {
        // Also where WinGet puts them, in case the PATH this process started with predates the install.
        var winget = await VersionAsync(transport, ["winget"], ct).ConfigureAwait(false);
        var git = await VersionAsync(transport, ["git", @"C:\Program Files\Git\cmd\git.exe"], ct).ConfigureAwait(false);
        var chezmoi = await VersionAsync(transport, [.. ToolLocator.Chezmoi(target), $@"{target.HomeDirectory}\AppData\Local\Microsoft\WinGet\Links\chezmoi.exe"], ct).ConfigureAwait(false);

        Prerequisite ThroughWinget(string name, string? version, string id) =>
            version is not null ? Present(name, version)
            : winget is null ? new Prerequisite(name, PrerequisiteState.CantInstall, $"Needs WinGet first ({id}).", [])
            : new Prerequisite(name, PrerequisiteState.Missing, $"Through WinGet, {id}. Windows may ask you to allow it.",
                [new InstallCommand($"winget install --id {id} {string.Join(' ', WingetFlags)}", ["winget"], ["install", "--id", id, .. WingetFlags])]);

        List<Prerequisite> items =
        [
            winget is not null ? Present(WinGet, winget) : new Prerequisite(WinGet, PrerequisiteState.CantInstall, WingetHelp, []),
            ThroughWinget(Git, git, "Git.Git"),
            ThroughWinget(Chezmoi, chezmoi, "twpayne.chezmoi"),
        ];
        if (optional && winget is not null && await WingetConfigureAsync(transport, ct).ConfigureAwait(false) is { } configure)
        {
            items.Add(configure);
        }

        return new PrerequisitePlan(items);
    }

    /// <summary>The <c>winget configure --enable</c> command: it takes no other arguments (winget refuses <c>--enable</c>
    /// with any).</summary>
    internal static InstallCommand EnableWingetConfigure { get; } =
        new("winget configure --enable", ["winget"], ["configure", "--enable"]) { JudgedByDetecting = true };

    /// <summary>Whether WinGet's configuration is on, asked with <c>winget configure list</c>: it needs no file, and fails at
    /// once with <see cref="WingetPackageIsStub"/> while it's off (it ran in 0.08s with it on, on Windows Server 2025 with
    /// WinGet 1.30.320, 2026-12-26). Null when winget's answer is neither, as from a winget too old to have the
    /// feature: then nothing is offered.</summary>
    private static async Task<Prerequisite?> WingetConfigureAsync(ITransport transport, CancellationToken ct)
    {
        var run = await transport.RunAsync(new CommandRequest("winget", ["configure", "list", "--disable-interactivity"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        if (run.Ok)
        {
            return new Prerequisite(WingetConfigure, PrerequisiteState.Present, "on", []) { Feature = true };
        }

        return run.ExitCode == WingetPackageIsStub || (run.Stdout + run.Stderr).Contains("Extended features are not enabled", StringComparison.Ordinal)
            ? new Prerequisite(WingetConfigure, PrerequisiteState.Missing,
                "winget configure --enable updates App Installer from the Microsoft Store, which can take several minutes.",
                [EnableWingetConfigure]) { Feature = true }
            : null;
    }

    /// <summary>The GitHub CLI, through the package manager this OS has: Homebrew on a Mac, WinGet on Windows, the
    /// distribution's own on Linux (with <c>sudo</c> unless HermitCrab runs as root). One line, for the GitHub step.</summary>
    public static async Task<PrerequisitePlan> DetectGitHubCliAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        if (await VersionAsync(transport, ToolLocator.Gh(target), ct).ConfigureAwait(false) is { } gh)
        {
            return new PrerequisitePlan([Present(GitHubCli, gh)]);
        }

        switch (target.Os)
        {
            case TargetOs.MacOS:
                return new PrerequisitePlan([await VersionAsync(transport, ToolLocator.Brew, ct).ConfigureAwait(false) is null
                    ? new Prerequisite(GitHubCli, PrerequisiteState.CantInstall, "Needs Homebrew first.", [])
                    : new Prerequisite(GitHubCli, PrerequisiteState.Missing, "Through Homebrew.", [BrewInstall("gh")])]);
            case TargetOs.Windows:
                return new PrerequisitePlan([await VersionAsync(transport, ["winget"], ct).ConfigureAwait(false) is null
                    ? new Prerequisite(GitHubCli, PrerequisiteState.CantInstall, "Needs WinGet first (GitHub.cli).", [])
                    : new Prerequisite(GitHubCli, PrerequisiteState.Missing, "Through WinGet, GitHub.cli. Windows may ask you to allow it.",
                        [new InstallCommand($"winget install --id GitHub.cli {string.Join(' ', WingetFlags)}", ["winget"], ["install", "--id", "GitHub.cli", .. WingetFlags])])]);
            default:
                var release = await transport.ReadFileAsync("/etc/os-release", ct).ConfigureAwait(false);
                return new PrerequisitePlan([DistroGitHubCli(release, root: target.User == "root")]);
        }
    }

    /// <summary>The GitHub CLI through the distro's package manager, for the distros that package it themselves (as
    /// <c>gh</c>; <c>github-cli</c> on Arch and Alpine). Others, RHEL and CentOS among them, need GitHub's own package
    /// repository (https://github.com/cli/cli#installation), which is left to the user.</summary>
    internal static Prerequisite DistroGitHubCli(string? osRelease, bool root) =>
        DistroInstall(GitHubCli, osRelease, root, id => id switch
        {
            "debian" or "ubuntu" => "apt-get update && apt-get install -y gh",
            "fedora" => "dnf install -y gh",
            "arch" => "pacman -S --needed --noconfirm github-cli",
            "opensuse" or "suse" => "zypper --non-interactive install gh",
            "alpine" => "apk add github-cli",
            _ => null,
        }, _ => "HermitCrab doesn't know how this distribution packages it. See https://github.com/cli/cli#installation; once it is installed, HermitCrab offers the sign-in.");

    private static async Task<PrerequisitePlan> DetectLinuxAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var git = await VersionAsync(transport, ["git"], ct).ConfigureAwait(false);
        var chezmoi = await VersionAsync(transport, ToolLocator.Chezmoi(target), ct).ConfigureAwait(false);

        var items = new List<Prerequisite>();
        if (git is not null)
        {
            items.Add(Present(Git, git));
        }
        else
        {
            var release = await transport.ReadFileAsync("/etc/os-release", ct).ConfigureAwait(false);
            items.Add(DistroGit(release, root: target.User == "root"));
        }

        if (chezmoi is not null)
        {
            items.Add(Present(Chezmoi, chezmoi));
        }
        else
        {
            // chezmoi's own installer, into ~/.local/bin, which needs no password (https://www.chezmoi.io/install/).
            var fetch = await VersionAsync(transport, ["curl"], ct).ConfigureAwait(false) is not null ? "curl -fsLS get.chezmoi.io"
                : await VersionAsync(transport, ["wget"], ct).ConfigureAwait(false) is not null ? "wget -qO- get.chezmoi.io"
                : null;
            var line = $"sh -c \"$({fetch})\" -- -b \"$HOME/.local/bin\"";
            items.Add(fetch is null
                ? new Prerequisite(Chezmoi, PrerequisiteState.CantInstall,
                    "chezmoi's installer is downloaded with curl or wget, and neither is here. Install one with your package manager, or chezmoi itself (https://www.chezmoi.io/install/).", [])
                : new Prerequisite(Chezmoi, PrerequisiteState.Missing, "chezmoi's own installer, into ~/.local/bin.", [new InstallCommand(line, ["/bin/sh"], ["-c", line])]));
        }

        return new PrerequisitePlan(items);
    }

    /// <summary>git through the distro's package manager, named from <c>/etc/os-release</c>: it needs <c>sudo</c> unless
    /// HermitCrab runs as root. A distro it doesn't know is left to the user.</summary>
    internal static Prerequisite DistroGit(string? osRelease, bool root) =>
        DistroInstall(Git, osRelease, root, id => id switch
        {
            "debian" or "ubuntu" => "apt-get update && apt-get install -y git",
            "fedora" or "rhel" or "centos" => "dnf install -y git",
            "arch" => "pacman -S --needed --noconfirm git",
            "opensuse" or "suse" or "sles" => "zypper --non-interactive install git",
            "alpine" => "apk add git",
            _ => null,
        }, ids => $"HermitCrab doesn't know this distribution's package manager{(ids.Length > 0 ? $" ({string.Join(", ", ids)})" : "")}. Install git with it, then run HermitCrab again.");

    // name through the distribution's package manager: the command for the first of /etc/os-release's ID and ID_LIKE that
    // command knows, with sudo unless HermitCrab runs as root, when sudo asks for the password with the terminal.
    // unknown says why, from those IDs, when none is known.
    private static Prerequisite DistroInstall(string name, string? osRelease, bool root, Func<string, string?> command, Func<string[], string> unknown)
    {
        var ids = (Field(osRelease, "ID") + " " + Field(osRelease, "ID_LIKE")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (ids.Select(command).FirstOrDefault(c => c is not null) is not { } install)
        {
            return new Prerequisite(name, PrerequisiteState.CantInstall, unknown(ids), []);
        }

        var line = root ? install : $"sudo sh -c '{install}'";
        return new Prerequisite(name, PrerequisiteState.Missing,
            root ? "Through your distribution's package manager." : "Through your distribution's package manager, with sudo: it asks for your password.",
            [new InstallCommand(line, ["/bin/sh"], ["-c", line]) { UsesTerminal = !root }]) { NeedsPassword = !root };
    }

    /// <summary>Whether this repo needs Homebrew on a Linux machine: its Brewfile, or this machine's profile's, has something
    /// for Linux (a formula, or a <c>vscode</c> or <c>whalebrew</c> entry). Casks and Mac App Store apps count as macOS
    /// only, so a Brewfile of only those doesn't (John's rule, 2026-11-10; Homebrew's Cask Cookbook does allow a cask
    /// marked <c>depends_on :linux</c>, which this doesn't see). Neither does an item the spec limits to other OSes or
    /// another profile.</summary>
    public static bool WantsLinuxHomebrew(IEnumerable<CatalogItem> items, string? profile) =>
        items.Any(i => i.Kind == ItemKind.Package && i.Item.Backend == PackageBackend.Brew
            && i.Native?.Subtype is not ("cask" or "mas")
            && i.Item.AppliesTo(TargetOs.Linux) && i.Item.AppliesToProfile(profile));

    /// <summary>Homebrew on Linux, with what its installer needs first, for a repo that <see cref="WantsLinuxHomebrew"/>;
    /// null on another OS, or when the repo has nothing for Homebrew here. It's planned once the repo is here, since only
    /// the Brewfile says whether it's needed.</summary>
    public static async Task<PrerequisitePlan?> DetectLinuxHomebrewAsync(
        ITransport transport, TargetInfo target, IReadOnlyList<CatalogItem> items, string? profile, CancellationToken ct = default)
    {
        if (target.Os != TargetOs.Linux || !WantsLinuxHomebrew(items, profile))
        {
            return null;
        }

        if (await VersionAsync(transport, ToolLocator.Brew, ct).ConfigureAwait(false) is { } brew)
        {
            return new PrerequisitePlan([await UnwritableBrewAsync(transport, target, ct).ConfigureAwait(false) is { } unwritable
                ? new Prerequisite(Homebrew, PrerequisiteState.CantInstall, unwritable, [])
                : Present(Homebrew, brew)]);
        }

        var root = target.User == "root";
        // What docs.brew.sh/Homebrew-on-Linux lists, each found by its command; procps is `ps`.
        var missing = new List<string>();
        foreach (var (tool, package) in LinuxBrewTools)
        {
            if (await VersionAsync(transport, [tool], ct).ConfigureAwait(false) is null)
            {
                missing.Add(package);
            }
        }

        var planned = new List<Prerequisite>();
        if (missing.Count > 0)
        {
            var release = await transport.ReadFileAsync("/etc/os-release", ct).ConfigureAwait(false);
            planned.Add(BrewTools(release, missing, root));
        }

        planned.Add(planned.Any(i => i.State == PrerequisiteState.CantInstall)
            ? new Prerequisite(Homebrew, PrerequisiteState.CantInstall, $"Needs {BrewRequirements} first.", [])
            // The installer needs sudo to create /home/linuxbrew, and stops as root outside a container (read in its
            // install.sh, 2026-11-10: check_run_command_as_root allows Docker, Kubernetes and CI runners).
            : root
                ? new Prerequisite(Homebrew, PrerequisiteState.Missing,
                    "Homebrew's official installer, into /home/linuxbrew/.linuxbrew. As root it runs only in a container (Docker, CI); elsewhere it stops, and setup should run as your own user.",
                    [LinuxInstaller])
                : new Prerequisite(Homebrew, PrerequisiteState.Missing,
                    "Homebrew's official installer, into /home/linuxbrew/.linuxbrew. It asks for your password to create that folder.",
                    [SudoV, LinuxInstaller]) { NeedsPassword = true });
        return new PrerequisitePlan(planned);
    }

    // Asks for the password, with the terminal, once; what runs through sudo after it uses that.
    private static InstallCommand SudoV { get; } = new("sudo -v", ["sudo"], ["-v"]) { UsesTerminal = true };

    private static InstallCommand LinuxInstaller { get; } =
        new(HomebrewInstaller, ["/bin/bash"], ["-c", HomebrewInstaller]) { Environment = new Dictionary<string, string> { ["NONINTERACTIVE"] = "1" } };

    // Each requirement's command, and what it's called in the plan.
    private static readonly (string Tool, string Name)[] LinuxBrewTools =
        [("gcc", "a C compiler"), ("make", "make"), ("curl", "curl"), ("file", "file"), ("git", "git"), ("ps", "procps")];

    /// <summary>Homebrew's requirements through the distro's package manager, with the commands
    /// https://docs.brew.sh/Homebrew-on-Linux#requirements gives for each distro family (read 2026-11-10; its Fedora and
    /// RHEL lines leave out git, which is HermitCrab's own prerequisite anyway). A distro it doesn't list is left to the user.</summary>
    internal static Prerequisite BrewTools(string? osRelease, IReadOnlyList<string> missing, bool root)
    {
        var ids = (Field(osRelease, "ID") + " " + Field(osRelease, "ID_LIKE")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var install = ids
            .Select(id => id switch
            {
                "debian" or "ubuntu" => "apt-get update && apt-get install -y build-essential procps curl file git",
                "fedora" => "dnf group install -y development-tools && dnf install -y procps-ng curl file",
                "rhel" or "centos" => "dnf group install -y 'Development Tools' && dnf install -y procps-ng curl file",
                "arch" => "pacman -S --needed --noconfirm base-devel procps-ng curl file git",
                _ => null,
            })
            .FirstOrDefault(c => c is not null);
        var what = $"Missing: {string.Join(", ", missing)}.";
        if (install is null)
        {
            return new Prerequisite(BrewRequirements, PrerequisiteState.CantInstall,
                $"{what} Install them with your package manager (https://docs.brew.sh/Homebrew-on-Linux#requirements), then run setup again.", []);
        }

        var line = root ? install : $"sudo sh -c '{install}'";
        return new Prerequisite(BrewRequirements, PrerequisiteState.Missing,
            root ? $"{what} Through your distribution's package manager." : $"{what} Through your distribution's package manager, with sudo.",
            [new InstallCommand(line, ["/bin/sh"], ["-c", line]) { UsesTerminal = !root }]) { NeedsPassword = !root };
    }

    /// <summary>Run each missing prerequisite's commands in order, then detect again. A command that
    /// fails stops its own prerequisite's install and is reported; the rest still run, since chezmoi doesn't need git to
    /// install. <paramref name="currentPath"/> is this process's PATH, for <see cref="PrerequisiteOutcome.Path"/>.
    /// <paramref name="progress"/> hears each command start, the lines it prints (all but <see cref="InstallCommand.UsesTerminal"/>'s,
    /// which go to the terminal) and how each prerequisite ended.
    /// <paramref name="detectAgain"/> detects again for a plan other than <see cref="DetectAsync"/>'s (Homebrew on Linux).
    /// <paramref name="usePath"/> puts the refreshed PATH into effect for the commands started from here on, before detecting
    /// again: what an installer just put on the PATH is only found through it (chezmoi in WinGet's Links folder).</summary>
    public static async Task<PrerequisiteOutcome> InstallAsync(
        ITransport transport, TargetInfo target, PrerequisitePlan plan, string? currentPath, IInstallProgress? progress = null, CancellationToken ct = default,
        Func<CancellationToken, Task<PrerequisitePlan>>? detectAgain = null, Action<string>? usePath = null)
    {
        var failures = new List<string>();
        // What a command judged by detecting again said when it exited non-zero, kept for when detecting again says it
        // didn't work after all.
        var unsure = new Dictionary<string, string>(StringComparer.Ordinal);
        // One with no commands of its own comes with another's (git with Homebrew's), and is found when detecting again.
        foreach (var item in plan.ToInstall.Where(i => i.Install.Count > 0))
        {
            // What installs through Homebrew can't once Homebrew's own install has failed.
            if (item.Install.Any(c => c.Executables.SequenceEqual(ToolLocator.Brew))
                && failures.Any(f => f.StartsWith(Homebrew + ":", StringComparison.Ordinal)))
            {
                failures.Add($"{item.Name}: it installs through Homebrew, which didn't install.");
                progress?.Ended(item, failures[^1]);
                continue;
            }

            string? failure = null;
            foreach (var command in item.Install)
            {
                progress?.Starting(item, command);
                // The last line it printed, in the order it printed them: stdout and stderr apart lose that order.
                string? last = null;
                var run = await ToolLocator.RunAsync(transport, command.Executables, exe => new CommandRequest(exe, command.Arguments)
                {
                    Interactive = command.UsesTerminal,
                    OnOutputLine = command.UsesTerminal ? null : line =>
                    {
                        if (line.Trim() is { Length: > 0 } said)
                        {
                            last = said;
                        }

                        progress?.Output(line);
                    },
                    Timeout = InstallTimeout,
                    Environment = command.Environment,
                }, ct).ConfigureAwait(false);
                if (!run.Ok)
                {
                    // A collected installer's last words say why it stopped; its first are usually a banner.
                    var said = command.UsesTerminal ? BackendResults.FirstLine(run.Message("no output")) : last ?? BackendResults.FirstLine(run.Message("no output"));
                    if (command.JudgedByDetecting && run.Failure != CliFailure.NotStarted)
                    {
                        unsure[item.Name] = $"{item.Name}: `{command.Shown}` ended with: {said}";
                        break;
                    }

                    failure = $"{item.Name}: `{command.Shown}` {(run.Failure == CliFailure.NotStarted ? "couldn't start" : "failed")}: {said}";
                    failures.Add(failure);
                    break;
                }
            }

            progress?.Ended(item, failure);
        }

        var path = await PathAsync(transport, target, currentPath, ct).ConfigureAwait(false);
        if (path is not null)
        {
            usePath?.Invoke(path);
        }

        var after = detectAgain is null
            ? await DetectAsync(transport, target, ct).ConfigureAwait(false)
            : await detectAgain(ct).ConfigureAwait(false);
        foreach (var still in after.NotPresent.Where(a => plan.ToInstall.Any(p => p.Name == a.Name)))
        {
            if (!failures.Any(f => f.StartsWith(still.Name + ":", StringComparison.Ordinal)))
            {
                failures.Add(unsure.TryGetValue(still.Name, out var said) ? $"{said}, and it still isn't on."
                    : still.Feature ? $"{still.Name}: still isn't on. {still.Detail}"
                    : $"{still.Name}: still isn't here. {still.Detail}");
            }
        }

        return new PrerequisiteOutcome(after, failures, path);
    }

    /// <summary>The PATH that finds what was installed, or null when <paramref name="currentPath"/> already does. On
    /// Windows, installers write the PATH to the registry, so it's read back from there as a new shell would, with its
    /// <c>%LOCALAPPDATA%</c>-style entries expanded, then this process's own entries the registry doesn't have. On macOS,
    /// a <c>.pkg</c> adds a folder through <c>/etc/paths.d</c> (Microsoft's .NET writes <c>/etc/paths.d/dotnet</c>), which a
    /// new login shell's <c>path_helper</c> puts on PATH, so its folders this process lacks go at the end. Linux has no
    /// such list to read again: a new shell's other folders come from profile scripts. Elsewhere,
    /// Homebrew's prefix (what its <c>shellenv</c> adds) and <c>~/.local/bin</c> go first when they're there.</summary>
    public static async Task<string?> PathAsync(ITransport transport, TargetInfo target, string? currentPath, CancellationToken ct)
    {
        if (target.Os == TargetOs.Windows)
        {
            var read = await transport.RunAsync(new CommandRequest("powershell",
                ["-NoProfile", "-NonInteractive", "-Command",
                    "[Environment]::ExpandEnvironmentVariables([Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User'))"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
            var fresh = (read.Ok ? read.Stdout.Trim() : "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (fresh.Length == 0)
            {
                return null;
            }

            var own = (currentPath ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var merged = string.Join(';', fresh.Concat(own).Distinct(StringComparer.OrdinalIgnoreCase));
            return string.Equals(merged, currentPath, StringComparison.OrdinalIgnoreCase) ? null : merged;
        }

        var dirs = new List<string>();
        foreach (var brew in ToolLocator.Brew.Skip(1))
        {
            if ((await transport.RunAsync(new CommandRequest(brew, ["--prefix"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false)) is { Ok: true } prefix)
            {
                var root = prefix.Stdout.Trim();
                dirs.AddRange([$"{root}/bin", $"{root}/sbin"]);
                break;
            }
        }

        if ((await transport.RunAsync(new CommandRequest($"{target.HomeDirectory}/.local/bin/chezmoi", ["--version"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false)).Ok)
        {
            dirs.Add($"{target.HomeDirectory}/.local/bin");
        }

        var have = (currentPath ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var add = dirs.Where(d => !have.Contains(d, StringComparer.Ordinal)).ToList();
        var system = target.Os == TargetOs.MacOS ? await PathHelperAsync(transport, ct).ConfigureAwait(false) : [];
        var after = system.Where(d => !have.Contains(d, StringComparer.Ordinal) && !add.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return add.Count == 0 && after.Count == 0 ? null : string.Join(':', [.. add, .. have, .. after]);
    }

    // The folders /etc/paths and /etc/paths.d give a new login shell, as path_helper -s prints them on the line
    // PATH="…"; export PATH; (with this process's own PATH after them, which the caller already has; MANPATH follows).
    private static async Task<IReadOnlyList<string>> PathHelperAsync(ITransport transport, CancellationToken ct)
    {
        const string Start = "PATH=\"";
        var run = await transport.RunAsync(new CommandRequest("/usr/libexec/path_helper", ["-s"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        var line = run.Ok ? run.Stdout.Split('\n').FirstOrDefault(l => l.StartsWith(Start, StringComparison.Ordinal)) : null;
        var end = line?.IndexOf('"', Start.Length) ?? -1;
        return end < 0 ? [] : line![Start.Length..end].Split(':', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Why this user can't install with the Homebrew that's here, or null when they can. <c>brew --version</c> works
    /// for anyone, but installing needs write access to its Cellar (or, before anything is installed, its prefix): a Homebrew
    /// another account installed answers <c>--version</c> and then fails with "Cellar is not writable".</summary>
    internal static async Task<string?> UnwritableBrewAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var prefix = await ToolLocator.RunAsync(transport, ToolLocator.Brew,
            exe => new CommandRequest(exe, ["--prefix"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        if (!prefix.Ok || prefix.Stdout.Trim() is not { Length: > 0 } root)
        {
            return null;
        }

        var writable = await transport.RunAsync(new CommandRequest("/bin/sh",
            ["-c", "test -w \"$1/Cellar\" || { test ! -e \"$1/Cellar\" && test -w \"$1\"; }", "sh", root]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        return writable.Ok ? null
            : $"Homebrew is in {root}, but {target.User} can't write to it, so it can't install anything: another account owns it. "
                + $"Run setup as that account, or make it yours as Homebrew's own message suggests: sudo chown -R {target.User} {root} "
                + "(the other account then can't install with it).";
    }

    /// <summary>Why HermitCrab needs <paramref name="name"/>, in a few words, for the checklist.</summary>
    public static string Purpose(string name) => name switch
    {
        Homebrew => "installs your apps and command-line tools",
        WinGet => "installs your apps",
        Git => "fetches your setup repo",
        Chezmoi => "applies your dotfiles and setup scripts",
        BrewRequirements => "what Homebrew needs to build",
        WingetConfigure => "checks and installs your WinGet packages",
        GitHubCli => "keeps your setup on GitHub",
        _ => "",
    };

    /// <summary>"Homebrew, git and chezmoi".</summary>
    public static string Listed(IEnumerable<string> names) => names.ToList() switch
    {
        [] => "",
        [var one] => one,
        var many => $"{string.Join(", ", many.Take(many.Count - 1))} and {many[^1]}",
    };

    private static Prerequisite Present(string name, string version) => new(name, PrerequisiteState.Present, version, []);

    private static InstallCommand BrewInstall(string formula) => new($"brew install {formula}", ToolLocator.Brew, ["install", formula]);

    // The first line of `--version`, which says the version for each of these; null when it isn't here.
    private static async Task<string?> VersionAsync(ITransport transport, IReadOnlyList<string> candidates, CancellationToken ct)
    {
        var run = await ToolLocator.RunAsync(transport, candidates, exe => new CommandRequest(exe, ["--version"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        return run.Ok ? BackendResults.FirstLine(run.Stdout.Trim() is { Length: > 0 } o ? o : "installed") : null;
    }

    private static string Field(string? osRelease, string key) =>
        (osRelease ?? "").Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..].Trim('"', '\'').ToLowerInvariant() ?? "";
}
