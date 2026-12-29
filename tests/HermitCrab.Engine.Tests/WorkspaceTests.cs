using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    private static bool Chezmoi(CommandRequest c, string verb) => c.Arguments.Contains(verb);

    private static FakeTransport Repo(string? spec = null) =>
        Register(new FakeTransport()
            .Expect(c => Chezmoi(c, "source-path"), Results.Ok("/repo\n"))
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\n"))
            .WithFile("/repo/Brewfile", "brew \"git\"\n")
            .WithFile("/repo/configuration.dsc.yaml", Fixture.Read("winget/configuration.dsc.yaml")), spec);

    private static FakeTransport Register(FakeTransport transport, string? spec) =>
        spec is null ? transport : transport.WithFile("/repo/hermitcrab.yaml", spec);

    [TestMethod]
    public async Task Loads_the_spec_and_every_native_file_from_the_repo_chezmoi_names()
    {
        var load = await Workspace.LoadAsync(Repo("items:\n  - id: git\n    kind: package\n    backend: brew\n    note: Version control.\n"));

        load.Diagnostics.Should().BeEmpty();
        var workspace = load.Workspace!;
        workspace.Context.SourceDirectory.Should().Be("/repo");
        workspace.Items.Select(i => i.Id).Should().Equal("git", ".zshrc", "Git.Git", "Microsoft.PowerShell", "jqlang.jq");
        workspace.Items[0].Item.Note.Should().Be("Version control.");
    }

    [TestMethod]
    public async Task A_repo_without_a_spec_still_lists_its_native_files_with_a_warning()
    {
        var load = await Workspace.LoadAsync(Repo());

        load.Workspace!.Items.Should().HaveCount(5);
        load.Diagnostics.Should().ContainSingle().Which.Message.Should().Be("No hermitcrab.yaml in /repo; showing only what the native files list.");
    }

    [TestMethod]
    public async Task An_invalid_spec_or_fleet_file_stops_the_load()
    {
        var badSpec = await Workspace.LoadAsync(Repo("items:\n  - id: a\n    kind: gadget\n"));
        badSpec.Workspace.Should().BeNull();
        badSpec.Source.Should().Be("/repo/hermitcrab.yaml");

        var badFleet = Repo().WithFile("/repo/fleet/test-mac.yaml", "manual: [\n");
        (await Workspace.LoadAsync(badFleet)).Workspace.Should().BeNull("saving over an unreadable fleet file would erase its ticks");
    }

    [TestMethod]
    public async Task Without_chezmoi_the_repo_must_be_named()
    {
        var load = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()));

        load.Workspace.Should().BeNull();
        load.Diagnostics.Single().Message.Should().Be("Couldn't find the spec repo: chezmoi isn't installed. Pass --source to name it.");
        load.ChezmoiNotFound.Should().BeTrue("on Windows, status and fix then read the PATH again");

        var answered = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.Fail("chezmoi: no source directory")));
        answered.Workspace.Should().BeNull();
        answered.ChezmoiNotFound.Should().BeFalse("chezmoi ran; the PATH wouldn't change its answer");

        var named = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()), "/elsewhere");
        named.Workspace!.Context.SourceDirectory.Should().Be("/elsewhere");
        named.Diagnostics.Select(d => d.Message).Should().Contain("Dotfiles aren't listed: chezmoi isn't installed here (couldn't start it).");
    }

    [TestMethod]
    public async Task HermitCrabs_own_files_are_not_dotfiles_and_a_missing_chezmoiignore_is_flagged()
    {
        var transport = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\nBrewfile\nhermitcrab.yaml\nfleet/test-mac.yaml\n"))
            .WithFile("/repo/Brewfile", "brew \"git\"\n");

        var load = await Workspace.LoadAsync(transport, "/repo");

        load.Workspace!.Items.Select(i => i.Id).Should().Equal(".zshrc", "git");
        load.Diagnostics.Select(d => d.Message).Should().Contain(
            "chezmoi manages HermitCrab's own files as dotfiles (Brewfile, hermitcrab.yaml, fleet/test-mac.yaml). " +
            "Add hermitcrab.yaml, Brewfile, configuration.dsc.yaml and fleet/** to .chezmoiignore.");
    }

    [TestMethod]
    public async Task Ticking_saves_the_fleet_file_and_the_workspace_sees_it_at_once()
    {
        var transport = Repo("items:\n  - id: signin\n    kind: manual\n  - id: folder\n    kind: wish\n");
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
var on = new DateOnly(2026, 10, 29);

        (await workspace.TickAsync("signin", on)).Should().BeTrue();
        (await workspace.TickAsync("folder", on)).Should().BeTrue();
        (await workspace.TickAsync("signin", on)).Should().BeFalse("already ticked that day: nothing to write");

        workspace.Context.Fleet.IsTicked("signin").Should().BeTrue();
        transport.Files["/repo/fleet/test-mac.yaml"].Should().Contain("  signin: 2026-10-29\n").And.Contain("  folder: 2026-10-29\n");

        (await workspace.UntickAsync("folder")).Should().BeTrue();
        workspace.Context.Fleet.IsTicked("folder").Should().BeFalse();
        (await Workspace.LoadAsync(transport)).Workspace!.Context.Fleet.IsTicked("signin").Should().BeTrue("it was saved, not just held");
    }

    [TestMethod]
    public async Task Only_manual_steps_and_wishes_can_be_ticked()
    {
        var workspace = (await Workspace.LoadAsync(Repo())).Workspace!;

        await FluentActions.Awaiting(() => workspace.TickAsync("git", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("`git` isn't a manual step or wish, so it can't be ticked.");
        await FluentActions.Awaiting(() => workspace.TickAsync("no-such-item", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [TestMethod]
    public async Task A_tick_and_a_check_written_at_once_both_survive()
    {
        var transport = Repo("items:\n  - id: signin\n    kind: manual\n");
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();
        transport.WriteDelay = TimeSpan.FromMilliseconds(200);   // so the two writes truly overlap

        await Task.WhenAll(
            Task.Run(() => workspace.TickAsync("signin", new DateOnly(2026, 10, 29))),
            Task.Run(() => workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)));

        var saved = (await Workspace.LoadAsync(transport)).Workspace!.Context.Fleet;
        saved.IsTicked("signin").Should().BeTrue();
        saved.LastResult("git").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Fixes_run_one_at_a_time_and_stream_their_output()
    {
        var running = 0;
        var mostAtOnce = 0;
        var transport = Repo().Expect(c => c.Arguments.Contains("apply"), _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostAtOnce, now);
            Thread.Sleep(200);   // a chezmoi apply that takes a while
            Interlocked.Decrement(ref running);
            return Results.Ok("(e2e) caps mapped\nwrote ~/.zshrc\n");
        });
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
        var zshrc = workspace.Items.Single(i => i.Id == ".zshrc");
        var plan = new HermitCrab.Engine.Fix.FixPlan(
            [new HermitCrab.Engine.Fix.FixAction("Overwrite ~/.zshrc", "/Users/tester/.zshrc", [], [zshrc])], []);
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();

        var outcomes = await Task.WhenAll(
            Task.Run(() => workspace.ApplyFixAsync(plan, lines.Enqueue)),
            Task.Run(() => workspace.ApplyFixAsync(plan, lines.Enqueue)));

        outcomes.Should().OnlyContain(o => o.Ok);
        mostAtOnce.Should().Be(1, "two chezmoi apply runs must never overlap");
        lines.Should().Equal("(e2e) caps mapped", "wrote ~/.zshrc", "(e2e) caps mapped", "wrote ~/.zshrc");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    [TestMethod]
    public async Task The_spec_repos_branch_and_commit_are_read_from_git()
    {
        var onBranch = Repo().Expect(c => c.Executable == "git" && c.Arguments.Contains("rev-parse"), Results.Ok("4f2a1c\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("branch"), Results.Ok("main\n"));
        (await Workspace.LoadAsync(onBranch)).Workspace!.Revision!.ToString().Should().Be("main@4f2a1c");
        onBranch.Calls.First(c => c.Executable == "git").Arguments.Should().StartWith(["-C", "/repo"]);

        var detached = Repo().Expect(c => c.Executable == "git" && c.Arguments.Contains("rev-parse"), Results.Ok("4f2a1c\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("branch"), Results.Ok(""));
        (await Workspace.LoadAsync(detached)).Workspace!.Revision!.ToString().Should().Be("4f2a1c");

        var notGit = Repo().Expect(c => c.Executable == "git", Results.Fail("fatal: not a git repository"));
        (await Workspace.LoadAsync(notGit)).Workspace!.Revision.Should().BeNull();
    }

    [TestMethod]
    public async Task A_recheck_sees_a_tick_made_moments_before()
    {
        var workspace = (await Workspace.LoadAsync(Repo("items:\n  - id: signin\n    kind: manual\n"))).Workspace!;
        var signin = workspace.Items.Single(i => i.Id == "signin");

        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Manual);
        await workspace.TickAsync("signin", new DateOnly(2026, 10, 29));
        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task Recording_skips_the_write_when_only_the_timestamp_would_change()
    {
        var transport = Repo();
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();

        (await workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)).Should().BeTrue();
        transport.Files.Should().ContainKey("/repo/fleet/test-mac.yaml");

        var reloaded = (await Workspace.LoadAsync(transport)).Workspace!;
        (await reloaded.RecordAsync(results, DateTimeOffset.UtcNow)).Should().BeFalse("nothing changed but the time");
        (await reloaded.RecordAsync([results[0] with { State = ItemState.Drifted }, .. results.Skip(1)], DateTimeOffset.UtcNow)).Should().BeTrue();
    }

    private const string ProfileSpec = """
        items:
          - id: docker-signin
            kind: manual
            profiles: [standard]
          - id: shared-step
            kind: manual
        """;

    private static FakeTransport WithProfiles(string? machineProfile) =>
        Repo(ProfileSpec)
            .WithFile("/repo/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]))
            .WithFile("/repo/Brewfile.standard", "cask \"slack\"\n")
            .WithFile("/repo/Brewfile.minimal-dev", "brew \"neovim\"\n")
            .Expect(c => Chezmoi(c, "data"), Results.Ok(machineProfile is null ? "{}" : $$"""{"profile":"{{machineProfile}}"}"""));

    [TestMethod]
    public async Task A_machines_profile_comes_from_chezmoi_and_every_profiles_packages_are_listed()
    {
        var load = await Workspace.LoadAsync(WithProfiles("standard"));

        load.Diagnostics.Should().BeEmpty();
        var workspace = load.Workspace!;
        workspace.Profile.Should().Be("standard");
        workspace.RepoProfiles.Should().Equal("standard", "minimal-dev");
        workspace.HasProfiles.Should().BeTrue();
        workspace.Items.Single(i => i.Id == "slack").Native!.File.Should().Be("Brewfile.standard");
        workspace.Items.Single(i => i.Id == "neovim").Item.Profiles.Should().Equal("minimal-dev");
    }

    [TestMethod]
    public async Task What_another_profile_has_is_cant_check_here_and_what_every_profile_shares_is_checked()
    {
        var workspace = (await Workspace.LoadAsync(WithProfiles("minimal-dev"))).Workspace!;
        var items = workspace.Items.Where(i => i.Id is "docker-signin" or "slack" or "shared-step").ToList();

        var results = (await workspace.CheckAsync(items).ToListAsync()).ToDictionary(r => r.Id, r => (r.State, r.Summary));

        results["docker-signin"].Should().Be((ItemState.CantCheckHere, "Only for the standard profile; this machine is minimal-dev."));
        results["slack"].Should().Be((ItemState.CantCheckHere, "Only for the standard profile; this machine is minimal-dev."));
        results["shared-step"].State.Should().Be(ItemState.Manual);
    }

    [TestMethod]
    public async Task A_package_added_for_another_profile_creates_its_brewfile_and_is_cant_check_here()
    {
        var transport = Repo(ProfileSpec)
            .WithFile("/repo/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]))
            .Expect(c => Chezmoi(c, "data"), Results.Ok("""{"profile":"standard"}"""));
        var actions = new RepoActions((await Workspace.LoadAsync(transport)).Workspace!);
        var jq = new PackageRef(PackageSourceKind.BrewFormula, "jq");

        var destinations = await actions.PackageDestinationsAsync(jq);
        var result = await actions.AddPackageAsync(new PackageHit(jq, "jq"), destinations[^1]);

        destinations[^1].Should().Be(new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false));
        result.Problem.Should().BeNull();
        result.Summary.Should().StartWith("Added brew \"jq\" to Brewfile.minimal-dev.")
            .And.EndWith("Nothing is installed here: it's for minimal-dev machines, so here it shows as \"can't check here\".");
        transport.Files["/repo/Brewfile.minimal-dev"].Should().Be("brew \"jq\"\n");
        transport.Files.Should().NotContainKey("/repo/Brewfile.standard");
        var reloaded = (await Workspace.LoadAsync(transport)).Workspace!;
        var item = reloaded.Items.Single(i => i.Id == "jq");
        (await reloaded.CheckAsync([item]).ToListAsync()).Single().Should().BeEquivalentTo(new
        {
            State = ItemState.CantCheckHere, Summary = "Only for the minimal-dev profile; this machine is standard.",
        });
    }

    [TestMethod]
    public async Task A_machine_with_no_profile_yet_checks_only_what_every_profile_shares_and_says_so()
    {
        var load = await Workspace.LoadAsync(WithProfiles(null));
        var workspace = load.Workspace!;

        workspace.Profile.Should().BeNull();
        load.Diagnostics.Select(d => d.Message).Should().Contain(
            "This repo has profiles (standard, minimal-dev), but this machine has none in chezmoi's config, so only what every profile shares is checked. `chezmoi init` asks for one.");
        var signin = workspace.Items.Single(i => i.Id == "docker-signin");
        (await workspace.CheckAsync([signin]).ToListAsync()).Single().Summary.Should().Be("Only for the standard profile; this machine has no profile set.");
    }

    [TestMethod]
    public async Task A_profile_the_repo_doesnt_offer_is_flagged_on_the_machine_and_on_an_item()
    {
        var transport = WithProfiles("travel").WithFile("/repo/hermitcrab.yaml", "items:\n  - id: kiosk\n    kind: manual\n    profiles: [kiosk]\n");

        var load = await Workspace.LoadAsync(transport);

        load.Diagnostics.Select(d => d.Message).Should().Contain([
            "This machine's profile, travel, isn't one the repo's .chezmoi.toml.tmpl offers (standard, minimal-dev).",
            "Item `kiosk` is for the kiosk profile, which .chezmoi.toml.tmpl doesn't offer (standard, minimal-dev).",
        ]);
    }

    /// <summary>cubic on #13: a repo with profiles: in its spec but no question still has those profiles' files read,
    /// so their packages show as can't check here rather than vanishing.</summary>
    [TestMethod]
    public async Task A_profile_named_only_in_the_spec_has_its_packages_listed()
    {
        var transport = Repo("items:\n  - id: kiosk-signin\n    kind: manual\n    profiles: [kiosk]\n")
            .WithFile("/repo/Brewfile.kiosk", "cask \"kiosk-browser\"\n")
            .Expect(c => Chezmoi(c, "data"), Results.Ok("""{"profile":"standard"}"""));

        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;

        var kiosk = workspace.Items.Single(i => i.Id == "kiosk-browser");
        kiosk.Item.Profiles.Should().Equal("kiosk");
        (await workspace.CheckAsync([kiosk]).ToListAsync()).Single().Summary.Should().Be("Only for the kiosk profile; this machine is standard.");
    }

    /// <summary>Baz on #13: on a Mac, profiles differing only in case name one file, which is listed once.</summary>
    [TestMethod]
    public async Task Profiles_differing_only_in_case_list_their_file_once_on_a_mac()
    {
        var transport = Repo("items: []\n")
            .WithFile("/repo/.chezmoi.toml.tmpl", Profiles.Template(["Work", "work"]))
            .WithFile("/repo/Brewfile.Work", "cask \"slack\"\n")
            .WithFile("/repo/Brewfile.work", "cask \"slack\"\n")   // the same file, as a case-insensitive disk has it
            .Expect(c => Chezmoi(c, "data"), Results.Ok("""{"profile":"work"}"""));

        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;

        var slack = workspace.Items.Should().ContainSingle(i => i.Id == "slack").Which;
        slack.Native!.File.Should().Be("Brewfile.work", "read as this machine's spelling");
        slack.Item.AppliesToProfile("work").Should().BeTrue();
    }

    /// <summary>A repo with no profiles must behave as it always has: not even one more command.</summary>
    [TestMethod]
    public async Task A_repo_without_profiles_never_asks_chezmoi_for_one()
    {
        var transport = Repo("items:\n  - id: signin\n    kind: manual\n");

        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("data"));
        workspace.Profile.Should().BeNull();
        workspace.HasProfiles.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_profiles_brewfile_managed_as_a_dotfile_is_flagged_with_the_patterns_to_ignore()
    {
        var transport = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\nBrewfile.standard\n"));

        var load = await Workspace.LoadAsync(transport, "/repo");

        load.Workspace!.Items.Select(i => i.Id).Should().Equal(".zshrc");
        load.Diagnostics.Select(d => d.Message).Should().Contain(
            "chezmoi manages HermitCrab's own files as dotfiles (Brewfile.standard). " +
            "Add hermitcrab.yaml, Brewfile, configuration.dsc.yaml, Brewfile.*, configuration.*.dsc.yaml and fleet/** to .chezmoiignore.");
    }

    /// <summary>mise's config is a dotfile, maybe a template: its tools are what chezmoi renders for this machine.</summary>
    [TestMethod]
    public async Task Mises_tools_come_from_its_config_as_chezmoi_renders_it()
    {
        var transport = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\n.config/mise/config.toml\n"))
            .Expect(c => Chezmoi(c, "cat"), Results.Ok("[tools]\nnode = \"22\"\n\"npm:prettier\" = \"latest\"\n"));

        var load = await Workspace.LoadAsync(transport, "/repo");

        load.Workspace!.Items.Select(i => (i.Id, i.Item.Backend)).Should().Equal(
            (".zshrc", null), (".config/mise/config.toml", null), ("node", PackageBackend.Mise), ("npm:prettier", PackageBackend.Mise));
        transport.Calls.Single(c => Chezmoi(c, "cat")).Arguments.Should().Equal("--source", "/repo", "--no-tty", "cat", "/Users/tester/.config/mise/config.toml");
    }

    [TestMethod]
    public async Task A_mise_config_chezmoi_cant_render_is_a_warning_and_one_it_doesnt_manage_isnt_read()
    {
        var broken = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".config/mise/config.toml\n"))
            .Expect(c => Chezmoi(c, "cat"), Results.Fail("chezmoi: template: dot_config/mise/config.toml.tmpl:3: function \"nope\" not defined"));

        var load = await Workspace.LoadAsync(broken, "/repo");

        load.Workspace!.Items.Should().NotContain(i => i.Item.Backend == PackageBackend.Mise);
        load.Diagnostics.Select(d => d.Message).Should().Contain(
            "mise's tools aren't listed: chezmoi couldn't render ~/.config/mise/config.toml: chezmoi: template: dot_config/mise/config.toml.tmpl:3: function \"nope\" not defined");

        var unmanaged = Repo();
        await Workspace.LoadAsync(unmanaged);
        unmanaged.Calls.Should().NotContain(c => Chezmoi(c, "cat"));
    }
}
