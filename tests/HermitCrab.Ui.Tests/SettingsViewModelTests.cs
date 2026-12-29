using HermitCrab.Engine.Backends;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class SettingsViewModelTests
{
    private static readonly IReadOnlyList<BackendStatus> Found =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
    ];

    private static async Task<(ShellViewModel Shell, HermitCrabPreferences Prefs)> Build()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
        };
        return (shell, prefs);
    }

    [TestMethod]
    public async Task Comma_opens_settings_with_the_backends_found_and_escape_goes_back()
    {
        var (shell, _) = await Build();

        await shell.HandleKeyAsync(KeyPress.Of(','));

        shell.View.Should().Be(ShellView.Settings);
        var settings = shell.Settings!;
        settings.Rows.Where(r => r.Kind == SettingKind.Backend).Select(r => r.Label).Should().Equal("chezmoi", "brew", "winget");
        settings.Selected.Label.Should().Be("Group status by", "the selection stays where it was while the backends loaded");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        shell.View.Should().Be(ShellView.Status);
    }

    /// <summary>Turning "show ok items expanded" off closes Ok, which takes a selected Ok item off the list; the
    /// selection then still pointed at it, so the detail and the commands acted on a hidden item (cubic's review of
    /// #6). It moves to Ok's header, as <c>h</c> would.</summary>
    [TestMethod]
    public async Task Closing_ok_from_settings_moves_a_selected_ok_item_to_its_header()
    {
        var rig = StatusRig.Build(options: new StatusOptions(ShowOkExpanded: true));
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        prefs.Status.ShowOkExpanded = true;
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
        };
        var git = rig.Status.Items.Single(i => i.Id == "git");
        rig.Status.Select(git);
        rig.Status.Rows.Should().Contain(git, "Ok is open");

        await shell.HandleKeyAsync(KeyPress.Of(','));
        var settings = shell.Settings!;
        settings.SelectedIndex = settings.Rows.ToList().FindIndex(r => r.Label == "Show ok items expanded");
        await shell.HandleKeyAsync(KeyPress.Of(' '));

        prefs.Status.ShowOkExpanded.Should().BeFalse();
        rig.Status.Rows.Should().NotContain(git, "Ok is closed");
        rig.Status.Selected.Should().BeOfType<GroupViewModel>().Which.Group.Should().Be(DisplayGroup.Ok);
        rig.Status.Rows.Should().Contain(rig.Status.Selected!);
        rig.Status.SelectedItem.Should().BeNull("nothing hidden is selected");
    }

    [TestMethod]
    public async Task Toggles_change_the_preferences_and_apply_to_the_status_screen_at_once()
    {
        var (shell, prefs) = await Build();
        await shell.HandleKeyAsync(KeyPress.Of(','));
        var settings = shell.Settings!;

        settings.SelectedIndex = settings.Rows.ToList().FindIndex(r => r.Label == "Confirm before Fix all");
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        prefs.Status.ConfirmFixAll.Should().BeFalse();
        shell.Status.Options.ConfirmFixAll.Should().BeFalse("Fix all stops asking straight away");

        await shell.HandleKeyAsync(KeyPress.Of('j'));
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        prefs.Status.CommitTicks.Should().BeTrue();
        shell.Status.Options.CommitTicks.Should().BeTrue();

        await shell.HandleKeyAsync(KeyPress.Of('j'));
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        prefs.Status.ShowOkExpanded.Should().BeTrue();
        shell.Status.Groups.Single(g => g.Group == DisplayGroup.Ok).IsExpanded.Should().BeTrue();
    }

    /// <summary>Library updates start on; ␣ turns them off, and off is what's saved.</summary>
    [TestMethod]
    public async Task Library_updates_start_on_and_space_turns_them_off_in_the_saved_preferences()
    {
        var (shell, prefs) = await Build();
        prefs.Status.LibraryUpdates.Should().BeTrue("on by default");
        await shell.HandleKeyAsync(KeyPress.Of(','));
        var settings = shell.Settings!;

        settings.Selected = settings.Rows.Single(r => r.Label == SettingsViewModel.LibraryUpdatesLabel);
        settings.Selected.IsToggle.Should().BeTrue();
        settings.Selected.IsOn.Should().BeTrue();
        await shell.HandleKeyAsync(KeyPress.Of(' '));

        prefs.Status.LibraryUpdates.Should().BeFalse();
        // As PreferencesService writes and reads it.
        var options = new System.Text.Json.JsonSerializerOptions
        {
            TypeInfoResolver = HermitCrabPreferences.JsonResolver,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(prefs, options);
        json.Should().Contain("\"libraryUpdates\": false");
        System.Text.Json.JsonSerializer.Deserialize<HermitCrabPreferences>(json, options)!.Status.LibraryUpdates.Should().BeFalse();
        System.Text.Json.JsonSerializer.Deserialize<HermitCrabPreferences>("{\"status\":{}}", options)!.Status.LibraryUpdates
            .Should().BeTrue("a file that doesn't say gets the default");
    }

    [TestMethod]
    public async Task Enter_edits_the_spec_repo_and_escape_abandons_the_edit()
    {
        var (shell, prefs) = await Build();
        await shell.HandleKeyAsync(KeyPress.Of(','));
        shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == "Spec repo");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        foreach (var c in "~/dotfiles")
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        shell.View.Should().Be(ShellView.Settings, "q and esc typed into the field don't leave");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await shell.HandleKeyAsync(KeyPress.Of('x'));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        prefs.Status.SpecRepo.Should().Be("~/dotfiles", "esc throws the edit away");
        shell.Settings.Editing.Should().BeNull();
    }

    [TestMethod]
    public void Preferences_round_trip_through_avalloys_preferences_json()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-prefs-{Guid.NewGuid():N}");
        try
        {
            using (var service = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver))
            {
                service.Initialize();
                service.Current.Status.CheckOnLaunch.Should().BeTrue("a first run gets the defaults");
                service.Current.Status.ConfirmFixAll = false;
                service.Current.Status.SpecRepo = "~/dotfiles";
                service.SaveNow();
            }

            File.ReadAllText(Path.Combine(dir, "preferences.json")).Should().Contain("\"confirmFixAll\": false");

            using var again = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
            again.Initialize();
            again.Current.Status.ConfirmFixAll.Should().BeFalse();
            again.Current.Status.SpecRepo.Should().Be("~/dotfiles");
            again.LastLoadError.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void A_file_saved_before_the_source_generated_resolver_still_loads()
    {
        // What Avalloy 0.19.2's reflection-based service wrote: users upgrading must keep their settings.
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "preferences.json"), """
                {
                  "status": {
                    "checkOnLaunch": false,
                    "confirmFixAll": true,
                    "showOkExpanded": true,
                    "specRepo": "~/dotfiles"
                  }
                }
                """);

            using var service = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
            service.Initialize();
            service.LastLoadError.Should().BeNull();
            service.Current.Status.CheckOnLaunch.Should().BeFalse();
            service.Current.Status.ShowOkExpanded.Should().BeTrue();
            service.Current.Status.SpecRepo.Should().Be("~/dotfiles");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void Settings_shows_the_machines_profile_and_it_cant_be_edited_there()
    {
        var rig = StatusRig.Build(profile: "standard", repoProfiles: ["standard", "minimal-dev"]);
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));

        var row = settings.Rows.Single(r => r.Label == "This machine's profile");
        row.Text.Should().Be("standard");
        row.Help.Should().Contain("↵ picks another of the repo's profiles (standard, minimal-dev)").And.Contain("installs nothing");

        settings.Selected = row;
        settings.Activate();
        settings.Editing.Should().BeNull("chezmoi keeps the profile; ↵ opens the picker, not a text field");
    }

    [TestMethod]
    public void A_repo_without_profiles_has_no_profile_row()
    {
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", StatusRig.Build().Status, _ => Task.FromResult(Found));

        settings.Rows.Should().NotContain(r => r.Label == "This machine's profile");
        settings.Rows.Should().NotContain(r => r.Label == "Add a profile", "with no question in the template there's no list to add to");
    }

    /// <summary>cubic on #13: with no question in the template, chezmoi init --prompt has nothing to ask again.</summary>
    [TestMethod]
    public void Without_a_profile_question_settings_says_to_change_chezmois_config()
    {
        var rig = StatusRig.Build(profile: "standard", items: [StatusRig.Catalog(new HermitCrab.Engine.Spec.SpecItem("vpn", HermitCrab.Engine.Spec.ItemKind.Manual) { Profiles = ["standard"] })]);
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));

        var row = settings.Rows.Single(r => r.Label == "This machine's profile");
        row.Help.Should().Contain("chezmoi edit-config").And.NotContain("--prompt");
        settings.Rows.Should().NotContain(r => r.Label == "Add a profile");
    }

    // ── Switching and adding profiles ───────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<HermitCrab.Engine.Catalog.CatalogItem> ProfileItems =
    [
        StatusRig.Git,
        StatusRig.Catalog(new HermitCrab.Engine.Spec.SpecItem("slack", HermitCrab.Engine.Spec.ItemKind.Package) { Backend = HermitCrab.Engine.Spec.PackageBackend.Brew, Profiles = ["standard"] }),
        StatusRig.Catalog(new HermitCrab.Engine.Spec.SpecItem("docker", HermitCrab.Engine.Spec.ItemKind.Package) { Backend = HermitCrab.Engine.Spec.PackageBackend.Brew, Profiles = ["minimal-dev"] }),
    ];

    /// <summary>Settings on the profile row of a machine that's standard, in a repo that offers standard and minimal-dev;
    /// <paramref name="switched"/> gets what a yes saves.</summary>
    private static async Task<ShellViewModel> OnProfileRow(List<string> switched, IReadOnlyList<string>? repoProfiles = null)
    {
        var rig = StatusRig.Build(profile: "standard", repoProfiles: repoProfiles ?? ["standard", "minimal-dev"], items: ProfileItems);
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
            SwitchProfile = p =>
            {
                switched.Add(p);
                return Task.CompletedTask;
            },
        };
        await shell.HandleKeyAsync(KeyPress.Of(','));
        shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == "This machine's profile");
        return shell;
    }

    [TestMethod]
    public async Task Enter_on_the_profile_row_picks_from_the_repos_profiles()
    {
        var shell = await OnProfileRow([]);
        shell.Hints(LayoutMode.Wide).Should().Contain(("↵", "switch"));

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        shell.Overlay.Should().Be(Overlay.Menu);
        shell.Menu!.Title.Should().Be("This machine's profile");
        shell.Menu.Actions.Select(a => (a.Key, a.Label)).Should().Equal(("1", "standard · this machine's"), ("2", "minimal-dev"));
        shell.Menu.Selected!.Label.Should().StartWith("standard", "the picker opens on this machine's profile");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        shell.Overlay.Should().Be(Overlay.None);
        shell.View.Should().Be(ShellView.Settings);
    }

    [TestMethod]
    public async Task Picking_another_profile_asks_first_saying_what_changes_and_no_is_the_default()
    {
        var switched = new List<string>();
        var shell = await OnProfileRow(switched);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        await shell.HandleKeyAsync(KeyPress.Of('2'));

        shell.Overlay.Should().Be(Overlay.Question);
        shell.Question!.Title.Should().Be("Make this machine the minimal-dev profile?");
        shell.Question.What.Should().Be("Stops checking slack; starts checking docker.");
        shell.Question.Yes.Should().Be("switch");
        shell.Question.Footer.Should().Contain("Installs nothing");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        switched.Should().BeEmpty("↵ is no");
        shell.Status.Message.Should().Be("Nothing changed.");
    }

    /// <summary>A yes hands the profile to the host, which saves it with chezmoi init and loads the repo again (the
    /// TUI's own test, ProfileSettingsViewTests, follows that through).</summary>
    [TestMethod]
    public async Task Yes_switches_to_the_picked_profile()
    {
        var switched = new List<string>();
        var shell = await OnProfileRow(switched);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Down));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        await shell.HandleKeyAsync(KeyPress.Of('y'));

        switched.Should().Equal("minimal-dev");
        shell.Overlay.Should().Be(Overlay.None);
    }

    [TestMethod]
    public async Task Picking_this_machines_own_profile_changes_nothing()
    {
        var switched = new List<string>();
        var shell = await OnProfileRow(switched);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        await shell.HandleKeyAsync(KeyPress.Of('1'));

        shell.Question.Should().BeNull();
        shell.Status.Message.Should().Be("This machine is the standard profile already.");
        switched.Should().BeEmpty();
    }

    /// <summary>chezmoi saves any answer, so HermitCrab refuses one the repo doesn't list, or one that can't name a file.</summary>
    [TestMethod]
    public async Task A_profile_the_repo_doesnt_list_is_refused()
    {
        var switched = new List<string>();
        var shell = await OnProfileRow(switched, ["standard", "minimal-dev", "a,b"]);

        shell.AskSwitchProfile("kiosk");
        shell.Status.Message.Should().Be("kiosk isn't one of the repo's profiles (standard, minimal-dev), so it can't be this machine's. Nothing changed.");
        shell.AskSwitchProfile("a,b");
        shell.AskSwitchProfile("Minimal-dev");

        shell.Question.Should().BeNull();
        switched.Should().BeEmpty();
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        shell.Menu!.Actions.Select(a => a.Label).Should().NotContain("a,b", "a name that can't be saved isn't offered");
    }

    [TestMethod]
    public async Task With_profiles_but_no_question_enter_says_to_change_chezmois_config()
    {
        var shell = await OnProfileRow([], []);

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        shell.Menu.Should().BeNull();
        shell.Status.Message.Should().Contain("doesn't ask for a profile, so there's nothing to answer").And.Contain("chezmoi edit-config");
    }

    private static async Task Type(ShellViewModel shell, string text)
    {
        foreach (var c in text)
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }
    }

    [TestMethod]
    public async Task Add_a_profile_takes_a_short_name_and_hands_it_to_the_host()
    {
        var added = new List<string>();
        var shell = await OnProfileRow([]);
        var settings = shell.Settings!;
        settings.AddProfile = p =>
        {
            added.Add(p);
            return Task.CompletedTask;
        };
        settings.Selected = settings.Rows.Single(r => r.Label == "Add a profile");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await Type(shell, " work ");
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await settings.ProfileAdded;

        added.Should().Equal("work");
        settings.Editing.Should().BeNull();
        settings.Selected.Field.Should().BeNull("the field is empty again, ready for another");
    }

    [TestMethod]
    [DataRow("my work", "can't be a profile")]
    [DataRow("-work", "can't be a profile")]
    [DataRow("standard", "standard is one of the repo's profiles already. Nothing changed.")]
    [DataRow("Standard", "would be the same file on a Mac or Windows")]
    public async Task Add_a_profile_refuses_a_bad_or_taken_name(string name, string why)
    {
        var added = new List<string>();
        var shell = await OnProfileRow([]);
        var settings = shell.Settings!;
        settings.AddProfile = p =>
        {
            added.Add(p);
            return Task.CompletedTask;
        };
        settings.Selected = settings.Rows.Single(r => r.Label == "Add a profile");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await Type(shell, name);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        added.Should().BeEmpty();
        shell.Status.Message.Should().Contain(why);
    }
}
