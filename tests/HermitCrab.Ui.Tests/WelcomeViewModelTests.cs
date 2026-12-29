using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WelcomeViewModelTests
{
    private sealed class Rig
    {
        public FakeTransport Transport { get; } = new();

        public string? Folder { get; private set; }

        public List<string?> Reloads { get; } = [];

        public List<bool> Guides { get; } = [];

        /// <summary>The repos signing in to GitHub was asked for.</summary>
        public List<string> SignIns { get; } = [];

        public WelcomeViewModel Build(Action? setUpOnePassword = null, string? lead = null, Action<string, string?>? resumeInit = null) => new(Transport, Transport.Target, "/source", ImmediateDispatcher.Instance,
            f => Folder = f,
            (m, guide) =>
            {
                Reloads.Add(m);
                Guides.Add(guide);
                return Task.CompletedTask;
            },
            SignIns.Add, setUpOnePassword, lead, resumeInit);
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, SessionKind.Desktop, true)]
    [DataRow(TargetOs.Windows, SessionKind.Desktop, true)]
    [DataRow(TargetOs.Linux, SessionKind.Desktop, false)]
    [DataRow(TargetOs.Windows, SessionKind.Ssh, false)]
    public async Task Onepassword_is_an_optional_desktop_action_and_never_starts_a_repo(TargetOs os, SessionKind session, bool available)
    {
        var rig = new Rig();
        rig.Transport.Target = rig.Transport.Target with { Os = os, Session = session };
        var runs = 0;
        var welcome = rig.Build(() => runs++);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone);
        welcome.Choices.Any(c => c.Action == WelcomeAction.OnePassword).Should().Be(available);
        rig.Build().Choices.Should().NotContain(c => c.Action == WelcomeAction.OnePassword);
        if (available)
        {
            welcome.Move(3);
            welcome.ShowsField.Should().BeFalse();
            runs.Should().Be(0);
            await welcome.ActivateAsync();
            runs.Should().Be(1);
            rig.Build(() => runs++, "1Password CLI is ready.").Hint.Should().Contain("1Password CLI is ready.");
        }

        rig.Transport.Calls.Should().BeEmpty();
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_template_error_resumes_the_local_clone_without_offering_github_or_displaying_a_reference()
    {
        var rig = new Rig();
        rig.Transport.WithFile("/source/.git/HEAD", "ref: refs/heads/main")
            .Expect(c => c.Arguments.Contains("init"), Results.Fail("chezmoi: error calling onepassword: op://private/item/field"));
        string? resume = null;
        var welcome = rig.Build(resumeInit: (source, _) => resume = source);
        await welcome.ActivateAsync();
        welcome.Field = "octo/private";
        await welcome.ActivateAsync();

        resume.Should().Be("/source");
        welcome.CanSignIn.Should().BeFalse();
        welcome.Problem.Should().BeNull();
    }

    [TestMethod]
    public async Task A_clone_with_onepassword_templates_checks_access_before_loading_the_repo()
    {
        var rig = new Rig();
        rig.Transport.Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect("git", ["-C", "/source", "grep"], Results.Ok());
        var runs = 0;
        var welcome = rig.Build(() => runs++);
        await welcome.ActivateAsync();
        welcome.Field = "octo/private";
        await welcome.ActivateAsync();

        runs.Should().Be(1);
        rig.Reloads.Should().BeEmpty();
    }

    // gh signed in, or (null) installed but signed out.
    private static Rig GitHub(string? login)
    {
        var rig = new Rig();
        rig.Transport
            .Expect(c => c.Arguments.Contains("init"), Results.Fail("fatal: repository 'https://github.com/octocat/private.git/' not found"))
            .Expect(c => c.Arguments is ["api", "user"], login is null ? Results.Fail("not logged in") : Results.Ok($$"""{"login":"{{login}}","id":1}"""));
        return rig;
    }

    private static async Task<WelcomeViewModel> FailedClone(Rig rig, string repo)
    {
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = repo;
        await welcome.ActivateAsync();
        return welcome;
    }

    /// <summary>GitHub answers a private repo as one that doesn't exist, so signed out it may be private: tab signs in,
    /// for the repo typed, and back from it the field has it again.</summary>
    [TestMethod]
    public async Task A_github_clone_that_fails_signed_out_offers_the_sign_in_and_keeps_the_repo()
    {
        var rig = GitHub(login: null);
        var welcome = await FailedClone(rig, "octocat/private");

        welcome.Problem.Should().Be($"fatal: repository 'https://github.com/octocat/private.git/' not found {WelcomeViewModel.MaybePrivate}");
        welcome.CanSignIn.Should().BeTrue();
        welcome.SignIn();
        rig.SignIns.Should().Equal("octocat/private");

        await welcome.ResumeCloneAsync("octocat/private", "Not signed in to GitHub.");
        welcome.IsEditing.Should().BeTrue();
        welcome.Field.Should().Be("octocat/private");
        welcome.Hint.Should().Be("Not signed in to GitHub. ↵ go · tab sign in to GitHub · esc back", "still signed out, so tab still signs in");
    }

    [TestMethod]
    public async Task Back_signed_in_the_repo_waits_in_the_field_for_enter()
    {
        var rig = GitHub(login: "octocat");
        var welcome = rig.Build();

        await welcome.ResumeCloneAsync("octocat/private", "Signed in to GitHub as octocat.");

        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone);
        welcome.IsEditing.Should().BeTrue();
        welcome.Field.Should().Be("octocat/private");
        welcome.CanSignIn.Should().BeFalse();
        welcome.Hint.Should().Be("Signed in to GitHub as octocat. ↵ go · esc back");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("init"), "nothing clones until ↵");
    }

    [TestMethod]
    [DataRow("octocat/private", "octocat")]
    [DataRow("git@github.com:octocat/private.git", null)]
    [DataRow("https://gitlab.com/octocat/private.git", null)]
    public async Task A_failed_clone_signed_in_or_not_from_github_over_https_offers_nothing(string repo, string? login)
    {
        var rig = GitHub(login);
        var welcome = await FailedClone(rig, repo);

        welcome.Problem.Should().Be("fatal: repository 'https://github.com/octocat/private.git/' not found");
        welcome.CanSignIn.Should().BeFalse();
        welcome.SignIn();
        rig.SignIns.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Enter_opens_the_field_and_enter_again_clones_and_reloads()
    {
        var rig = new Rig();
        rig.Transport.Expect(c => c.Arguments.Contains("init"), Results.Ok());
        var welcome = rig.Build();

        await welcome.ActivateAsync();
        welcome.IsEditing.Should().BeTrue();
        rig.Transport.Calls.Should().BeEmpty("nothing runs until there's a repo to clone");

        welcome.Field = "octocat";
        await welcome.ActivateAsync();

        rig.Transport.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().EndWith("octocat");
        rig.Reloads.Should().Equal($"Cloned octocat. Nothing has been applied yet. {WelcomeViewModel.SetUpNext}");
        rig.Guides.Should().Equal([false], "a cloned repo is already set up");
        welcome.IsEditing.Should().BeFalse();
        welcome.IsBusy.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_clone_that_fails_stays_here_and_says_why()
    {
        var rig = new Rig();
        rig.Transport.Expect(c => c.Arguments.Contains("init"), Results.Fail("fatal: repository not found"));
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "nobody";

        await welcome.ActivateAsync();

        welcome.Problem.Should().StartWith("fatal: repository not found");
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task An_empty_field_asks_rather_than_running()
    {
        var rig = new Rig();
        var welcome = rig.Build();
        await welcome.ActivateAsync();

        await welcome.ActivateAsync();

        welcome.Problem.Should().Be("GitHub username or repo URL first, then ↵.");
        welcome.IsEditing.Should().BeTrue();
        rig.Transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Starting_from_this_machine_offers_standard_as_its_profile_and_reports_what_it_drafted()
    {
        var rig = new Rig();
        rig.Transport.WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"));
        var welcome = rig.Build();
        welcome.Move(1);
        welcome.ShowsField.Should().BeTrue("the field names this machine's profile");

        await welcome.ActivateAsync();
        welcome.Field.Should().Be("standard");
        await welcome.ActivateAsync();

        rig.Reloads.Should().Equal("Drafted from this machine, as the standard profile: 1 package(s).");
        rig.Guides.Should().Equal([true], "a draft goes straight on to what to do with it");
        rig.Transport.Files.Should().ContainKey("/source/hermitcrab.yaml");
        rig.Transport.Calls.Should().Contain(c => c.Arguments.Contains("Which profile is this machine=standard"));
    }

    [TestMethod]
    public async Task A_new_repo_starts_with_the_profile_typed()
    {
        var rig = new Rig();
        rig.Transport.WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"));
        var welcome = rig.Build();
        welcome.Move(1);
        await welcome.ActivateAsync();
        welcome.Field = "minimal-dev";

        await welcome.ActivateAsync();

        Profiles.ParsePrompt(rig.Transport.Files["/source/.chezmoi.toml.tmpl"], ".chezmoi.toml.tmpl")!.Choices.Should().Equal("minimal-dev");
        rig.Reloads.Single().Should().StartWith("Drafted from this machine, as the minimal-dev profile");
    }

    /// <summary>chezmoi clones, then stops at the repo's question; the welcome asks it instead.</summary>
    private static Rig CloneWithProfiles()
    {
        var rig = new Rig();
        string? saved = null;
        rig.Transport.Expect(c => c.Arguments.Contains("data"), _ => Results.Ok(saved is null ? "{}" : $$"""{"profile":"{{saved}}"}"""));
        rig.Transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (c.Arguments.Contains("--promptChoice"))
            {
                saved = c.Arguments[^1].Split('=')[1];
                return Results.Ok();
            }

            rig.Transport.WithFile("/source/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]));
            return Results.Fail("Which profile is this machine (standard/minimal-dev)? chezmoi: template: chezmoi.toml:4:16: executing \"chezmoi.toml\" at <promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"standard\" \"minimal-dev\")>: error calling promptChoiceOnce: EOF");
        });
        return rig;
    }

    [TestMethod]
    public async Task A_clone_with_profiles_asks_which_this_machine_is_and_saves_that()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "octocat";

        await welcome.ActivateAsync();

        rig.Reloads.Should().BeEmpty("not until the profile is chosen");
        welcome.IsChoosingProfile.Should().BeTrue();
        welcome.ProfileChoices.Should().Equal("standard", "minimal-dev", WelcomeViewModel.NewProfile);
        welcome.SelectedProfile.Should().Be("standard");
        welcome.HelpText.Should().Be(WelcomeViewModel.ProfileHelp);
        welcome.ShowsField.Should().BeFalse();

        welcome.Move(1);
        welcome.Move(1);
        welcome.Move(1);
        welcome.SelectedProfile.Should().Be(WelcomeViewModel.NewProfile, "the highlight stops at the end");
        welcome.Move(-1);
        await welcome.ActivateAsync();

        rig.Transport.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should().EndWith(["--promptChoice", "Which profile is this machine=minimal-dev"]);
        rig.Reloads.Should().Equal($"Cloned octocat. This machine is the minimal-dev profile. Nothing has been applied yet. {WelcomeViewModel.SetUpNext}");
        rig.Guides.Should().Equal(false);
        welcome.IsChoosingProfile.Should().BeFalse();
    }

    [TestMethod]
    public async Task Esc_at_the_profiles_goes_back_and_says_none_was_chosen()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "octocat";
        await welcome.ActivateAsync();

        welcome.CancelEdit();

        welcome.IsChoosingProfile.Should().BeFalse();
        welcome.Problem.Should().Be("Cloned, but this machine has no profile yet. Clone again to choose one.");
        rig.Transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("init"), "nothing was saved");
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_clone_can_make_this_machine_a_profile_the_repo_does_not_have_yet()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "octocat";
        await welcome.ActivateAsync();

        welcome.Move(2);
        welcome.HelpText.Should().Be(WelcomeViewModel.NewProfileHelp);
        await welcome.ActivateAsync();

        welcome.IsEditing.Should().BeTrue();
        welcome.ShowsField.Should().BeTrue();
        welcome.Field.Should().BeEmpty();
        welcome.Placeholder.Should().Be(WelcomeViewModel.NewProfilePlaceholder);
        rig.Transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("init"), "nothing is saved until it's named");

        welcome.Field = " work-laptop ";
        await welcome.ActivateAsync();

        Profiles.ParsePrompt(rig.Transport.Files["/source/.chezmoi.toml.tmpl"], ".chezmoi.toml.tmpl")!.Choices
            .Should().Equal("standard", "minimal-dev", "work-laptop");
        rig.Transport.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should().EndWith(["--promptChoice", "Which profile is this machine=work-laptop"]);
        rig.Reloads.Should().Equal("Cloned octocat. Added work-laptop to the repo's profiles in .chezmoi.toml.tmpl; save the repo to keep it. "
            + $"This machine is the work-laptop profile. Nothing has been applied yet. {WelcomeViewModel.SetUpNext}");
        welcome.IsChoosingProfile.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_refused_new_profile_waits_in_the_field_and_esc_goes_back_to_the_profiles()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "octocat";
        await welcome.ActivateAsync();
        var template = rig.Transport.Files["/source/.chezmoi.toml.tmpl"];
        welcome.Move(2);
        await welcome.ActivateAsync();

        welcome.Field = "Standard";
        await welcome.ActivateAsync();

        welcome.Problem.Should().Contain("standard is one of the repo's profiles already");
        welcome.IsEditing.Should().BeTrue();
        welcome.Field.Should().Be("Standard");
        rig.Transport.Files["/source/.chezmoi.toml.tmpl"].Should().Be(template);
        rig.Transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("init"));

        welcome.CancelEdit();

        welcome.IsChoosingProfile.Should().BeTrue("esc leaves the name, not the clone");
        welcome.IsEditing.Should().BeFalse();
        welcome.Problem.Should().BeNull();
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_folder_is_saved_with_its_tilde_expanded_and_loaded()
    {
        var rig = new Rig();
        var welcome = rig.Build();
        welcome.Move(2);
        await welcome.ActivateAsync();
        welcome.Field = " ~/dotfiles ";

        await welcome.ActivateAsync();

        rig.Folder.Should().Be($"{rig.Transport.Target.HomeDirectory}/dotfiles");
        rig.Reloads.Should().Equal((string?)null);
    }

    [TestMethod]
    public async Task Esc_leaves_the_field_and_the_highlight_stays_put_while_typing()
    {
        var welcome = new Rig().Build();
        await welcome.ActivateAsync();

        welcome.Move(1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone, "j is a letter while the field is open");

        welcome.CancelEdit();
        welcome.IsEditing.Should().BeFalse();
        welcome.Move(1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Draft);
    }

    [TestMethod]
    public void The_highlight_stops_at_the_ends()
    {
        var welcome = new Rig().Build();

        welcome.Move(-1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone);
        welcome.Move(5);
        welcome.Selected!.Action.Should().Be(WelcomeAction.UseFolder);
    }
}
