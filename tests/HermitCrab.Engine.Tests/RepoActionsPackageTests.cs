using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsPackageTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Brewfile = "/repo/Brewfile";
    private const string Winget = "/repo/configuration.dsc.yaml";

    private static RepoActions Build(FakeTransport transport, string? profile = null, TargetOs os = TargetOs.MacOS, params CatalogItem[] items)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        return new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")) { Profile = profile }, items, []));
    }

    private static FakeTransport Repo() => new FakeTransport()
        .WithFile(Spec, "items: []\n")
        .WithFile(Brewfile, "brew \"git\"\n")
        .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n")
        .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

    private static PackageHit Hit(PackageSourceKind kind, string id, string? channel = null) =>
        new(new PackageRef(kind, id) { Channel = channel }, id);

    private static PackageDestination Shared(string file = "Brewfile") => new(file, null);

    [TestMethod]
    public async Task A_formula_is_a_brew_line_at_the_end_of_the_brewfile_and_nothing_else_is_written()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared());

        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Added brew \"ripgrep\" to Brewfile. It shows as missing until f installs it.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_note_becomes_a_package_item_the_spec_loader_reads_back()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewCask, "firefox"), Shared(), "For \"work\" sites");

        result.Summary.Should().StartWith("Added cask \"firefox\" to Brewfile, with its note in hermitcrab.yaml.");
        transport.Files[Brewfile].Should().EndWith("cask \"firefox\"\n");
        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single().Should().BeEquivalentTo(new
        {
            Id = "firefox", Kind = ItemKind.Package, Backend = (PackageBackend?)PackageBackend.Brew, Note = "For \"work\" sites",
        });
    }

    [TestMethod]
    [DataRow(PackageSourceKind.BrewFormula, "ripgrep", "Brewfile", false)]
    [DataRow(PackageSourceKind.BrewCask, "firefox", "Brewfile", true)]
    [DataRow(PackageSourceKind.Winget, "Mozilla.Firefox", "configuration.dsc.yaml", false)]
    public async Task A_stage_needs_no_note_and_a_staged_cask_is_for_macs_since_linux_would_stop_at_it(PackageSourceKind kind, string id, string file, bool macOnly)
    {
        var transport = Repo().WithFile(Winget, GitOnly);

        var result = await Build(transport).AddPackageAsync(Hit(kind, id), Shared(file), stage: 20);

        result.Summary.Should().Contain($"to {file}, with its stage in hermitcrab.yaml.");
        var item = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();
        (item.Id, item.Stage, item.Note).Should().Be((id, 20, null));
        item.Os.Should().Equal(macOnly ? [TargetOs.MacOS] : Array.Empty<TargetOs>());
    }

    [TestMethod]
    public async Task A_stage_the_package_file_cant_be_split_for_is_refused_before_anything_is_written()
    {
        const string conditional = "if OS.mac?\n  brew \"git\"\nend\n";
        var transport = Repo().WithFile(Brewfile, conditional);

        var staged = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared(), stage: 20);

        staged.Problem.Should().StartWith("ripgrep can't have a stage in Brewfile: Can't safely separate Brewfile line 1.");
        transport.Files[Brewfile].Should().Be(conditional);
        transport.Files[Spec].Should().Be("items: []\n");
        (await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared())).Ok.Should().BeTrue("only a stage needs the split");
    }

    [TestMethod]
    [DataRow(10, false)]
    [DataRow(20, true)]
    public async Task An_item_the_spec_has_already_keeps_its_stage_so_another_is_refused(int existing, bool ok)
    {
        var spec = $"items:\n  - id: ripgrep\n    kind: package\n    backend: brew\n    stage: {existing}\n";
        var transport = Repo().WithFile(Spec, spec);

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared(), stage: 20);

        result.Ok.Should().Be(ok);
        transport.Files[Spec].Should().Be(spec);
        transport.Files[Brewfile].Contains("ripgrep").Should().Be(ok);
    }

    [TestMethod]
    public async Task With_a_profile_its_brewfile_follows_the_shared_one_and_is_created_with_its_ignore_pattern()
    {
        var transport = Repo();
        var actions = Build(transport, "work");

        var destinations = await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"));
        var result = await actions.AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "jq"), destinations[1]);

        destinations.Should().Equal(new PackageDestination("Brewfile", null), new PackageDestination("Brewfile.work", "work"));
        result.Summary.Should().StartWith("Added brew \"jq\" to Brewfile.work.");
        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"jq\"\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
        transport.Files["/repo/.chezmoiignore"].Should().Be("hermitcrab.yaml\nBrewfile\nBrewfile.*\n");
    }

    /// <summary>The install script runs only the files the repo has, so a profile's file is offered with no shared one
    /// beside it; beside a script drafted before that, which includes the shared file whatever, it isn't.</summary>
    [TestMethod]
    public async Task A_profile_file_needs_no_shared_one_unless_an_older_script_reads_it_and_mises_config_has_none()
    {
        var transport = new FakeTransport();
        var actions = Build(transport, "work");

        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"))).Should().Equal(
            new PackageDestination("Brewfile", null), new PackageDestination("Brewfile.work", "work"));
        transport.WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", Setup.OlderPackageScripts.Brew);
        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"))).Should().Equal(new PackageDestination("Brewfile", null));
        (await actions.AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "jq"), new PackageDestination("Brewfile.work", "work"))).Problem.Should().Be(
            "jq can't go in Brewfile.work yet: the repo has no Brewfile, which its install script reads first. Choose every machine to add it.");
        transport.Files.Should().NotContainKey("/repo/Brewfile.work");
        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.Mise, "jq"))).Should().Equal(new PackageDestination("mise's config", null));
        (await Build(Repo(), "../x").PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"))).Should().HaveCount(1);
    }

    [TestMethod]
    public async Task A_repo_with_no_profiles_offers_only_the_shared_file()
    {
        var actions = Build(Repo());

        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"))).Should().Equal(new PackageDestination("Brewfile", null));
        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.Winget, "jqlang.jq"))).Should().Equal(new PackageDestination("configuration.dsc.yaml", null));
    }

    [TestMethod]
    public async Task Every_profile_follows_the_shared_file_this_machines_first_and_the_others_dont_apply_here()
    {
        var transport = Repo().WithFile(Winget, GitOnly);
        transport.Target = transport.Target with { Os = TargetOs.MacOS, HomeDirectory = "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t")) { Profile = "standard" };
        var actions = new RepoActions(new Workspace(context, [], []) { RepoProfiles = ["minimal-dev", "Standard", "travel"] });

        var brew = await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"));
        var winget = await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.Winget, "jqlang.jq"));

        // Standard is this machine's on a Mac's disk, where Brewfile.Standard and Brewfile.standard are one file.
        brew.Should().Equal(
            new PackageDestination("Brewfile", null),
            new PackageDestination("Brewfile.standard", "standard"),
            new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false),
            new PackageDestination("Brewfile.travel", "travel", ThisMachine: false));
        winget.Select(d => d.File).Should().Equal("configuration.dsc.yaml", "configuration.standard.dsc.yaml", "configuration.minimal-dev.dsc.yaml", "configuration.travel.dsc.yaml");
    }

    [TestMethod]
    public async Task A_machine_with_no_profile_yet_is_offered_the_repos_profiles_none_of_them_its_own()
    {
        var transport = Repo();
        transport.Target = transport.Target with { Os = TargetOs.MacOS, HomeDirectory = "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        var actions = new RepoActions(new Workspace(context, [], []) { RepoProfiles = ["standard"] });

        (await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.BrewFormula, "jq"))).Should().Equal(
            new PackageDestination("Brewfile", null), new PackageDestination("Brewfile.standard", "standard", ThisMachine: false));
    }

    [TestMethod]
    public async Task A_package_for_another_profile_is_written_to_its_file_and_says_nothing_is_installed_here()
    {
        var transport = Repo().WithFile("/repo/Brewfile.minimal-dev", "brew \"neovim\"\n");
        var hit = Hit(PackageSourceKind.BrewFormula, "jq") with { Installed = false };

        var result = await Build(transport, "standard").AddPackageAsync(hit, new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false));

        result.Summary.Should().Be("Added brew \"jq\" to Brewfile.minimal-dev. Nothing is installed here: it's for minimal-dev machines, so here it shows as \"can't check here\".");
        transport.Files["/repo/Brewfile.minimal-dev"].Should().Be("brew \"neovim\"\nbrew \"jq\"\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    /// <summary>The script is a before_ one, so on a clean machine packages install before anything that needs them.</summary>
    [TestMethod]
    public async Task A_repo_with_no_brewfile_gets_one_with_its_before_install_script_and_ignore_line()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "jq"), Shared());

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"jq\"\n");
        transport.Files["/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"].Should().Be(RepoSetup.BrewScript);
        transport.Files.Keys.Should().NotContain(k => k.Contains("run_onchange_install-packages", StringComparison.Ordinal));
        transport.Files["/repo/.chezmoiignore"].Should().Be("Brewfile\n");
    }

    [TestMethod]
    public async Task A_repo_with_no_winget_configuration_gets_one_with_its_before_install_script()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.Winget, "Mozilla.Firefox", "winget"), Shared("configuration.dsc.yaml"));

        result.Problem.Should().BeNull();
        WingetConfigurationParser.Parse(transport.Files[Winget]).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        transport.Files["/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl"].Should().Be(RepoSetup.WingetScript);
        transport.Files.Keys.Should().NotContain(k => k.Contains("run_onchange_install-packages", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task A_package_any_file_lists_already_is_refused_with_where_and_nothing_is_written()
    {
        var transport = Repo();
        var listed = new CatalogItem(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("ripgrep") { Subtype = "brew", File = "Brewfile.work", Profile = "work" });

        var result = await Build(transport, "work", items: listed).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared(), "note");

        result.Problem.Should().Be("ripgrep is already in Brewfile.work.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_package_in_one_profiles_file_can_go_in_anothers_but_not_its_own_or_the_shared_one()
    {
        var transport = Repo().WithFile("/repo/Brewfile.standard", "brew \"neovim\"\n");
        var listed = new CatalogItem(new SpecItem("neovim", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["standard"] },
            new NativeEntry("neovim") { Subtype = "brew", File = "Brewfile.standard", Profile = "standard" });
        var actions = Build(transport, "standard", items: listed);
        var neovim = Hit(PackageSourceKind.BrewFormula, "neovim");

        var shared = await actions.AddPackageAsync(neovim, Shared());
        var own = await actions.AddPackageAsync(neovim, new PackageDestination("Brewfile.standard", "standard"));
        var other = await actions.AddPackageAsync(neovim, new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false));

        shared.Problem.Should().Be("neovim is already in Brewfile.standard.");
        own.Problem.Should().Be("neovim is already in Brewfile.standard.");
        other.Problem.Should().BeNull();
        transport.Files["/repo/Brewfile.minimal-dev"].Should().Be("brew \"neovim\"\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task A_package_in_the_shared_file_is_refused_for_every_profile()
    {
        var transport = Repo();
        var listed = new CatalogItem(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("git") { Subtype = "brew", File = "Brewfile" });

        var result = await Build(transport, "standard", items: listed).AddPackageAsync(
            Hit(PackageSourceKind.BrewFormula, "git"), new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false));

        result.Problem.Should().Be("git is already in Brewfile.");
        transport.Files.Should().NotContainKey("/repo/Brewfile.minimal-dev");
    }

    /// <summary>The catalog keeps this machine's profile's entry as the item's own, with no profiles since the shared
    /// file lists it too.</summary>
    [TestMethod]
    public async Task A_package_in_the_shared_file_and_this_profiles_is_refused_for_another_profile()
    {
        var transport = Repo().WithFile("/repo/Brewfile.standard", "brew \"git\"\n");
        var listed = new CatalogItem(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("git") { Subtype = "brew", File = "Brewfile.standard", Profile = "standard" });

        var result = await Build(transport, "standard", items: listed).AddPackageAsync(
            Hit(PackageSourceKind.BrewFormula, "git"), new PackageDestination("Brewfile.minimal-dev", "minimal-dev", ThisMachine: false));

        result.Problem.Should().Be("git is already in Brewfile.standard.");
        transport.Files.Should().NotContainKey("/repo/Brewfile.minimal-dev");
    }

    [TestMethod]
    public async Task A_cask_with_a_listed_formulas_name_is_refused_since_one_name_is_one_item()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"docker\"\n");

        var cask = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewCask, "docker"), Shared());
        var formula = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "docker"), Shared());

        cask.Problem.Should().Be("the Brewfile has brew \"docker\" already, and HermitCrab keeps one item per name, so cask \"docker\" can't go beside it.");
        formula.Problem.Should().Be("docker is already in Brewfile.");
        transport.Files[Brewfile].Should().Be("brew \"docker\"\n");
    }

    [TestMethod]
    [DataRow(PackageSourceKind.BrewFormula, "x\" ; system \"rm")]
    [DataRow(PackageSourceKind.BrewCask, "two words")]
    [DataRow(PackageSourceKind.Winget, "Evil.Id\n    source: elsewhere")]
    [DataRow(PackageSourceKind.Mise, "node\" = \"1")]
    public async Task A_name_that_isnt_a_package_name_is_never_written(PackageSourceKind kind, string id)
    {
        var transport = Repo().WithFile(Winget, "properties:\n  resources:\n");

        var result = await Build(transport).AddPackageAsync(Hit(kind, id), Shared(kind == PackageSourceKind.Winget ? "configuration.dsc.yaml" : "Brewfile"));

        result.Problem.Should().Contain("isn't written like a package name");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    [DataRow(PackageSourceKind.BrewFormula, "homebrew/cask-fonts/font-fira-code", true)]
    [DataRow(PackageSourceKind.BrewFormula, "python@3.14", true)]
    [DataRow(PackageSourceKind.BrewFormula, "a/b/c/d", false)]
    [DataRow(PackageSourceKind.Winget, "9NZVDKPMR9RD", true)]
    [DataRow(PackageSourceKind.Winget, "ARP\\Machine\\X86\\Copilot", false)]
    [DataRow(PackageSourceKind.Mise, "aqua:BurntSushi/ripgrep", true)]
    [DataRow(PackageSourceKind.Mise, "-rf", false)]
    public void Package_names_each_manager_uses_are_writable_and_nothing_else(PackageSourceKind kind, string id, bool writable) =>
        new PackageRef(kind, id).IsWritable.Should().Be(writable);

    // ---- Mac App Store apps ----

    private static PackageHit App(string name, long id, bool? installed = null) =>
        new(new PackageRef(PackageSourceKind.MasApp, name) { AppStoreId = id }, name) { Installed = installed };

    [TestMethod]
    public async Task An_app_store_app_is_a_mas_line_with_its_store_number_at_the_end_of_the_brewfile()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(App("Microsoft Remote Desktop", 1295203466), Shared());

        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Added mas \"Microsoft Remote Desktop\", id: 1295203466 to Brewfile. It shows as missing until f installs it.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nmas \"Microsoft Remote Desktop\", id: 1295203466\n");
        transport.Files[Spec].Should().Be("items: []\n");
        BrewfileParser.Parse(transport.Files[Brewfile]).Entries.Should().ContainSingle(e => e.Subtype == "mas" && e.Id == "Microsoft Remote Desktop");
    }

    [TestMethod]
    public async Task A_staged_app_store_app_is_for_macs_and_keeps_its_name_as_its_item_id()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(App("Xcode", 497799835), Shared(), stage: 20);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nmas \"Xcode\", id: 497799835\n");
        var item = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();
        (item.Id, item.Backend, item.Stage).Should().Be(("Xcode", (PackageBackend?)PackageBackend.Brew, 20));
        item.Os.Should().Equal(TargetOs.MacOS);
    }

    [TestMethod]
    public async Task An_app_store_app_with_a_space_in_its_name_takes_a_note_and_stage()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(App("1Password for Safari", 1569813296), Shared(), "For work", stage: 20);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nmas \"1Password for Safari\", id: 1569813296\n");
        var item = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();
        (item.Id, item.Backend, item.Stage, item.Note).Should().Be(("1Password for Safari", (PackageBackend?)PackageBackend.Brew, 20, "For work"));
        item.Os.Should().Equal(TargetOs.MacOS);
    }

    [TestMethod]
    public async Task An_app_store_app_the_brewfile_has_already_is_refused_and_an_installed_one_says_so()
    {
        var transport = Repo().WithFile(Brewfile, "mas \"Xcode\", id: 497799835\n");
        var listed = new CatalogItem(new SpecItem("Xcode", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("Xcode") { Subtype = "mas", File = "Brewfile" });

        var again = await Build(transport, items: listed).AddPackageAsync(App("Xcode", 497799835), Shared());
        var pages = await Build(transport, items: listed).AddPackageAsync(App("Pages", 409201541, installed: true), Shared());

        again.Problem.Should().Be("Xcode is already in Brewfile.");
        pages.Summary.Should().Be("Added mas \"Pages\", id: 409201541 to Brewfile. It's installed here already.");
        transport.Files[Brewfile].Should().Be("mas \"Xcode\", id: 497799835\nmas \"Pages\", id: 409201541\n");
    }

    [TestMethod]
    public async Task An_app_store_app_the_brewfile_has_under_another_name_is_the_same_app_by_its_number()
    {
        const string brewfile = "mas \"Remote Desktop\", id: 1295203466\n";
        var transport = Repo().WithFile(Brewfile, brewfile);
        var listed = BrewfileParser.Parse(brewfile).Entries.Single();
        var item = new CatalogItem(new SpecItem(listed.Id, ItemKind.Package) { Backend = PackageBackend.Brew }, listed);
        var renamed = App("Microsoft Remote Desktop", 1295203466);

        var known = await Build(transport, items: item).AddPackageAsync(renamed, Shared());
        var unknown = await Build(transport).AddPackageAsync(renamed, Shared());

        known.Problem.Should().Be("Microsoft Remote Desktop is already in Brewfile.", "the search marks it listed by its number too");
        unknown.Problem.Should().Be("the Brewfile has this app already, as mas \"Remote Desktop\", so mas \"Microsoft Remote Desktop\", id: 1295203466 isn't added beside it.");
        transport.Files[Brewfile].Should().Be(brewfile);
    }

    [TestMethod]
    [DataRow("Bad \"Quote\"", 1L)]
    [DataRow("Xcode", 0L)]
    public async Task An_app_store_name_that_would_break_the_ruby_string_or_has_no_number_is_never_written(string name, long id)
    {
        var transport = Repo();

        var result = await Build(transport).AddPackageAsync(App(name, id), Shared());

        result.Problem.Should().Contain("isn't written like a package name");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public void An_app_store_app_is_for_macos_only() =>
        (Build(Repo(), os: TargetOs.Linux).OtherOs(App("Xcode", 497799835).Ref), Build(Repo()).OtherOs(App("Xcode", 497799835).Ref)).Should().Be(("macOS", null));

    private const string GitOnly = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    [TestMethod]
    public async Task A_winget_package_goes_in_the_shared_configuration_or_a_profiles_when_asked()
    {
        var transport = Repo().WithFile(Winget, GitOnly);
        // On a Mac, for its paths: the writer is the same on every OS.
        var actions = Build(transport, "work");

        var destinations = await actions.PackageDestinationsAsync(new PackageRef(PackageSourceKind.Winget, "BurntSushi.ripgrep.MSVC"));
        var shared = await actions.AddPackageAsync(Hit(PackageSourceKind.Winget, "BurntSushi.ripgrep.MSVC", "winget"), destinations[0]);
        var work = await actions.AddPackageAsync(Hit(PackageSourceKind.Winget, "Mozilla.Firefox", "winget"), destinations[1]);

        destinations.Select(d => d.File).Should().Equal("configuration.dsc.yaml", "configuration.work.dsc.yaml");
        shared.Summary.Should().StartWith("Added BurntSushi.ripgrep.MSVC (from winget) to configuration.dsc.yaml.");
        WingetConfigurationParser.Parse(transport.Files[Winget]).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "BurntSushi.ripgrep.MSVC");
        transport.Files[Winget].Should().EndWith("      id: BurntSushi.ripgrep.MSVC\n      settings:\n        id: BurntSushi.ripgrep.MSVC\n        source: winget\n");
        work.Problem.Should().BeNull();
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.work.dsc.yaml"]).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        transport.Files["/repo/.chezmoiignore"].Should().Contain("configuration.*.dsc.yaml\n");
    }

    /// <summary><c>resources: []</c>, as removing the last package leaves it, becomes a block list again: the resource goes
    /// under the key, a level deeper, in the file's line endings, and the key's comment and every other line stay.</summary>
    [TestMethod]
    [DataRow("properties:\n  configurationVersion: 0.2.0\n  resources: []\n", GitOnly, false)]
    [DataRow("properties:\n  configurationVersion: 0.2.0\n  resources: []\n", GitOnly, true)]
    [DataRow("properties:\n  resources: [ ] # mine\n  configurationVersion: 0.2.0",
        "properties:\n  resources: # mine\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n  configurationVersion: 0.2.0", false)]
    public async Task A_winget_package_added_to_an_empty_resources_list_makes_it_a_block_list(string yaml, string expected, bool crlf)
    {
        var transport = Repo().WithFile(Winget, crlf ? yaml.Replace("\n", "\r\n") : yaml);

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.Winget, "Git.Git", "winget"), Shared("configuration.dsc.yaml"));

        result.Problem.Should().BeNull();
        transport.Files[Winget].Should().Be(crlf ? expected.Replace("\n", "\r\n") : expected);
        WingetConfigurationParser.Parse(transport.Files[Winget]).Packages.Single().ResourceId.Should().Be("Git.Git");
    }

    /// <summary>Removing the only package and adding it back gives the file it started as, LF or CRLF, shared or a profile's.</summary>
    [TestMethod]
    [DataRow("configuration.dsc.yaml", false)]
    [DataRow("configuration.dsc.yaml", true)]
    [DataRow("configuration.work.dsc.yaml", true)]
    public async Task The_only_winget_package_removed_and_added_again_leaves_the_file_as_it_was(string file, bool crlf)
    {
        var path = "/repo/" + file;
        var original = crlf ? GitOnly.Replace("\n", "\r\n") : GitOnly;
        var transport = Repo().WithFile(path, original);
        var git = new CatalogItem(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget },
            new NativeEntry("Git.Git") { File = file == "configuration.dsc.yaml" ? null : file });

        var removed = await Build(transport).RemoveAsync(git);
        var emptied = transport.Files[path];
        var added = await Build(transport, "work").AddPackageAsync(Hit(PackageSourceKind.Winget, "Git.Git", "winget"), new PackageDestination(file, file == "configuration.dsc.yaml" ? null : "work"));

        removed.Problem.Should().BeNull();
        emptied.Should().EndWith(crlf ? "  resources: []\r\n" : "  resources: []\n");
        added.Problem.Should().BeNull();
        transport.Files[path].Should().Be(original);
    }

    /// <summary>One failing unit stops the whole winget configure, on every machine (see Toolchains in how-it-works).</summary>
    [TestMethod]
    [DataRow("jdx.mise", "winget", "its dependencies fail to install. Add a tool from mise's own results instead")]
    [DataRow("9NQ7512CXL7T", "msstore", "is the Python install manager, an MSIX package")]
    [DataRow("Python.PythonInstallManager", "winget", "is the Python install manager, an MSIX package")]
    [DataRow("9NZVDKPMR9RD", "msstore", "comes from the Microsoft Store")]
    [DataRow("Contoso.Tool", "contoso", "comes from the contoso source, but the WinGet configuration installs from winget's")]
    public async Task What_fails_inside_winget_configure_is_refused_with_how_to_add_it_and_nothing_is_written(string id, string source, string says)
    {
        var transport = Repo().WithFile(Winget, GitOnly);

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.Winget, id, source), Shared("configuration.dsc.yaml"), "note");

        result.Problem.Should().Contain(says);
        transport.Files[Winget].Should().Be(GitOnly);
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public void The_preview_names_the_source_the_configuration_is_written_with() =>
        RepoActions.PackageEntry(new PackageRef(PackageSourceKind.Winget, "Git.Git") { Channel = "contoso" }).Should().Be("Git.Git (from winget)");

    [TestMethod]
    public void Only_winget_results_are_checked_for_what_fails_inside_winget_configure()
    {
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox") { Channel = "winget" }).Should().BeNull();
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.Mise, "jdx.mise")).Should().BeNull();
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.BrewFormula, "mise")).Should().BeNull();
    }

    [TestMethod]
    public async Task A_mise_tool_goes_under_tools_at_latest_with_its_scripts_and_mise_in_the_brewfile()
    {
        var transport = Repo().WithFile("/repo/dot_config/mise/config.toml", "[tools]\nnode = \"24\"\n");

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.Mise, "ripgrep"), new PackageDestination("mise's config", null));

        result.Problem.Should().BeNull();
        transport.Files["/repo/dot_config/mise/config.toml"].Should().Be("[tools]\nripgrep = \"latest\"\nnode = \"24\"\n");
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl");
        transport.Files[Brewfile].Should().EndWith("brew \"mise\"\n");
        result.Summary.Should().Be("Added ripgrep = \"latest\" to mise's config. Also wrote the chezmoi scripts that install it, mise in the Brewfile. It shows as missing until f installs it.");
    }

    [TestMethod]
    [DataRow("22", true)]
    [DataRow("prefix:1.21", true)]
    [DataRow("\"", false)]
    [DataRow("1 2", false)]
    public async Task A_mise_version_is_one_mise_takes(string version, bool ok)
    {
        var transport = Repo().WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.Mise, "go"), new PackageDestination("mise's config", null), version: version);

        (result.Problem is null).Should().Be(ok, result.Problem);
    }

    [TestMethod]
    public async Task A_note_for_an_id_the_spec_has_already_is_left_out_and_said_so()
    {
        var transport = Repo().WithFile(Spec, "items:\n  - id: jq\n    kind: manual\n");

        var result = await Build(transport).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "jq"), Shared(), "JSON");

        result.Summary.Should().EndWith("hermitcrab.yaml already has an item called jq, so the note wasn't added.");
        transport.Files[Spec].Should().Be("items:\n  - id: jq\n    kind: manual\n");
        transport.Files[Brewfile].Should().EndWith("brew \"jq\"\n");
    }

    private static PackageAddition Add(PackageSourceKind kind, string id, string? file = null, string? note = null) =>
        new(Hit(kind, id), kind == PackageSourceKind.Mise ? new PackageDestination("mise's config", null) : Shared(file ?? "Brewfile")) { Note = note };

    [TestMethod]
    public async Task Several_packages_for_several_package_managers_are_added_in_one_go_each_on_top_of_the_last()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackagesAsync(
        [
            Add(PackageSourceKind.BrewFormula, "ripgrep", note: "Search code"),
            Add(PackageSourceKind.BrewCask, "firefox"),
            Add(PackageSourceKind.Mise, "usage"),
            Add(PackageSourceKind.Mise, "go"),
        ]);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"ripgrep\"\ncask \"firefox\"\nbrew \"mise\"\n");
        transport.Files["/repo/dot_config/mise/config.toml"].Should().Be("[tools]\ngo = \"latest\"\nusage = \"latest\"\n", "the second tool goes in the config the first created");
        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single().Should().BeEquivalentTo(new { Id = "ripgrep", Note = "Search code" });
        result.Summary.Should().StartWith("Added 4 packages: brew \"ripgrep\", cask \"firefox\" to Brewfile; usage = \"latest\", go = \"latest\" to mise's config, with one note in hermitcrab.yaml.")
            .And.Contain("mise in the Brewfile").And.EndWith(" They show as missing until f installs them.");
        transport.Calls.Count(c => c.Arguments.Contains("source-path")).Should().Be(1, "chezmoi is asked where mise's config is once for the batch");
    }

    /// <summary>The third package can't go in (the Brewfile has git as a formula, and one name is one item), which is
    /// found only once the first two are worked out: nothing at all is written, not even their files.</summary>
    [TestMethod]
    public async Task A_failure_part_way_through_a_batch_leaves_every_file_as_it_was()
    {
        var transport = Repo();
        var before = transport.Files.ToDictionary(f => f.Key, f => f.Value);

        var result = await Build(transport).AddPackagesAsync(
        [
            Add(PackageSourceKind.BrewFormula, "ripgrep", note: "Search code"),
            Add(PackageSourceKind.Mise, "usage"),
            Add(PackageSourceKind.BrewCask, "git"),
            Add(PackageSourceKind.BrewFormula, "jq"),
        ]);

        result.Problem.Should().Be("the Brewfile has brew \"git\" already, and HermitCrab keeps one item per name, so cask \"git\" can't go beside it.");
        transport.Files.Should().BeEquivalentTo(before, "no file was written or created");
    }

    [TestMethod]
    public async Task In_a_batch_a_staged_package_gets_its_item_without_a_note_and_a_staged_cask_is_for_macs()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackagesAsync(
        [
            Add(PackageSourceKind.BrewFormula, "ripgrep", note: "Search code") with { Stage = 10 },
            Add(PackageSourceKind.BrewCask, "firefox") with { Stage = 20 },
            Add(PackageSourceKind.BrewFormula, "jq"),
        ]);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"ripgrep\"\ncask \"firefox\"\nbrew \"jq\"\n");
        var items = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items;
        items.Select(i => (i.Id, i.Stage, i.Note)).Should().Equal(("ripgrep", 10, "Search code"), ("firefox", 20, null));
        items.Single(i => i.Id == "firefox").Os.Should().Equal(TargetOs.MacOS);
        items.Single(i => i.Id == "ripgrep").Os.Should().BeEmpty();
        result.Summary.Should().StartWith("Added 3 packages: brew \"ripgrep\", cask \"firefox\", brew \"jq\" to Brewfile, with one note and 2 stages in hermitcrab.yaml.");
    }

    /// <summary>The staged package comes last, after a note and a mise tool are worked out: a stage the spec's item
    /// already has otherwise, or one its Brewfile can't be split for, stops the whole batch with nothing written.</summary>
    [TestMethod]
    [DataRow("items:\n  - id: ripgrep\n    kind: package\n    backend: brew\n    stage: 5\n", "brew \"git\"\n",
        "hermitcrab.yaml already has an item called ripgrep. Set its stage there, or leave Stage empty here.")]
    [DataRow("items: []\n", "if OS.mac?\n  brew \"git\"\nend\n", "ripgrep can't have a stage in Brewfile: Can't safely separate Brewfile line 1.")]
    public async Task A_stage_that_cant_go_in_anywhere_in_a_batch_leaves_every_file_as_it_was(string spec, string brewfile, string problem)
    {
        var transport = Repo().WithFile(Spec, spec).WithFile(Brewfile, brewfile);
        var before = transport.Files.ToDictionary(f => f.Key, f => f.Value);

        var result = await Build(transport).AddPackagesAsync(
        [
            Add(PackageSourceKind.BrewFormula, "jq", note: "JSON"),
            Add(PackageSourceKind.Mise, "usage"),
            Add(PackageSourceKind.BrewFormula, "ripgrep") with { Stage = 20 },
        ]);

        result.Problem.Should().StartWith(problem);
        transport.Files.Should().BeEquivalentTo(before, "no file was written or created");
    }

    [TestMethod]
    public async Task A_refused_package_anywhere_in_a_batch_stops_it_before_anything_is_worked_out()
    {
        var transport = Repo();
        var before = transport.Files.ToDictionary(f => f.Key, f => f.Value);
        var store = new PackageAddition(Hit(PackageSourceKind.Winget, "9NBLGGH4NNS1", "msstore"), Shared(Workspace.WingetConfigurationName));

        var result = await Build(transport).AddPackagesAsync([Add(PackageSourceKind.BrewFormula, "ripgrep"), store]);

        result.Problem.Should().StartWith("9NBLGGH4NNS1 comes from the Microsoft Store");
        transport.Files.Should().BeEquivalentTo(before);
    }

    /// <summary>A mise tool puts mise itself in the Brewfile; Homebrew's mise later in the same list is that line, not
    /// a package the Brewfile has already.</summary>
    [TestMethod]
    public async Task A_mise_tool_before_homebrews_mise_in_one_list_adds_both_and_mise_once()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackagesAsync([Add(PackageSourceKind.Mise, "usage"), Add(PackageSourceKind.BrewFormula, "mise")]);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"mise\"\n");
        transport.Files["/repo/dot_config/mise/config.toml"].Should().Be("[tools]\nusage = \"latest\"\n");
    }

    [TestMethod]
    public async Task The_same_package_twice_in_a_batch_is_refused()
    {
        var transport = Repo();

        var result = await Build(transport).AddPackagesAsync([Add(PackageSourceKind.BrewFormula, "ripgrep"), Add(PackageSourceKind.BrewFormula, "RipGrep")]);

        result.Problem.Should().Be("ripgrep is in the list twice; add it once.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task One_package_is_a_batch_of_one_and_says_what_it_always_has()
    {
        var single = Repo();
        var batch = Repo();

        var one = await Build(single).AddPackageAsync(Hit(PackageSourceKind.BrewFormula, "ripgrep"), Shared(), "Search code");
        var many = await Build(batch).AddPackagesAsync([Add(PackageSourceKind.BrewFormula, "ripgrep", note: "Search code")]);

        many.Should().Be(one);
        batch.Files.Should().BeEquivalentTo(single.Files);
        one.Summary.Should().Be("Added brew \"ripgrep\" to Brewfile, with its note in hermitcrab.yaml. It shows as missing until f installs it.");
    }
}
