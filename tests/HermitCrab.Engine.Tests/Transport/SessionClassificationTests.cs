using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Transport.LocalTargetProbe;

namespace HermitCrab.Engine.Tests.Transport;

[TestClass]
public sealed class SessionClassificationTests
{
    [TestMethod]
    public void Ssh_wins_over_a_desktop_on_every_os()
    {
        ClassifySession(new SessionProbe(IsMacOS: true, SshConnection: true, SessionManager: "Aqua")).Kind
            .Should().Be(SessionKind.Ssh);
        ClassifySession(new SessionProbe(IsWindows: true, SshConnection: true, WindowsSessionId: 1)).Kind
            .Should().Be(SessionKind.Ssh);
        ClassifySession(new SessionProbe(SshConnection: true, HasDisplay: true)).Kind
            .Should().Be(SessionKind.Ssh);
    }

    [TestMethod]
    public void Mac_is_a_desktop_only_in_an_aqua_session()
    {
        ClassifySession(new SessionProbe(IsMacOS: true, SessionManager: "Aqua")).Kind.Should().Be(SessionKind.Desktop);

        var background = ClassifySession(new SessionProbe(IsMacOS: true, SessionManager: "Background", HasTty: true));
        background.Kind.Should().Be(SessionKind.Headless);
        background.Detail.Should().Contain("Background");

        // No answer from launchctl is not evidence of a desktop.
        ClassifySession(new SessionProbe(IsMacOS: true, HasTty: true)).Kind.Should().Be(SessionKind.Headless);
    }

    /// <summary>A scheduled task run whether or not the user is signed in, or remote management, can have a session of its
    /// own and a window station, but its token lacks INTERACTIVE (S-1-5-4): nobody is at its desktop, which
    /// <c>session: local</c> items need.</summary>
    [TestMethod]
    public void A_windows_logon_that_isnt_interactive_is_headless_even_with_a_session_and_a_station()
    {
        var batch = ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 2, InteractiveLogon: false));
        batch.Kind.Should().Be(SessionKind.Headless);
        batch.Detail.Should().Be("A Windows logon that isn't interactive (a service, a scheduled task or remote management), so nobody is signed in at its desktop.");

        ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 2, InteractiveLogon: true)).Kind.Should().Be(SessionKind.Desktop);
        ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 2)).Kind
            .Should().Be(SessionKind.Desktop, "a token that couldn't be read leaves the other signals to decide, as before");
    }

    [TestMethod]
    public void Windows_session_zero_and_non_interactive_stations_are_headless()
    {
        ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 0)).Kind.Should().Be(SessionKind.Headless);
        ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 2, UserInteractive: false)).Kind
            .Should().Be(SessionKind.Headless);

        var desktop = ClassifySession(new SessionProbe(IsWindows: true, WindowsSessionId: 2));
        desktop.Kind.Should().Be(SessionKind.Desktop);
        desktop.Detail.Should().Contain("session 2");
    }

    [TestMethod]
    public void Linux_needs_a_display_and_a_bare_terminal_is_not_one()
    {
        ClassifySession(new SessionProbe(HasDisplay: true)).Kind.Should().Be(SessionKind.Desktop);
        ClassifySession(new SessionProbe(HasTty: true)).Kind.Should().Be(SessionKind.Headless);
        ClassifySession(new SessionProbe(SessionManager: "systemd")).Detail.Should().Contain("systemd");
    }

    [TestMethod]
    public void Home_is_whatever_chezmoi_will_use()
    {
        // Windows: chezmoi follows %USERPROFILE%, so HermitCrab must too, even when it differs from the OS's answer.
        ResolveHome(isWindows: true, userProfile: @"C:\scratch\home", home: "/ignored", osProfile: @"C:\Users\sam")
            .Should().Be(@"C:\scratch\home");
        ResolveHome(isWindows: true, userProfile: null, home: "/ignored", osProfile: @"C:\Users\sam")
            .Should().Be(@"C:\Users\sam");

        // Elsewhere: $HOME.
        ResolveHome(isWindows: false, userProfile: @"C:\ignored", home: "/tmp/scratch/home", osProfile: "/Users/sam")
            .Should().Be("/tmp/scratch/home");
        ResolveHome(isWindows: false, userProfile: null, home: "", osProfile: "/Users/sam")
            .Should().Be("/Users/sam");
    }

    [TestMethod]
    public async Task Local_transport_describes_this_machine()
    {
        var target = await new LocalTransport().DescribeAsync();

        var expectedOs = OperatingSystem.IsWindows() ? TargetOs.Windows
            : OperatingSystem.IsMacOS() ? TargetOs.MacOS
            : TargetOs.Linux;
        target.Os.Should().Be(expectedOs);
        target.Hostname.Should().NotBeNullOrWhiteSpace();
        target.HomeDirectory.Should().Be(ResolveHome(
            OperatingSystem.IsWindows(),
            Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetEnvironmentVariable("HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        target.SessionDetail.Should().NotBeNullOrWhiteSpace();
    }
}
