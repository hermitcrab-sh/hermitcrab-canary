using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Settings' "Enable profiles": only on a repo with no profile question, a name (standard by default), what
/// it will write and a yes or no on it, no being the default.</summary>
[TestClass]
public sealed class EnableProfilesSettingsTests
{
    private static readonly IReadOnlyList<BackendStatus> Found = [new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi")];

    private static EnableProfilesPlan Plan(string profile) => new(profile, ".chezmoi.toml.tmpl", null,
        "the template", "/Users/tester/.config/chezmoi/chezmoi.toml", true,
        ["+ {{- $profile := promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"" + profile + "\") }}", "+     profile = {{ $profile | quote }}"],
        [], ["email = \"me@example.com\""]);

    private sealed class Host
    {
        public List<string> Planned { get; } = [];
        public List<EnableProfilesPlan> Enabled { get; } = [];
        public Func<string, EnableProfilesPlan> MakePlan { get; set; } = Plan;
    }

    /// <summary>Settings on "Enable profiles", for a machine whose chezmoi config has <paramref name="profile"/> (or none)
    /// in a repo whose template asks no question.</summary>
    private static async Task<(ShellViewModel Shell, Host Host)> OnEnableRow(string? profile = null)
    {
        var host = new Host();
        var rig = StatusRig.Build(profile: profile);
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
            PlanEnableProfiles = p =>
            {
                host.Planned.Add(p);
                return Task.FromResult(host.MakePlan(p));
            },
            EnableProfiles = plan =>
            {
                host.Enabled.Add(plan);
                return Task.CompletedTask;
            },
        };
        shell.Settings!.EnableProfiles = shell.AskEnableProfilesAsync;
        await shell.HandleKeyAsync(KeyPress.Of(','));
        shell.Settings.Selected = shell.Settings.Rows.Single(r => r.Label == SettingsViewModel.EnableProfilesLabel);
        return (shell, host);
    }

    private static async Task Name(ShellViewModel shell, string text)
    {
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        foreach (var c in text)
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await shell.Settings!.ProfilesEnabling;
    }

    [TestMethod]
    public void The_row_shows_only_on_a_repo_without_a_profile_question()
    {
        Rows(StatusRig.Build()).Should().Contain(SettingsViewModel.EnableProfilesLabel).And.NotContain("Add a profile");
        Rows(StatusRig.Build(profile: "work")).Should().Contain(SettingsViewModel.EnableProfilesLabel, "a profile set by hand in chezmoi's config has no question yet");
        Rows(StatusRig.Build(profile: "standard", repoProfiles: ["standard"])).Should().NotContain(SettingsViewModel.EnableProfilesLabel).And.Contain("Add a profile");

        static IEnumerable<string> Rows(StatusRig.Rig rig) =>
            new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)).Rows.Select(r => r.Label);
    }

    [TestMethod]
    public async Task Enter_alone_names_this_machine_standard_and_asks_first_saying_what_it_writes()
    {
        var (shell, host) = await OnEnableRow();
        shell.Settings!.Selected.Placeholder.Should().Be("standard, or type another name");

        await Name(shell, "");

        host.Planned.Should().Equal("standard");
        shell.Overlay.Should().Be(Overlay.Question);
        var question = shell.Question!;
        question.Title.Should().Be("Enable profiles, with this machine as standard?");
        question.What.Should().Be("Makes .chezmoi.toml.tmpl from your chezmoi config, plus the profile question.");
        question.Yes.Should().Be("enable");
        question.Footer.Should().Be("Backs up /Users/tester/.config/chezmoi/chezmoi.toml first; chezmoi init writes it again. Installs nothing.");
        question.Commands.Should().Equal("chezmoi init --promptChoice \"Which profile is this machine=standard\"");
        question.Details.Should().ContainInOrder(
            ".chezmoi.toml.tmpl, against /Users/tester/.config/chezmoi/chezmoi.toml:",
            "  + {{- $profile := promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"standard\") }}",
            "  +     profile = {{ $profile | quote }}",
            "  email = \"me@example.com\"");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        host.Enabled.Should().BeEmpty("↵ is no");
        shell.Status.Message.Should().Be("Nothing changed.");
    }

    [TestMethod]
    public async Task Yes_hands_the_plan_to_the_host_which_loads_the_repo_again()
    {
        var (shell, host) = await OnEnableRow();
        await Name(shell, "work");

        await shell.HandleKeyAsync(KeyPress.Of('y'));

        host.Enabled.Select(p => p.Profile).Should().Equal("work");
        shell.Overlay.Should().Be(Overlay.None);
    }

    /// <summary>A profile already set by hand in chezmoi's config is offered, so turning profiles on keeps it.</summary>
    [TestMethod]
    public async Task A_profile_chezmoi_has_already_is_the_default()
    {
        var (shell, host) = await OnEnableRow(profile: "work");
        shell.Settings!.Selected.Placeholder.Should().Be("work, or type another name");

        await Name(shell, "");

        host.Planned.Should().Equal("work");
    }

    [TestMethod]
    [DataRow("my work")]
    [DataRow("-work")]
    [DataRow("a,b")]
    public async Task A_name_that_cant_be_a_profile_is_refused_before_anything_is_worked_out(string name)
    {
        var (shell, host) = await OnEnableRow();

        await Name(shell, name);

        host.Planned.Should().BeEmpty();
        shell.Question.Should().BeNull();
        shell.Status.Message.Should().EndWith("can't be a profile: use letters, digits, dots, dashes and underscores, starting with a letter or digit. Nothing changed.");
    }

    [TestMethod]
    public async Task A_refusal_says_why_and_asks_nothing()
    {
        var (shell, host) = await OnEnableRow();
        host.MakePlan = p => EnableProfilesPlan.Refused(p, ".chezmoi.toml.tmpl sets its data inside a template condition or loop, so HermitCrab can't add to it for every machine. HermitCrab changed nothing; add the question by hand, as the docs show.");

        await Name(shell, "");

        shell.Question.Should().BeNull();
        shell.Status.Message.Should().StartWith(".chezmoi.toml.tmpl sets its data inside a template condition").And.EndWith("as the docs show.");
        host.Enabled.Should().BeEmpty();
    }
}
