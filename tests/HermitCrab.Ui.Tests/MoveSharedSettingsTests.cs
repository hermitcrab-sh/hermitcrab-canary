using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Settings' "Move shared packages to a profile": only on a repo with profiles and a package in a shared file,
/// one of the repo's profiles (this machine's by default), what moves where and a yes or no on it, no being the default.</summary>
[TestClass]
public sealed class MoveSharedSettingsTests
{
    private static readonly IReadOnlyList<BackendStatus> Found = [new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi")];

    private static MoveSharedPlan Plan(string profile) => new(profile, [], [],
        [$"2 package(s) from Brewfile to Brewfile.{profile}, and Brewfile is deleted, with nothing left in it"], 2);

    private sealed class Host
    {
        public List<string> Planned { get; } = [];
        public List<MoveSharedPlan> Moved { get; } = [];
        public Func<string, MoveSharedPlan> MakePlan { get; set; } = Plan;
    }

    private static async Task<(ShellViewModel Shell, Host Host)> OnMoveRow()
    {
        var host = new Host();
        var rig = StatusRig.Build(profile: "home", repoProfiles: ["home", "work"]);
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
            PlanMoveShared = p =>
            {
                host.Planned.Add(p);
                return Task.FromResult(host.MakePlan(p));
            },
            MoveShared = plan =>
            {
                host.Moved.Add(plan);
                return Task.CompletedTask;
            },
        };
        shell.Settings!.MoveShared = shell.AskMoveSharedAsync;
        await shell.HandleKeyAsync(KeyPress.Of(','));
        shell.Settings.Selected = shell.Settings.Rows.Single(r => r.Label == SettingsViewModel.MoveSharedLabel);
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
        await shell.Settings!.SharedMoving;
    }

    [TestMethod]
    public void The_row_shows_only_with_profiles_and_a_shared_package()
    {
        Rows(StatusRig.Build(profile: "home", repoProfiles: ["home"])).Should().Contain(SettingsViewModel.MoveSharedLabel);
        Rows(StatusRig.Build()).Should().NotContain(SettingsViewModel.MoveSharedLabel, "a repo without profiles has nowhere to move them");
        var inProfile = StatusRig.Git with { Native = StatusRig.Git.Native! with { File = "Brewfile.home" } };
        Rows(StatusRig.Build(profile: "home", repoProfiles: ["home"], items: [StatusRig.Zshrc, inProfile]))
            .Should().NotContain(SettingsViewModel.MoveSharedLabel, "nothing is shared");
        var toolchain = new CatalogItem(StatusRig.Git.Item with { Kind = ItemKind.Toolchain }, StatusRig.Git.Native);
        Rows(StatusRig.Build(profile: "home", repoProfiles: ["home"], items: [StatusRig.Zshrc, toolchain]))
            .Should().NotContain(SettingsViewModel.MoveSharedLabel, "a toolchain in the shared file isn't a package the move takes");

        static IEnumerable<string> Rows(StatusRig.Rig rig) =>
            new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)).Rows.Select(r => r.Label);
    }

    [TestMethod]
    public async Task Enter_alone_names_this_machines_profile_and_asks_first_saying_what_moves()
    {
        var (shell, host) = await OnMoveRow();
        shell.Settings!.Selected.Placeholder.Should().Be("home, or type another profile");

        await Name(shell, "");

        host.Planned.Should().Equal("home");
        shell.Overlay.Should().Be(Overlay.Question);
        var question = shell.Question!;
        question.Title.Should().Be("Move 2 shared package(s) into the home profile?");
        question.Yes.Should().Be("move");
        question.ShowsDetails.Should().BeTrue("which files change, and that one is deleted, shows before the yes");
        question.Details.Should().StartWith("2 package(s) from Brewfile to Brewfile.home, and Brewfile is deleted, with nothing left in it");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        host.Moved.Should().BeEmpty("↵ is no");
    }

    [TestMethod]
    public async Task Yes_hands_the_plan_to_the_host()
    {
        var (shell, host) = await OnMoveRow();
        await Name(shell, "work");

        await shell.HandleKeyAsync(KeyPress.Of('y'));

        host.Moved.Select(p => p.Profile).Should().Equal("work");
        shell.Overlay.Should().Be(Overlay.None);
    }

    [TestMethod]
    public async Task A_name_the_repo_hasnt_got_is_refused_before_anything_is_worked_out()
    {
        var (shell, host) = await OnMoveRow();

        await Name(shell, "gaming");

        host.Planned.Should().BeEmpty();
        shell.Question.Should().BeNull();
        shell.Status.Message.Should().Be("gaming isn't one of the repo's profiles (home, work). Nothing changed.");
    }

    [TestMethod]
    public async Task A_refused_plan_says_why_and_asks_nothing()
    {
        var (shell, host) = await OnMoveRow();
        host.MakePlan = p => new MoveSharedPlan(p, [], [], [], 0, "jq is already in Brewfile.home. Nothing changed.");

        await Name(shell, "");

        shell.Question.Should().BeNull();
        shell.Status.Message.Should().Be("jq is already in Brewfile.home. Nothing changed.");
    }
}
