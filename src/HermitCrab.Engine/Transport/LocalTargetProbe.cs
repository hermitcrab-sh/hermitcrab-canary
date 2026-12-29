// Adapted from Tweed.Runner.MachineFacts (Tweed, (c) John Campion Jr). Changes: an SSH login is its own
// session kind, the hostname is part of the answer, and probes run through CliRunner asynchronously.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Transport;

/// <summary>
/// Describes the machine HermitCrab is running on. The OS-reading half (<see cref="DescribeAsync"/>) can only
/// be exercised on the box it runs on; the deciding half (<see cref="ClassifySession"/>) is a pure function over
/// a <see cref="SessionProbe"/>, so every branch is pinned by a test regardless of which OS CI runs on.
/// </summary>
internal static class LocalTargetProbe
{
    /// <summary>The raw signals a session verdict is made from.</summary>
    /// <param name="IsWindows">Windows and unix answer this question with different evidence.</param>
    /// <param name="IsMacOS">Only macOS has <c>launchctl managername</c> to ask.</param>
    /// <param name="SshConnection">An SSH login is under way (<c>SSH_CONNECTION</c>, <c>SSH_CLIENT</c> or
    /// <c>SSH_TTY</c> is set). Windows OpenSSH sets these too.</param>
    /// <param name="WindowsSessionId">The process's Terminal Services session; 0 is the services session.</param>
    /// <param name="UserInteractive">.NET's verdict — false on Windows means no interactive window station.</param>
    /// <param name="SessionManager">macOS <c>launchctl managername</c>: <c>Aqua</c> is a logged-in desktop,
    /// <c>Background</c>/<c>System</c> a daemon or SSH login. Or <c>systemd</c> when it launched us.</param>
    /// <param name="HasDisplay">Linux: <c>DISPLAY</c> or <c>WAYLAND_DISPLAY</c> is set.</param>
    /// <param name="HasTty">A terminal is attached — evidence for the detail line, never for a desktop.</param>
    /// <param name="InteractiveLogon">Windows: the process token carries the INTERACTIVE group (S-1-5-4), which every
    /// interactive logon, at the console or over Remote Desktop, has, and a service, batch (a scheduled task run whether
    /// or not the user is signed in) or network logon (remote management, SSH) doesn't. Null when it couldn't be read.</param>
    internal sealed record SessionProbe(
        bool IsWindows = false,
        bool IsMacOS = false,
        bool SshConnection = false,
        int? WindowsSessionId = null,
        bool UserInteractive = true,
        string? SessionManager = null,
        bool HasDisplay = false,
        bool HasTty = false,
        bool? InteractiveLogon = null);

    /// <summary>
    /// The session verdict plus the evidence for it. Pure — no OS calls.
    ///
    /// The bias is conservative: <see cref="SessionKind.Desktop"/> is claimed only on positive evidence,
    /// because the costs are asymmetric. Wrongly claiming a desktop turns a <c>session: local</c> item into a
    /// false "drifted"; wrongly denying one only makes it say "can't check here", which is honest about what
    /// HermitCrab couldn't verify.
    /// </summary>
    internal static (SessionKind Kind, string Detail) ClassifySession(SessionProbe probe)
    {
        // First, on every OS: an SSH login can't reach the desktop even when one exists on the box (macOS
        // reports it as a Background session; Windows OpenSSH runs in a non-interactive station).
        if (probe.SshConnection)
        {
            return (SessionKind.Ssh,
                "Logged in over SSH. Items that need a desktop session can't be checked from here.");
        }

        if (probe.IsWindows)
        {
            if (probe.WindowsSessionId == 0)
            {
                return (SessionKind.Headless,
                    "Windows session 0, the services session, which has no desktop.");
            }

            if (!probe.UserInteractive)
            {
                return (SessionKind.Headless,
                    "Non-interactive Windows session with no window station.");
            }

            // A session with a window station can still belong to a logon nobody is signed in to: a scheduled task run
            // whether or not the user is signed in, or remote management. Nobody is at its desktop, which `session: local`
            // items need.
            if (probe.InteractiveLogon == false)
            {
                return (SessionKind.Headless,
                    "A Windows logon that isn't interactive (a service, a scheduled task or remote management), so nobody is signed in at its desktop.");
            }

            return (SessionKind.Desktop,
                probe.WindowsSessionId is { } id
                    ? $"Windows session {id}, a logged-in interactive session."
                    : "Interactive Windows session.");
        }

        if (probe.IsMacOS)
        {
            if (string.Equals(probe.SessionManager, MacAquaManager, StringComparison.OrdinalIgnoreCase))
            {
                return (SessionKind.Desktop, "macOS Aqua session, a logged-in desktop session.");
            }

            return (SessionKind.Headless, probe.SessionManager is { Length: > 0 } manager
                ? $"Launched by {manager}, not a desktop session."
                : "macOS didn't report a desktop session (launchctl managername gave no answer).");
        }

        if (probe.HasDisplay)
        {
            return (SessionKind.Desktop, "A Linux display session (DISPLAY or WAYLAND_DISPLAY is set).");
        }

        return (SessionKind.Headless, probe.SessionManager is { Length: > 0 } launcher
            ? $"Launched by {launcher}, with no display session."
            : probe.HasTty
                ? "A terminal with no display session."
                : "No terminal and no display session.");
    }

    /// <summary>What <c>launchctl managername</c> prints inside a logged-in macOS desktop session.</summary>
    private const string MacAquaManager = "Aqua";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Probe this machine. Never throws: every probe has a fallback.</summary>
    internal static async Task<TargetInfo> DescribeAsync(CancellationToken ct)
    {
        var os = OperatingSystem.IsWindows() ? TargetOs.Windows
            : OperatingSystem.IsMacOS() ? TargetOs.MacOS
            : TargetOs.Linux;
        var (kind, detail) = ClassifySession(await ProbeSessionAsync(ct).ConfigureAwait(false));

        return new TargetInfo(
            Os: os,
            OsName: await DetectOsNameAsync(ct).ConfigureAwait(false),
            Arch: RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            Hostname: await DetectHostnameAsync(ct).ConfigureAwait(false),
            User: DetectUser(),
            HomeDirectory: ResolveHome(
                OperatingSystem.IsWindows(),
                Environment.GetEnvironmentVariable("USERPROFILE"),
                Environment.GetEnvironmentVariable("HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            Session: kind,
            SessionDetail: detail)
        {
            TempDirectory = Path.GetTempPath(),
            IsElevated = OperatingSystem.IsWindows() ? IsElevated() : null,
        };
    }

    /// <summary>
    /// The home directory chezmoi will use, because every dotfile path and fix target is relative to it.
    /// chezmoi (Go's <c>os.UserHomeDir</c>) reads <c>%USERPROFILE%</c> on Windows and <c>$HOME</c> elsewhere.
    /// .NET's <c>SpecialFolder.UserProfile</c> agrees on unix but on Windows asks the shell for the profile
    /// folder and ignores the variable, so with <c>USERPROFILE</c> pointed elsewhere the two would disagree and
    /// a fix would aim at a different home than the one checked. The OS's answer is the fallback when the
    /// variable is unset.
    /// </summary>
    internal static string ResolveHome(bool isWindows, string? userProfile, string? home, string osProfile)
    {
        var fromEnvironment = isWindows ? userProfile : home;
        return fromEnvironment is { Length: > 0 } ? fromEnvironment : osProfile;
    }

    // ── Session ──────────────────────────────────────────────────────────────────────────────────────

    private static async Task<SessionProbe> ProbeSessionAsync(CancellationToken ct)
    {
        var ssh = HasEnv("SSH_CONNECTION") || HasEnv("SSH_CLIENT") || HasEnv("SSH_TTY");

        if (OperatingSystem.IsWindows())
        {
            int? session = null;
            try { session = Process.GetCurrentProcess().SessionId; } catch { /* unreadable — fall back to UserInteractive */ }
            return new SessionProbe(IsWindows: true, SshConnection: ssh, WindowsSessionId: session,
                UserInteractive: Environment.UserInteractive, InteractiveLogon: HasInteractiveLogon());
        }

        string? manager = HasEnv("INVOCATION_ID") ? "systemd" : null;
        if (manager is null && OperatingSystem.IsMacOS())
        {
            manager = await RunForOutputAsync("/bin/launchctl", ["managername"], ct).ConfigureAwait(false);
        }

        return new SessionProbe(
            IsMacOS: OperatingSystem.IsMacOS(),
            SshConnection: ssh,
            SessionManager: manager,
            HasDisplay: HasEnv("DISPLAY") || HasEnv("WAYLAND_DISPLAY"),
            HasTty: HasControllingTerminal());
    }

    private static bool HasEnv(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 };

    /// <summary>The process token is an administrator's, elevated: under UAC an administrator's unelevated token isn't in
    /// the role. Null when the token can't be read.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool? IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The INTERACTIVE well-known SID in the process token's groups; null when the token can't be read.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool? HasInteractiveLogon()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return identity.Groups?.Any(g => g.Value == InteractiveSid) ?? null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>INTERACTIVE: "a group that includes all users who log on interactively" (Windows' well-known SIDs).</summary>
    internal const string InteractiveSid = "S-1-5-4";

    private static bool HasControllingTerminal()
    {
        try
        {
            return IsATty(0) == 1 || IsATty(1) == 1;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    // ── Identity ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>macOS: the LocalHostName (the Bonjour name in Sharing settings). <c>gethostname</c> there
    /// follows whatever the current network's DHCP hands out, which would scatter one Mac across several fleet
    /// files. Elsewhere the machine name is already stable.</summary>
    private static async Task<string> DetectHostnameAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsMacOS()
            && await RunForOutputAsync("/usr/sbin/scutil", ["--get", "LocalHostName"], ct).ConfigureAwait(false)
                is { Length: > 0 } local)
        {
            return local;
        }

        return Environment.MachineName;
    }

    private static string DetectUser()
    {
        var user = Environment.UserName;
        if (!OperatingSystem.IsWindows())
        {
            return user;
        }

        var domain = Environment.UserDomainName;
        return string.IsNullOrEmpty(domain) || domain.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? user
            : $@"{domain}\{user}";
    }

    private static async Task<string> DetectOsNameAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsOsName();
            }

            if (OperatingSystem.IsMacOS())
            {
                return await MacOsNameAsync(ct).ConfigureAwait(false);
            }

            return LinuxOsName();
        }
        catch
        {
            return RuntimeInformation.OSDescription;
        }
    }

    /// <summary><c>ProductName</c> + <c>DisplayVersion</c> + <c>CurrentBuild.UBR</c>, as winver shows them.</summary>
    [SupportedOSPlatform("windows")]
    private static string WindowsOsName()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var product = RegString(key, "ProductName");
        var display = RegString(key, "DisplayVersion") ?? RegString(key, "ReleaseId");
        var build = Environment.OSVersion.Version.Build;
        var ubr = RegString(key, "UBR");

        if (product is null or "")
        {
            return RuntimeInformation.OSDescription;
        }

        // Windows 11 never updated ProductName; build 22000 is the 10→11 boundary. Server SKUs keep their name.
        if (build >= 22000 && product.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
        {
            product = product.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
        }

        var version = ubr is { Length: > 0 } ? $"build {build}.{ubr}" : $"build {build}";
        return display is { Length: > 0 } ? $"{product} {display} ({version})" : $"{product} ({version})";
    }

    [SupportedOSPlatform("windows")]
    private static string? RegString(string key, string name) =>
        Microsoft.Win32.Registry.GetValue(key, name, null)?.ToString();

    private static async Task<string> MacOsNameAsync(CancellationToken ct)
    {
        var output = await RunForOutputAsync("/usr/bin/sw_vers", [], ct).ConfigureAwait(false);
        if (output is null or "")
        {
            return RuntimeInformation.OSDescription;
        }

        string? Field(string label) => output
            .Split('\n')
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim().Equals(label, StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1].Trim())
            .FirstOrDefault();

        var product = Field("ProductName") ?? "macOS";
        var version = Field("ProductVersion");
        var build = Field("BuildVersion");
        return (version, build) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{product} {version} (build {build})",
            ({ Length: > 0 }, _) => $"{product} {version}",
            _ => RuntimeInformation.OSDescription,
        };
    }

    private static string LinuxOsName()
    {
        const string path = "/etc/os-release";
        var pretty = File.Exists(path)
            ? File.ReadLines(path)
                .Where(line => line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                .Select(line => line["PRETTY_NAME=".Length..].Trim().Trim('"'))
                .FirstOrDefault()
            : null;

        return pretty is { Length: > 0 }
            ? $"{pretty} (kernel {Environment.OSVersion.Version})"
            : RuntimeInformation.OSDescription;
    }

    // ── Plumbing ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Run a small OS query tool and return its trimmed stdout, or null if it can't answer.</summary>
    private static async Task<string?> RunForOutputAsync(string exe, string[] args, CancellationToken ct)
    {
        var result = await CliRunner.RunAsync(exe, null, args, ct, ProbeTimeout).ConfigureAwait(false);
        return result.Ok ? result.Stdout.Trim() : null;
    }

    [DllImport("libc", EntryPoint = "isatty")]
    private static extern int IsATty(int fd);
}
