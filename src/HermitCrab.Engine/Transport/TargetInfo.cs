namespace HermitCrab.Engine.Transport;

/// <summary>The OS families a spec item can name in its <c>os</c> list.</summary>
public enum TargetOs
{
    MacOS,
    Windows,
    Linux,
}

/// <summary>What kind of session the engine is running in on the target. It decides whether items marked
/// <c>session: local</c> can be checked at all — <c>defaults</c> for GUI apps, <c>mas</c>, anything behind
/// macOS privacy permissions — or must report "can't check here" instead of a false failure.</summary>
public enum SessionKind
{
    /// <summary>A logged-in desktop session (macOS Aqua, an interactive Windows session, a Linux display).</summary>
    Desktop,

    /// <summary>Logged in over SSH. A desktop may exist on the box, but this session can't reach it reliably.</summary>
    Ssh,

    /// <summary>No desktop at all: a service, a daemon, a bare console.</summary>
    Headless,
}

/// <summary>A target machine, described.</summary>
/// <param name="Os">Family — what spec items' <c>os</c> lists are matched against.</param>
/// <param name="OsName">The human name and build, e.g. "macOS 26.0 (build 25A354)".</param>
/// <param name="Arch">The OS's architecture, lower-case (<c>arm64</c>, <c>x64</c>).</param>
/// <param name="Hostname">The machine's own name for itself — the source of its <c>fleet/&lt;hostname&gt;.yaml</c>.
/// On macOS this is the LocalHostName, which, unlike <c>gethostname</c>, doesn't change with the network.</param>
/// <param name="User">The account the engine runs as (<c>DOMAIN\user</c> on a domain-joined Windows box).</param>
/// <param name="HomeDirectory">That account's home directory on the target.</param>
/// <param name="Session">See <see cref="SessionKind"/>.</param>
/// <param name="SessionDetail">The evidence behind <paramref name="Session"/>, in a sentence — what a "can't
/// check here" explains itself with.</param>
public sealed record TargetInfo(
    TargetOs Os,
    string OsName,
    string Arch,
    string Hostname,
    string User,
    string HomeDirectory,
    SessionKind Session,
    string SessionDetail)
{
    /// <summary>A directory on the target for a command's output file (<c>winget export</c> writes only to a file).</summary>
    public string TempDirectory { get; init; } = "";

    /// <summary>Windows: the engine runs with an administrator's elevated token, so an installer that needs one (an MSI
    /// installed per machine) can run without asking. Null where that isn't known, which counts as not.</summary>
    public bool? IsElevated { get; init; }

    /// <summary>Items marked <c>session: local</c> can be checked and fixed only when this is true.</summary>
    public bool HasDesktopSession => Session == SessionKind.Desktop;
}
