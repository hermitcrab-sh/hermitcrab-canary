using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

/// <summary>The guide a new user is walked through after a draft.</summary>
[TestClass]
public sealed class GuideViewModelTests
{
    private sealed class Rig
    {
        public required StatusRig.Rig Status { get; init; }

        public required GuideViewModel Guide { get; init; }

        public List<(string? Message, bool Reload)> Finished { get; } = [];

        public FakeTransport Transport => Status.Transport;

        public IEnumerable<string> Run(string verb) => Transport.Calls.Where(c => c.Arguments.Contains(verb)).Select(c => string.Join(' ', c.Arguments));
    }

    /// <param name="gitHub">The login gh is signed in as, or null when it isn't; <paramref name="account"/> is the
    /// whole of <c>gh api user</c> instead.</param>
    /// <param name="name">The user.name git has; <paramref name="email"/> its user.email.</param>
    private static async Task<Rig> Build(string? gitStatus = " M a\n", string? remote = null, bool dotfile = true, bool load = true, string? gitHub = null,
        string? account = null, string? name = "Tester", string? email = "tester@example.com", Action? signIn = null)
    {
        var status = StatusRig.Build();
        if (dotfile)
        {
            status.Transport.WithFile($"{status.Transport.Target.HomeDirectory}/.gitconfig", "x");
        }

        account ??= gitHub is null ? null : $$"""{"login":"{{gitHub}}","id":7}""";
        status.Transport
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(gitStatus ?? ""))
            .Expect(c => c.Arguments.Contains("get-url"), remote is null ? Results.Fail("no remote") : Results.Ok(remote + "\n"))
            .Expect(c => c.Arguments.Contains("api"), account is null ? Results.Fail("not logged in") : Results.Ok(account + "\n"))
            .Expect(c => c.Arguments.Contains("user.name") && c.Arguments.Contains("--get"), name is null ? Results.Fail("", 1) : Results.Ok(name + "\n"))
            .Expect(c => c.Arguments.Contains("user.email") && c.Arguments.Contains("--get"), email is null ? Results.Fail("", 1) : Results.Ok(email + "\n"))
            .Expect(c => c.Arguments.Contains("--local"), Results.Ok());
        Rig? rig = null;
        var guide = new GuideViewModel(new RepoActions(status.Workspace), "Drafted.", (m, r) => rig!.Finished.Add((m, r)), signIn);
        rig = new Rig { Status = status, Guide = guide };
        if (load)
        {
            await guide.LoadAsync();
        }

        return rig;
    }

    [TestMethod]
    public async Task It_opens_on_the_dotfiles_unticked_with_the_warning_in_view()
    {
        var rig = await Build();

        rig.Guide.Page.Should().Be(GuidePage.Dotfiles);
        rig.Guide.Dotfiles.Select(d => d.Label).Should().Equal("~/.gitconfig");
        rig.Guide.Dotfiles.Should().OnlyContain(d => !d.IsTicked, "adding one copies it as it stands");
        rig.Guide.ShowsDotfiles.Should().BeTrue();
        rig.Guide.Warning.Should().Contain("token or password");
        rig.Guide.Lead.Should().Be("Drafted.");
    }

    [TestMethod]
    public async Task With_no_dotfiles_to_offer_it_opens_on_save()
    {
        var rig = await Build(dotfile: false);

        rig.Guide.Page.Should().Be(GuidePage.Save);
        rig.Guide.Stage.Should().Be(SaveStage.Commit);
        rig.Guide.Lead.Should().Be("Drafted.", "what just happened shows on whichever page comes first");
    }

    [TestMethod]
    public async Task Enter_with_nothing_ticked_adds_nothing_and_moves_on()
    {
        var rig = await Build();

        await rig.Guide.ActivateAsync();

        rig.Guide.Page.Should().Be(GuidePage.Save);
        rig.Guide.Lead.Should().BeNull();
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("--no-tty"));
    }

    [TestMethod]
    public async Task Enter_adds_only_whats_ticked_and_the_hint_counts_them()
    {
        var rig = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--no-tty"), Results.Ok());
        rig.Guide.Hint.Should().Contain("continue without any");

        rig.Guide.Toggle();
        rig.Guide.Hint.Should().Contain("add 1 file(s)");
        await rig.Guide.ActivateAsync();

        rig.Transport.Calls.Single(c => c.Arguments.Contains("--no-tty")).Arguments.Last().Should().EndWith(".gitconfig");
        rig.Guide.Page.Should().Be(GuidePage.Save);
    }

    [TestMethod]
    public async Task A_failed_add_stays_on_the_page_and_says_why()
    {
        var rig = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--no-tty"), Results.Fail("chezmoi: boom"));
        rig.Guide.Toggle();

        await rig.Guide.ActivateAsync();

        rig.Guide.Page.Should().Be(GuidePage.Dotfiles);
        rig.Guide.Problem.Should().Contain("boom");
        rig.Guide.ShowsHint.Should().BeFalse();
    }

    [TestMethod]
    public async Task Committing_asks_where_to_push_and_doesnt_push()
    {
        var rig = await Build(dotfile: false);
        rig.Transport.Expect(c => c.Arguments.Contains("commit"), Results.Ok()).Expect(c => c.Arguments.Contains("add"), Results.Ok());

        await rig.Guide.ActivateAsync();

        rig.Run("commit").Should().ContainSingle();
        rig.Guide.Stage.Should().BeOneOf(SaveStage.Remote, SaveStage.Push);
        rig.Run("push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Pushing_needs_a_url_typed_first()
    {
        var rig = await Build(gitStatus: "", dotfile: false);
        rig.Guide.Stage.Should().Be(SaveStage.Remote);
        rig.Guide.ShowsField.Should().BeTrue();

        await rig.Guide.ActivateAsync();

        rig.Guide.Problem.Should().Contain("URL");
        rig.Run("push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_url_typed_is_where_it_pushes_and_the_last_page_says_how_to_clone()
    {
        var rig = await Build(gitStatus: "", dotfile: false);
        rig.Transport.Expect(c => c.Arguments.Contains("remote") && c.Arguments.Contains("add"), Results.Ok()).Expect(c => c.Arguments.Contains("push"), Results.Ok());

        rig.Guide.Field = " git@x:y.git ";
        await rig.Guide.ActivateAsync();

        rig.Transport.Calls.Should().Contain(c => c.Arguments.Contains("git@x:y.git"));
        rig.Run("push").Should().ContainSingle();
        rig.Guide.Page.Should().Be(GuidePage.Done);
        rig.Guide.Intro.Should().Contain("git@x:y.git").And.Contain("Clone");
    }

    [TestMethod]
    public async Task With_a_remote_already_it_still_waits_for_enter_to_push()
    {
        var rig = await Build(gitStatus: "", remote: "git@x:y.git", dotfile: false);

        rig.Guide.Stage.Should().Be(SaveStage.Push);
        rig.Guide.Hint.Should().StartWith("↵ push");
        rig.Run("push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Signed_in_to_gh_it_offers_a_private_repo_by_name_and_creates_nothing_until_enter()
    {
        var rig = await Build(gitStatus: "", dotfile: false, gitHub: "octo");

        rig.Guide.Stage.Should().Be(SaveStage.GitHub);
        rig.Guide.Field.Should().Be("dotfiles");
        rig.Guide.Intro.Should().Contain("github.com/octo/dotfiles").And.Contain("private");
        rig.Run("create").Should().BeEmpty();

        rig.Guide.Field = "my-config";
        rig.Guide.Intro.Should().Contain("github.com/octo/my-config", "the screen names what ↵ will create");
    }

    [TestMethod]
    public async Task Enter_creates_it_and_the_last_page_says_to_sign_in_on_the_next_machine()
    {
        var rig = await Build(gitStatus: "", dotfile: false, gitHub: "octo");
        rig.Transport.Expect(c => c.Arguments.Contains("create"), Results.Ok());

        await rig.Guide.ActivateAsync();

        rig.Run("create").Should().ContainSingle().Which.Should().Contain("dotfiles --private");
        rig.Guide.Page.Should().Be(GuidePage.Done);
        rig.Guide.Intro.Should().Contain("https://github.com/octo/dotfiles").And.Contain("offers to keep your setup on GitHub there");
    }

    [TestMethod]
    public async Task Without_a_name_or_email_the_commit_asks_for_them_from_the_github_account_first()
    {
        var rig = await Build(dotfile: false, account: """{"login":"octo","id":7,"name":"Octo Cat","email":"octo@example.com"}""", name: null, email: null);
        rig.Transport.Expect(c => c.Arguments.Contains("commit"), Results.Ok()).Expect(c => c.Arguments.Contains("add"), Results.Ok());

        await rig.Guide.ActivateAsync();
        rig.Guide.Stage.Should().Be(SaveStage.Name);
        rig.Guide.Field.Should().Be("Octo Cat");
        rig.Guide.Intro.Should().Contain("not in your ~/.gitconfig").And.Contain("name on your GitHub account");
        rig.Run("commit").Should().BeEmpty("nothing is committed until git has both");

        await rig.Guide.ActivateAsync();
        rig.Guide.Stage.Should().Be(SaveStage.Email);
        rig.Guide.Field.Should().Be("octo@example.com");

        await rig.Guide.ActivateAsync();
        rig.Run("--local").Should().Equal("-C /repo config --local user.name Octo Cat", "-C /repo config --local user.email octo@example.com");
        rig.Run("--global").Should().BeEmpty();
        rig.Run("commit").Should().ContainSingle();
    }

    [TestMethod]
    public async Task A_private_github_email_offers_the_noreply_address()
    {
        var rig = await Build(dotfile: false, account: """{"login":"octo","id":7,"name":null,"email":null}""", name: null, email: null);

        await rig.Guide.ActivateAsync();
        rig.Guide.Field.Should().Be("octo", "with no name on the account, its login");
        await rig.Guide.ActivateAsync();

        rig.Guide.Field.Should().Be("7+octo@users.noreply.github.com");
        rig.Guide.Intro.Should().Contain("keeps its email private").And.Contain("noreply");
    }

    [TestMethod]
    public async Task Only_whats_missing_is_asked_for_and_a_name_git_has_is_kept()
    {
        var rig = await Build(dotfile: false, name: "Ann", email: null);
        rig.Transport.Expect(c => c.Arguments.Contains("commit"), Results.Ok()).Expect(c => c.Arguments.Contains("add"), Results.Ok());

        await rig.Guide.ActivateAsync();
        rig.Guide.Stage.Should().Be(SaveStage.Email);
        rig.Guide.Field.Should().BeEmpty("there's no GitHub account to fill it from");
        rig.Guide.Field = "ann@example.com";
        await rig.Guide.ActivateAsync();

        rig.Run("--local").Should().Equal("-C /repo config --local user.email ann@example.com");
        rig.Run("commit").Should().ContainSingle();
    }

    [TestMethod]
    public async Task With_a_name_and_email_already_nothing_is_asked()
    {
        var rig = await Build(dotfile: false);
        rig.Transport.Expect(c => c.Arguments.Contains("commit"), Results.Ok()).Expect(c => c.Arguments.Contains("add"), Results.Ok());

        await rig.Guide.ActivateAsync();

        rig.Run("--local").Should().BeEmpty();
        rig.Run("commit").Should().ContainSingle();
    }

    [TestMethod]
    public async Task An_email_git_cant_take_stays_on_the_page_and_says_so()
    {
        var rig = await Build(dotfile: false, name: "Ann", email: null);

        await rig.Guide.ActivateAsync();
        rig.Guide.Field = "not an email";
        await rig.Guide.ActivateAsync();

        rig.Guide.Stage.Should().Be(SaveStage.Email);
        rig.Guide.Problem.Should().Contain("isn't an email address");
        rig.Run("--local").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Not_signed_in_tab_signs_in_to_github_where_theres_a_terminal()
    {
        var signedIn = 0;
        var rig = await Build(gitStatus: "", dotfile: false, signIn: () => signedIn++);

        rig.Guide.Intro.Should().Contain("press tab to sign in to GitHub");
        rig.Guide.Hint.Should().Contain("tab sign in to GitHub");
        rig.Guide.SwitchRemoteKind();

        signedIn.Should().Be(1);
        rig.Guide.Stage.Should().Be(SaveStage.Remote);
    }

    [TestMethod]
    public async Task A_name_already_taken_stays_on_the_page_and_says_so()
    {
        var rig = await Build(gitStatus: "", dotfile: false, gitHub: "octo");
        rig.Transport.Expect(c => c.Arguments.Contains("create"), Results.Fail("Name already exists on this account"));

        await rig.Guide.ActivateAsync();

        rig.Guide.Stage.Should().Be(SaveStage.GitHub);
        rig.Guide.Problem.Should().Contain("already exists");
    }

    [TestMethod]
    public async Task Tab_swaps_between_creating_a_repo_and_pasting_a_url()
    {
        var rig = await Build(gitStatus: "", dotfile: false, gitHub: "octo");

        rig.Guide.SwitchRemoteKind();
        rig.Guide.Stage.Should().Be(SaveStage.Remote);
        rig.Guide.Field.Should().BeEmpty("a repo name isn't a URL");
        rig.Guide.SwitchRemoteKind();

        rig.Guide.Stage.Should().Be(SaveStage.GitHub);
        rig.Guide.Field.Should().Be("dotfiles");
    }

    [TestMethod]
    public async Task Not_signed_in_it_asks_for_a_url_and_tab_does_nothing()
    {
        var rig = await Build(gitStatus: "", dotfile: false);

        rig.Guide.Intro.Should().Contain("gh auth login");
        rig.Guide.SwitchRemoteKind();

        rig.Guide.Stage.Should().Be(SaveStage.Remote);
    }

    [TestMethod]
    public async Task A_repo_with_a_remote_never_asks_github()
    {
        var rig = await Build(gitStatus: "", remote: "git@x:y.git", dotfile: false, gitHub: "octo");

        rig.Guide.Stage.Should().Be(SaveStage.Push);
        rig.Run("api").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Esc_skips_each_step_without_running_it()
    {
        var rig = await Build();

        await rig.Guide.SkipAsync();
        rig.Guide.Page.Should().Be(GuidePage.Save);
        await rig.Guide.SkipAsync();
        rig.Guide.Page.Should().Be(GuidePage.Done);
        rig.Guide.Intro.Should().Contain("Nothing was pushed");
        await rig.Guide.SkipAsync();

        rig.Finished.Should().Equal([(null, false)]);
        rig.Run("commit").Should().BeEmpty();
        rig.Run("push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Finishing_reloads_only_when_a_dotfile_was_added_and_reports_what_was_done()
    {
        var rig = await Build(gitStatus: "");
        rig.Transport.Expect(c => c.Arguments.Contains("--no-tty"), Results.Ok());
        rig.Guide.Toggle();

        await rig.Guide.ActivateAsync();
        await rig.Guide.SkipAsync();
        await rig.Guide.ActivateAsync();

        rig.Finished.Should().Equal([("Added 1 dotfile(s) to the spec repo.", true)]);
    }

    private static async Task<(GuideViewModel Guide, StatusRig.Rig Status, List<(string? Message, bool Reload)> Finished)> AfterDraft(string? lead = "Drafted.", bool dotfile = false)
    {
        CatalogItem Listed(string id) => new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = "brew" });
        var status = StatusRig.Build(items: [Listed("git"), Listed("jq")]);
        if (dotfile)
        {
            status.Transport.WithFile($"{status.Transport.Target.HomeDirectory}/.gitconfig", "x");
        }

        status.Transport.WithFile("/repo/Brewfile", "brew \"git\"\nbrew \"jq\"\n")
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(" M Brewfile\n"))
            .Expect(c => c.Arguments.Contains("get-url"), Results.Fail("no remote"));
        var finished = new List<(string?, bool)>();
        var guide = new GuideViewModel(new RepoActions(status.Workspace), lead, (m, r) => finished.Add((m, r)));
        await guide.LoadAsync();
        return (guide, status, finished);
    }

    [TestMethod]
    public async Task After_a_draft_it_opens_on_the_packages_all_ticked()
    {
        var (guide, _, _) = await AfterDraft();

        guide.Page.Should().Be(GuidePage.Packages);
        guide.Title.Should().StartWith("Step 1 of 2", "no dotfiles were found, so the save step comes next");
        guide.Packages.Select(p => p.Label).Should().Equal("brew git", "brew jq");
        guide.Packages.Should().OnlyContain(p => p.IsTicked, "the draft put them all in");
        guide.Hint.Should().Contain("keep them all");
    }

    [TestMethod]
    public async Task Coming_back_later_doesnt_ask_about_packages_again()
    {
        var (guide, _, _) = await AfterDraft(lead: null);

        guide.Page.Should().NotBe(GuidePage.Packages);
        guide.Title.Should().Be("Save this repo", "the save step on its own has no other steps to count");
    }

    [TestMethod]
    public async Task The_steps_are_numbered_among_the_ones_shown()
    {
        var (all, _, _) = await AfterDraft(dotfile: true);
        all.Title.Should().Be("Step 1 of 3 · Your packages");
        await all.SkipAsync();
        all.Title.Should().Be("Step 2 of 3 · Your dotfiles");
        await all.SkipAsync();
        all.Title.Should().Be("Step 3 of 3 · Save this repo");

        // No dotfiles found: the save step comes second, not third.
        var (noDotfiles, _, _) = await AfterDraft();
        noDotfiles.Title.Should().Be("Step 1 of 2 · Your packages");
        await noDotfiles.SkipAsync();
        noDotfiles.Title.Should().Be("Step 2 of 2 · Save this repo");

        // No packages page (not straight after a draft): the dotfiles come first.
        var dotfilesOnly = (await Build()).Guide;
        dotfilesOnly.Title.Should().Be("Step 1 of 2 · Your dotfiles");
        await dotfilesOnly.SkipAsync();
        dotfilesOnly.Title.Should().Be("Step 2 of 2 · Save this repo");
    }

    [TestMethod]
    public async Task Unticked_packages_leave_the_brewfile_and_the_guide_moves_on()
    {
        var (guide, status, finished) = await AfterDraft();

        guide.Move(1);
        guide.Toggle();
        guide.Hint.Should().Contain("leave out 1");
        await guide.ActivateAsync();

        status.Transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\n");
        guide.Page.Should().Be(GuidePage.Save);
        guide.Title.Should().StartWith("Step 2 of 2", "no dotfiles were found, so there's no step between");
        await guide.SkipAsync();
        await guide.SkipAsync();
        finished.Should().Equal([("Left jq out of the repo. It stays installed on this machine.", true)]);
    }

    [TestMethod]
    public async Task Keeping_them_all_writes_nothing()
    {
        var (guide, status, _) = await AfterDraft();

        await guide.ActivateAsync();

        status.Transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\nbrew \"jq\"\n");
    }

    [TestMethod]
    public async Task Moving_stops_at_the_ends_of_the_list()
    {
        var rig = await Build();

        rig.Guide.Move(1);
        rig.Guide.Selected.Should().BeSameAs(rig.Guide.Dotfiles[^1]);
        rig.Guide.Move(-5);
        rig.Guide.Selected.Should().BeSameAs(rig.Guide.Dotfiles[0]);
    }
}
