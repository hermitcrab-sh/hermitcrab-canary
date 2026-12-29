using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>What Settings › 1Password finds without asking 1Password anything, and what a check says when a chezmoi
/// template needs 1Password: plain words where to set it up, never chezmoi's error, which can name the vault and item.</summary>
[TestClass]
public sealed class OnePasswordTests
{
    // Shaped as chezmoi 2.x prints a failed template function: the reference, then op's own error.
    private const string SignedOut = "chezmoi: template: dot_gitconfig.tmpl:3:12: executing \"dot_gitconfig.tmpl\" at <onepasswordRead \"op://Private/GitHub/token\">: error calling onepasswordRead: [ERROR] 2026/12/27 10:00:00 You are not currently signed in.";
    private const string NoOp = "chezmoi: template: dot_npmrc.tmpl:1:3: executing \"dot_npmrc.tmpl\" at <onepasswordRead \"op://Work/npm/token\">: exec: \"op\": executable file not found in $PATH";

    private static readonly IReadOnlyList<CatalogItem> Dotfiles =
        BuildCatalog("items: []", ChezmoiManagedParser.Parse(Fixture.Read("chezmoi/managed.txt")));

    private static FakeTransport Installed(bool app = true, OpOnPath op = OpOnPath.Two) =>
        new FakeTransport()
            .Expect("/bin/sh", ["-c"], app ? Results.Ok() : Results.Fail(""))
            .Expect("op", ["--version"], op switch
            {
                OpOnPath.Two => Results.Ok("2.32.0\n"),
                OpOnPath.One => Results.Ok("1.12.4\n"),
                _ => Results.NotStarted(),
            });

    public enum OpOnPath { Two, One, Missing }

    [TestMethod]
    public async Task Finding_it_checks_the_apps_folder_and_ops_version_and_nothing_that_asks_for_access()
    {
        var transport = Installed();

        var found = await OnePassword.FindAsync(transport, transport.Target);

        found.Should().Be(new OnePasswordInstall(true, true, "2.32.0"));
        found.IsComplete.Should().BeTrue();
        transport.Calls.Select(c => c.Executable).Should().Equal("/bin/sh", "op");
        transport.Calls.Where(c => c.Executable == "op").Should().OnlyContain(c => c.Arguments.SequenceEqual(new[] { "--version" }),
            "op vault list, signin or whoami could make 1Password ask for approval");
    }

    [TestMethod]
    public async Task Finding_it_says_what_is_missing_and_an_op_that_isnt_version_2()
    {
        var noApp = Installed(app: false);
        (await OnePassword.FindAsync(noApp, noApp.Target)).Should().Be(new OnePasswordInstall(false, true, "2.32.0"));

        var noOp = Installed(op: OpOnPath.Missing);
        var found = await OnePassword.FindAsync(noOp, noOp.Target);
        found.Should().Be(new OnePasswordInstall(true, false, null));
        found.IsComplete.Should().BeFalse();

        var old = Installed(op: OpOnPath.One);
        (await OnePassword.FindAsync(old, old.Target)).IsComplete.Should().BeFalse("chezmoi needs 1Password CLI 2");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, SessionKind.Ssh, "over SSH")]
    [DataRow(TargetOs.Windows, SessionKind.Headless, "desktop session")]
    [DataRow(TargetOs.Linux, SessionKind.Desktop, "Macs and Windows PCs")]
    public async Task Where_it_cant_be_set_up_nothing_runs_and_it_says_why(TargetOs os, SessionKind session, string why)
    {
        var transport = new FakeTransport();
        var target = transport.Target with { Os = os, Session = session };

        (await OnePassword.FindAsync(transport, target)).Should().Be(new OnePasswordInstall(false, false, null));

        transport.Calls.Should().BeEmpty();
        OnePassword.Unsupported(target).Should().Contain(why);
        OnePassword.Unsupported(transport.Target).Should().BeNull("a Mac's desktop session can set it up");
    }

    [TestMethod]
    [DataRow(SignedOut)]
    [DataRow(NoOp)]
    public async Task A_check_a_template_stopped_says_so_and_where_to_set_it_up_without_chezmois_words(string stderr)
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("status"), Results.Fail(stderr));

        var results = await new ChezmoiBackend().CheckAsync(Dotfiles, Context(transport));

        results.Should().NotBeEmpty().And.OnlyContain(r => r.State == ItemState.CheckFailed && r.NeedsOnePassword && r.Detail == null);
        results.Select(r => r.Summary).Distinct().Should().ContainSingle().Which.Should().Be(
            "A chezmoi template needs 1Password, and chezmoi couldn't use it. Set up 1Password with hermitcrab 1password, or in HermitCrab from Settings › 1Password, then check again.");
    }

    [TestMethod]
    public async Task Over_ssh_the_check_says_to_sign_in_there()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("status"), Results.Fail(SignedOut));
        transport.Target = transport.Target with { Session = SessionKind.Ssh };

        var results = await new ChezmoiBackend().CheckAsync(Dotfiles, Context(transport));

        results.Should().OnlyContain(r => r.NeedsOnePassword
            && r.Summary == "A chezmoi template needs 1Password, and chezmoi couldn't use it. Sign in with op signin on this machine, then check again.");
    }

    [TestMethod]
    public async Task Another_chezmoi_failure_keeps_its_own_words_and_isnt_marked()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("status"), Results.Fail(Fixture.Read("chezmoi/status-no-source.stderr.txt")));

        var results = await new ChezmoiBackend().CheckAsync(Dotfiles, Context(transport));

        results.Should().OnlyContain(r => !r.NeedsOnePassword && r.Summary == "chezmoi: stat /home/tester/nope: no such file or directory");
    }

    [TestMethod]
    public async Task Loading_the_spec_and_rendering_a_file_say_the_same_plain_words()
    {
        var transport = new FakeTransport().Expect(_ => true, Results.Fail(SignedOut));

        var (_, managed) = await ChezmoiBackend.LoadManagedAsync(Context(transport));
        var (_, cat) = await ChezmoiBackend.CatAsync(Context(transport), ".config/mise/config.toml");

        managed.Should().Be(OnePassword.TemplateNeedsIt(transport.Target));
        cat.Should().Be(OnePassword.TemplateNeedsIt(transport.Target));
    }

    [TestMethod]
    public void Only_chezmois_failure_to_use_1password_is_recognised()
    {
        OnePassword.NeededBy(Results.Fail(SignedOut)).Should().BeTrue();
        OnePassword.NeededBy(Results.Fail(NoOp)).Should().BeTrue();
        OnePassword.NeededBy(Results.Fail("chezmoi: template: dot_x.tmpl: <onepasswordDetailsFields \"x\">: bad")).Should().BeTrue();
        OnePassword.NeededBy(Results.Fail("chezmoi: stat /home/tester/nope: no such file or directory")).Should().BeFalse();
        OnePassword.NeededBy(Results.Ok("error calling onepassword")).Should().BeFalse("it worked");
        OnePassword.NeededBy(Results.NotStarted("exec: \"op\"")).Should().BeFalse("chezmoi itself didn't start");
    }
}
