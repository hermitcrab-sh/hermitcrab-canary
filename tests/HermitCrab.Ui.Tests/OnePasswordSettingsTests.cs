using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Settings › 1Password: what's installed, found without asking 1Password anything, and ↵ (or i while something
/// is missing) to start the guided setup through the <c>setup.1password</c> command and its wait for a running check.
/// Where it can't be set up the row says why and no key does anything. And the Enter menu of an item a template's
/// 1Password stopped.</summary>
[TestClass]
public sealed class OnePasswordSettingsTests
{
    private static readonly IReadOnlyList<BackendStatus> Backends =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
        new("mise", true, "2026.12.0", "/opt/homebrew/bin/mise"),
    ];

    private static readonly OnePasswordInstall Both = new(true, true, "2.32.0");

    private sealed class Rig
    {
        public required StatusRig.Rig Machine { get; init; }

        public ShellViewModel Shell { get; set; } = null!;

        public int SetUps { get; set; }

        public int Looks { get; set; }

        public SettingsViewModel Settings => Shell.Settings!;

        public SettingRow? Row => Settings.Rows.SingleOrDefault(r => r.Label == SettingsViewModel.OnePasswordLabel);

        public void SelectRow() => Settings.Selected = Row!;

        public Task Press(KeyPress key) => Shell.HandleKeyAsync(key);

        public IEnumerable<(string Key, string Label)> Hints => Shell.Hints(Shell.Layout);
    }

    private static async Task<Rig> Build(OnePasswordInstall? found = null, string? unsupported = null, bool hostCanSetUp = true,
        Func<StatusRig.Rig, Func<CancellationToken, Task<OnePasswordInstall>>>? find = null, bool withRow = true, bool openSettings = true,
        string? needsOnePassword = null)
    {
        var machine = StatusRig.Build();
        if (needsOnePassword is not null)
        {
            machine.Backend.NeedOnePassword.Add(needsOnePassword);
        }

        await machine.Status.CheckAsync();
        var rig = new Rig { Machine = machine };
        rig.Shell = new ShellViewModel(machine.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", machine.Status, _ => Task.FromResult(Backends))
            {
                FindOnePassword = !withRow ? null : find?.Invoke(machine) ?? (_ =>
                {
                    rig.Looks++;
                    return Task.FromResult(found ?? Both);
                }),
                OnePasswordUnsupported = unsupported,
            },
            SetUpOnePassword = hostCanSetUp ? () => rig.SetUps++ : null,
        };
        if (openSettings)
        {
            await rig.Press(KeyPress.Of(','));
        }

        return rig;
    }

    [TestMethod]
    public async Task With_both_installed_the_row_has_ops_version_says_access_wasnt_checked_and_enter_sets_up()
    {
        var rig = await Build();

        rig.Settings.Sections.Should().Equal("Backends", "1Password", "General");
        rig.Settings.Rows.IndexOf(rig.Row!).Should().Be(Backends.Count, "it comes right after the backends");
        rig.Row!.Section.Should().Be(SettingsViewModel.OnePasswordSection);
        rig.Row.Kind.Should().Be(SettingKind.Tool);
        rig.Row.Version.Should().Be("2.32.0");
        rig.Row.State.Should().Be("app and op installed · access not checked");
        rig.Row.IsMissing.Should().BeFalse();
        rig.Row.Help.Should().Contain("are installed").And.Contain("isn't checked here").And.Contain("↵ starts the guided setup")
            .And.NotContain("(or i)");

        rig.SelectRow();
        rig.Hints.Should().Contain(("↵", "set up 1Password")).And.NotContain(("i", "install")).And.NotContain(("␣", "toggle"));

        await rig.Press(KeyPress.Of(' '));
        await rig.Press(KeyPress.Of('i'));
        rig.SetUps.Should().Be(0, "␣ has nothing to toggle, and nothing is missing for i to install");

        await rig.Press(KeyPress.Named(KeyName.Enter));
        rig.SetUps.Should().Be(1);
        rig.Settings.Rows.Where(r => r.IsBackend).Select(r => r.Label).Should().Equal(["chezmoi", "brew", "winget", "mise"],
            "1Password isn't a backend");
    }

    [TestMethod]
    [DataRow(false, true, "app missing · op installed", "The 1Password app isn't installed.")]
    [DataRow(true, false, "app installed · op missing", "The 1Password CLI, op, isn't installed.")]
    [DataRow(false, false, "app and op missing", "The 1Password app and its CLI, op, aren't installed.")]
    public async Task With_one_missing_the_row_says_which_and_i_installs_as_enter_does(bool app, bool cli, string state, string help)
    {
        var rig = await Build(new OnePasswordInstall(app, cli, cli ? "2.32.0" : null));

        rig.Row!.State.Should().Be(state);
        rig.Row.IsMissing.Should().BeTrue();
        rig.Row.Version.Should().Be(cli ? "2.32.0" : null);
        rig.Row.Help.Should().StartWith(help).And.Contain("(or i)").And.Contain("through Homebrew, after asking");

        rig.SelectRow();
        rig.Settings.OnePasswordMissing.Should().BeTrue();
        rig.Hints.Should().Contain(("↵", "set up 1Password")).And.Contain(("i", "install"));

        await rig.Press(KeyPress.Of('i'));
        rig.SetUps.Should().Be(1);
        await rig.Press(KeyPress.Named(KeyName.Enter));
        rig.SetUps.Should().Be(2);
    }

    [TestMethod]
    public async Task An_op_that_isnt_version_2_is_named_on_the_row()
    {
        var rig = await Build(new OnePasswordInstall(true, true, "1.12.4"));

        rig.Row!.State.Should().Be("app installed · op isn't 1Password CLI 2");
        rig.Row.Help.Should().StartWith("op on PATH says 1.12.4 to --version; chezmoi needs 1Password CLI 2.");
    }

    [TestMethod]
    public async Task Where_it_cant_be_set_up_the_row_says_why_looks_for_nothing_and_no_key_does_anything()
    {
        const string Why = "HermitCrab can't set up 1Password over SSH: the desktop app has to approve access at the computer itself.";
        var rig = await Build(unsupported: Why, hostCanSetUp: false);

        rig.Looks.Should().Be(0);
        rig.Row!.State.Should().Be("can't set up here");
        rig.Row.Help.Should().Be(Why);
        rig.Row.CanSetUp.Should().BeFalse();

        rig.SelectRow();
        rig.Settings.OnOnePassword.Should().BeFalse();
        rig.Shell.CanSetUpOnePasswordHere.Should().BeFalse();
        rig.Hints.Select(h => h.Key).Should().NotContain("↵").And.NotContain("␣").And.NotContain("i");

        var before = rig.Shell.Status.Message;
        await rig.Press(KeyPress.Named(KeyName.Enter));
        await rig.Press(KeyPress.Of('i'));
        await rig.Press(KeyPress.Of(' '));
        rig.SetUps.Should().Be(0);
        rig.Shell.Status.Message.Should().Be(before, "nothing was offered, so nothing is refused");
        rig.Shell.View.Should().Be(ShellView.Settings);
    }

    [TestMethod]
    public async Task While_a_check_or_fix_runs_enter_waits_for_it_as_the_command_does()
    {
        var rig = await Build();
        rig.SelectRow();
        rig.Shell.Status.Find("git")!.IsBusy = true;

        await rig.Press(KeyPress.Named(KeyName.Enter));

        rig.SetUps.Should().Be(0);
        rig.Shell.Status.Message.Should().Be("Wait for the check or fix that's running, then set up 1Password.");

        rig.Shell.Status.Find("git")!.IsBusy = false;
        await rig.Press(KeyPress.Named(KeyName.Enter));
        rig.SetUps.Should().Be(1);
    }

    [TestMethod]
    public async Task Opening_settings_runs_op_version_and_the_app_check_once_and_never_an_access_check()
    {
        var rig = await Build(openSettings: false,
            find: machine => ct => OnePassword.FindAsync(machine.Transport, machine.Transport.Target, ct));
        rig.Machine.Transport
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["--version"], Results.Ok("2.32.0\n"));

        await rig.Press(KeyPress.Of(','));
        await rig.Press(KeyPress.Named(KeyName.Escape));
        await rig.Press(KeyPress.Of(','));

        rig.Row!.State.Should().Be("app and op installed · access not checked");
        var op = rig.Machine.Transport.Calls.Where(c => c.Executable == "op").ToList();
        op.Should().ContainSingle("Settings looks once, when it first opens").Which.Arguments.Should().Equal("--version");
        rig.SetUps.Should().Be(0, "only ↵ on the row starts the setup, which is what checks access");
    }

    [TestMethod]
    public async Task Without_a_finder_there_is_no_row_and_the_sections_are_as_before()
    {
        var rig = await Build(withRow: false);

        rig.Row.Should().BeNull();
        rig.Settings.Sections.Should().Equal("Backends", "General");
    }

    [TestMethod]
    public async Task An_item_a_template_needs_1password_for_offers_the_setup_in_its_enter_menu()
    {
        var rig = await Build(needsOnePassword: ".zshrc", openSettings: false);
        var zshrc = rig.Shell.Status.Find(".zshrc")!;

        var action = rig.Shell.ActionsFor(zshrc).Should().Contain(a => a.Key == "p").Which;
        action.Label.Should().Be("Set up 1Password · a template here needs it");
        rig.Shell.ActionsFor(zshrc)[0].Key.Should().Be("p", "it's what the item waits on, so it comes first");
        rig.Shell.ActionsFor(rig.Shell.Status.Find("caps-to-escape")!).Should().NotContain(a => a.Key == "p");

        rig.Shell.Status.Select(zshrc);
        await rig.Press(KeyPress.Named(KeyName.Enter));
        rig.Shell.Overlay.Should().Be(Overlay.Menu);
        await rig.Press(KeyPress.Of('p'));
        rig.SetUps.Should().Be(1);

        var cant = await Build(needsOnePassword: ".zshrc", openSettings: false, hostCanSetUp: false);
        cant.Shell.ActionsFor(cant.Shell.Status.Find(".zshrc")!).Should().NotContain(a => a.Key == "p", "the host can't set it up here");
    }
}
