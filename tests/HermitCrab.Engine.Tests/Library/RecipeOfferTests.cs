using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>The library put in front of the person: which package a recipe is offered for (<see cref="RecipeMatch"/>),
/// what Add and Edit write when it's accepted and nothing when it isn't, and a newer version of a recipe an item pins,
/// which only a yes moves it to, and never down. Newer versions come from a library built here: the shipped one has
/// only <c>tailscale@1</c>.</summary>
[TestClass]
public sealed class RecipeOfferTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Brewfile = "/repo/Brewfile";
    private const string Winget = "/repo/configuration.dsc.yaml";
    private const string WingetHead = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";
    private const string TailscaleWinget = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Tailscale.Tailscale\n      settings:\n        id: Tailscale.Tailscale\n        source: winget\n";

    private static readonly Recipe V1 = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;

    // Version 2 changes the Mac's check and keeps the Windows package as it was.
    private static readonly Recipe V2 = V1 with
    {
        Version = 2,
        Packages = [.. V1.Packages.Select(p => p.Os == "macos" ? p with { Check = [.. p.Check.Take(2), "exit 0"] } : p)],
    };

    // Version 3 has only the Mac's package.
    private static readonly Recipe MacOnly = V1 with { Version = 3, Packages = [.. V1.Packages.Where(p => p.Os == "macos")] };

    private static LibraryFile With(params Recipe[] recipes) => LibraryLoader.BuiltIn with { Recipes = [.. LibraryLoader.BuiltIn.Recipes, .. recipes] };

    private static PackageHit Hit(PackageSourceKind kind, string id) => new(new PackageRef(kind, id), id);

    private static FakeTransport Repo(string spec = "items: []\n") => new FakeTransport()
        .WithFile(Spec, spec)
        .WithFile(Brewfile, "brew \"git\"\n")
        .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n")
        .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

    /// <summary>The repo's items as the app reads them, and its actions against <paramref name="library"/>.</summary>
    private static (RepoActions Actions, IReadOnlyList<CatalogItem> Items) Load(FakeTransport transport, LibraryFile? library = null, TargetOs os = TargetOs.MacOS)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        var sources = new List<NativeSource>();
        if (transport.Files.TryGetValue(Brewfile, out var brewfile))
        {
            sources.Add(BrewfileParser.Parse(brewfile, Workspace.BrewfileName));
        }

        if (transport.Files.TryGetValue(Winget, out var yaml))
        {
            sources.Add(WingetConfigurationParser.Parse(yaml).ToNativeSource(Workspace.WingetConfigurationName));
        }

        var items = ItemCatalog.Build(SpecLoader.Parse(transport.Files[Spec]).Spec!, sources, null, os, library).Items;
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        return (new RepoActions(new Workspace(context, items, [])) { Library = library }, items);
    }

    private static SpecItem Item(FakeTransport transport, string id) => SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single(i => i.Id == id);

    // ---- Which package a recipe is for ----

    [TestMethod]
    public void A_recipe_is_offered_for_a_package_it_has_an_entry_for_on_every_os_it_installs_on()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"))!.Ref.Should().Be(V1.Ref, "a cask is macOS only, and the recipe has it there");
        RecipeMatch.For(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"))!.Ref.Should().Be(V1.Ref);
    }

    [TestMethod]
    [DataRow(PackageSourceKind.BrewFormula, "tailscale-app", DisplayName = "a formula installs on Linux too, where the recipe has nothing")]
    [DataRow(PackageSourceKind.Mise, "tailscale-app", DisplayName = "another backend")]
    [DataRow(PackageSourceKind.Winget, "tailscale.tailscale", DisplayName = "another id: ids match exactly")]
    [DataRow(PackageSourceKind.BrewCask, "tailscale", DisplayName = "another package")]
    public void No_recipe_is_offered_unless_os_backend_and_id_all_match(PackageSourceKind kind, string id)
    {
        RecipeMatch.For(new PackageRef(kind, id)).Should().BeNull();
    }

    [TestMethod]
    public void An_app_store_app_is_for_macos_only_so_a_recipe_with_its_mac_entry_is_offered_for_it()
    {
        var app = new Recipe("app", 1, "App", "Set up.", [new RecipePackage("macos", "brew", "Xcode", ["exit 0"])]);
        var library = With(app);

        RecipeMatch.For(new PackageRef(PackageSourceKind.MasApp, "Xcode") { AppStoreId = 497799835 }, library: library)!.Ref.Should().Be(app.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "Xcode"), library: library).Should().BeNull("a formula installs on Linux too");
    }

    [TestMethod]
    public async Task Adding_an_app_store_app_with_its_recipe_writes_it_on_the_item_the_spec_has_for_it()
    {
        var app = new Recipe("app", 1, "App", "Set up.", [new RecipePackage("macos", "brew", "Xcode", ["exit 0"])]);
        var library = With(app);
        var transport = Repo("items:\n  - id: Xcode\n    kind: package\n    backend: brew\n    note: \"IDE\"\n");
        var (actions, _) = Load(transport, library);
        var xcode = new PackageHit(new PackageRef(PackageSourceKind.MasApp, "Xcode") { AppStoreId = 497799835 }, "Xcode");

        var result = await actions.AddPackagesAsync([new PackageAddition(xcode, new PackageDestination("Brewfile", null)) { Recipe = app.Ref }]);

        result.Problem.Should().BeNull();
        result.Summary.Should().NotContain("isn't for it");
        Item(transport, "Xcode").Should().BeEquivalentTo(new { Recipe = (LibraryRef?)app.Ref, Note = "IDE", Os = new[] { TargetOs.MacOS } });
        transport.Files[Brewfile].Should().Be("brew \"git\"\nmas \"Xcode\", id: 497799835\n");
    }

    [TestMethod]
    public async Task An_app_store_app_with_its_recipe_is_macos_only_so_linux_never_shows_it_as_check_failed()
    {
        const string app = "1Password for Safari";
        var recipe = new LibraryRef("1password-safari", 1);
        var hit = new PackageHit(new PackageRef(PackageSourceKind.MasApp, app) { AppStoreId = 1569813296 }, app);
        var added = Repo();
        await Load(added).Actions.AddPackagesAsync([new PackageAddition(hit, new PackageDestination("Brewfile", null)) { Recipe = recipe }]);

        var edited = Repo().WithFile(Brewfile, "mas \"1Password for Safari\", id: 1569813296\n");
        var (actions, items) = Load(edited);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == app));
        (await editor.SaveAsync(await editor.PlanAsync(editor.Current with { Recipe = recipe }))).Problem.Should().BeNull();

        foreach (var transport in new[] { added, edited })
        {
            Item(transport, app).Should().BeEquivalentTo(new { Recipe = (LibraryRef?)recipe, Os = new[] { TargetOs.MacOS } });
        }
    }

    [TestMethod]
    public void A_formula_limited_to_the_os_the_recipe_has_it_for_is_offered_it()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "tailscale-app"), TargetOs.MacOS)!.Ref.Should().Be(V1.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "tailscale-app"), TargetOs.Linux).Should().BeNull();
    }

    [TestMethod]
    public void Covering_needs_an_entry_with_the_same_os_backend_and_id_for_each_os()
    {
        var mac = V1.Packages.Single(p => p.Os == "macos");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.MacOS]).Should().BeTrue();
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.MacOS, TargetOs.Linux]).Should().BeFalse("nothing for Linux");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.Windows]).Should().BeFalse("its brew entry is for macOS");
        RecipeMatch.Covers(V1, PackageBackend.Winget, mac.Id, [TargetOs.MacOS]).Should().BeFalse("another backend");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id + "x", [TargetOs.MacOS]).Should().BeFalse("another id");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, []).Should().BeFalse("an item for no OS is covered by nothing");
    }

    [TestMethod]
    public void The_newest_version_that_covers_the_package_is_offered()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), library: With(V2))!.Ref.Should().Be(V2.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"), library: With(V2, MacOnly))!.Ref
            .Should().Be(V2.Ref, "version 3 has nothing for Windows");
    }

    // ---- Adding a package with its recipe ----

    [TestMethod]
    public async Task Accepting_the_recipe_writes_it_on_a_new_item_for_the_package()
    {
        var transport = Repo();
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref }]);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\ncask \"tailscale-app\"\n");
        transport.Files[Spec].Should().Be("items:\n  - id: \"tailscale-app\"\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n");
        Item(transport, "tailscale-app").Recipe.Should().Be(V1.Ref);
        result.Summary.Should().Contain("recipe");
    }

    [TestMethod]
    public async Task Declining_the_recipe_adds_the_package_as_before_and_nothing_goes_in_the_spec()
    {
        var transport = Repo();
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null))]);

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\ncask \"tailscale-app\"\n");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_recipe_that_isnt_for_the_package_on_every_os_it_installs_on_is_refused_and_nothing_is_written()
    {
        var transport = Repo();
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewFormula, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref }]);

        result.Problem.Should().Be("The tailscale@1 recipe isn't for tailscale-app on every OS it installs on, so nothing was added.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task An_item_the_package_already_has_gets_the_recipe_and_keeps_the_rest()
    {
        var transport = Repo("items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    note: \"VPN\"\n");
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref }]);

        result.Problem.Should().BeNull();
        var item = Item(transport, "tailscale-app");
        (item.Recipe, item.Note).Should().Be((V1.Ref, "VPN"));
    }

    [TestMethod]
    [DataRow("    backend: mise\n", "tailscale-app", "it's a mise package", DisplayName = "an item of another backend with the same name")]
    [DataRow("    backend: brew\n", "Tailscale-App", "its id is written Tailscale-App", DisplayName = "an item whose id is in another case")]
    public async Task An_item_the_recipe_isnt_for_is_left_as_it_is_and_the_summary_says_why(string backend, string id, string why)
    {
        var spec = $"items:\n  - id: {id}\n    kind: package\n{backend}";
        var transport = Repo(spec);
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref }]);

        result.Problem.Should().BeNull();
        transport.Files[Spec].Should().Be(spec, "the recipe would make that item's check fail");
        result.Summary.Should().EndWith($"hermitcrab.yaml already has an item called {id}, and the tailscale@1 recipe isn't for it ({why}), so that item is left as it is.");
    }

    [TestMethod]
    public async Task An_item_that_isnt_a_package_is_left_as_it_is_and_the_summary_says_so()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: manual\n";
        var transport = Repo(spec);
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref }]);

        transport.Files[Spec].Should().Be(spec);
        result.Summary.Should().EndWith("hermitcrab.yaml already has an item called tailscale-app that isn't a package, so the tailscale@1 recipe wasn't written on it.");
    }

    [TestMethod]
    public async Task An_item_that_names_a_recipe_already_keeps_it_and_the_summary_names_it()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n";
        var transport = Repo(spec);
        var (actions, _) = Load(transport, With(V2));

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V2.Ref }]);

        transport.Files[Spec].Should().Be(spec, "the add never moves a pin");
        result.Summary.Should().EndWith("hermitcrab.yaml's item tailscale-app names tailscale@1 already, so it keeps that one.");
    }

    [TestMethod]
    public async Task Both_packages_of_a_pair_get_the_recipe_when_it_has_each_of_them()
    {
        var transport = Repo().WithFile(Winget, WingetHead);
        var (actions, _) = Load(transport);

        var result = await actions.AddPackagesAsync(
        [
            new PackageAddition(Hit(PackageSourceKind.BrewCask, "tailscale-app"), new PackageDestination("Brewfile", null)) { Recipe = V1.Ref },
            new PackageAddition(Hit(PackageSourceKind.Winget, "Tailscale.Tailscale"), new PackageDestination("configuration.dsc.yaml", null)) { Recipe = V1.Ref },
        ]);

        result.Problem.Should().BeNull();
        Item(transport, "tailscale-app").Recipe.Should().Be(V1.Ref);
        Item(transport, "Tailscale.Tailscale").Recipe.Should().Be(V1.Ref);
    }

    // ---- Editing a package already in the repo ----

    [TestMethod]
    public async Task Editing_a_package_with_a_recipe_available_offers_it_and_saving_with_it_on_writes_it()
    {
        var transport = Repo().WithFile(Brewfile, "cask \"tailscale-app\"\n");
        var (actions, items) = Load(transport);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "tailscale-app"));

        (editor.Recipe?.Ref, editor.Current.Recipe, editor.HasOwnSetup).Should().Be((V1.Ref, null, false));
        var plan = await editor.PlanAsync(editor.Current with { Recipe = V1.Ref });
        plan.Problem.Should().BeNull();
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();

        transport.Files[Spec].Should().Be("items:\n  - id: \"tailscale-app\"\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n");
        transport.Files[Brewfile].Should().Be("cask \"tailscale-app\"\n");
    }

    [TestMethod]
    public async Task Saving_an_edit_with_the_recipe_left_off_writes_nothing()
    {
        var transport = Repo().WithFile(Brewfile, "cask \"tailscale-app\"\n");
        var (actions, items) = Load(transport);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "tailscale-app"));

        var plan = await editor.PlanAsync(editor.Current);

        plan.IsEmpty.Should().BeTrue();
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task Turning_the_recipe_on_keeps_the_items_own_setup_check_and_launch()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    setup-check: \"my-check\"\n    setup-launch: \"my-launch\"\n";
        var transport = Repo(spec).WithFile(Brewfile, "cask \"tailscale-app\"\n");
        var (actions, items) = Load(transport);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "tailscale-app"));

        editor.HasOwnSetup.Should().BeTrue();
        var plan = await editor.PlanAsync(editor.Current with { Recipe = V1.Ref });
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();

        var item = Item(transport, "tailscale-app");
        (item.Recipe, item.SetupCheck, item.SetupLaunch).Should().Be((V1.Ref, "my-check", "my-launch"));
    }

    [TestMethod]
    public async Task Turning_the_recipe_off_takes_out_only_the_recipe_line()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n    note: \"VPN\"\n";
        var transport = Repo(spec).WithFile(Brewfile, "cask \"tailscale-app\"\n");
        var (actions, items) = Load(transport);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "tailscale-app"));

        editor.Current.Recipe.Should().Be(V1.Ref);
        var plan = await editor.PlanAsync(editor.Current with { Recipe = null });
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();

        transport.Files[Spec].Should().Be("items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    note: \"VPN\"\n");
    }

    [TestMethod]
    public async Task An_edit_cant_name_a_recipe_that_isnt_for_the_package()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\n");
        var (actions, items) = Load(transport);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "git"));

        editor.Recipe.Should().BeNull("git has no recipe, so the form has no row");
        var plan = await editor.PlanAsync(editor.Current with { Recipe = V1.Ref });

        plan.Problem.Should().Be("The tailscale@1 recipe isn't for git on every OS it's for, so it can't name it.");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    // ---- A newer version of a recipe an item pins ----

    private const string PinnedPair = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n  - id: Tailscale.Tailscale\n    kind: package\n    backend: winget\n    recipe: tailscale@1\n";

    private static FakeTransport PinnedRepo(string spec = PinnedPair) => Repo(spec).WithFile(Brewfile, "cask \"tailscale-app\"\n").WithFile(Winget, WingetHead + TailscaleWinget);

    [TestMethod]
    public void A_newer_version_is_offered_but_the_item_still_checks_with_the_version_it_pins()
    {
        var (_, items) = Load(PinnedRepo(), With(V2));
        var mac = items.Single(i => i.Id == "tailscale-app");

        RepoActions.NewerFor(mac, With(V2)).Should().Be(V2.Ref);
        mac.SetupCheck.Should().Be(V1.Packages.Single(p => p.Os == "macos").CheckCommand, "nothing moves the pin by itself");
        mac.RecipeProblem.Should().BeNull();
    }

    [TestMethod]
    public void No_newer_version_is_offered_for_the_newest_or_one_that_doesnt_fit_or_one_the_library_hasnt_got()
    {
        var (_, items) = Load(PinnedRepo(), With(V2));
        RepoActions.NewerFor(items.Single(i => i.Id == "tailscale-app"), LibraryLoader.BuiltIn).Should().BeNull("1 is the newest there is");
        RepoActions.NewerFor(items.Single(i => i.Id == "Tailscale.Tailscale"), With(MacOnly)).Should().BeNull("version 3 has nothing for Windows");

        var (_, onTwo) = Load(PinnedRepo(PinnedPair.Replace("tailscale@1", "tailscale@2", StringComparison.Ordinal)), With(V2));
        RepoActions.NewerFor(onTwo.Single(i => i.Id == "tailscale-app"), With(V2)).Should().BeNull("version 1 is older, and a pin never moves down");

        var (_, onFour) = Load(PinnedRepo(PinnedPair.Replace("tailscale@1", "tailscale@4", StringComparison.Ordinal)), With(V2));
        RepoActions.NewerFor(onFour.Single(i => i.Id == "tailscale-app"), With(V2)).Should().BeNull("this library hasn't got version 4");
    }

    [TestMethod]
    public async Task The_review_shows_every_change_for_every_os_and_writes_nothing()
    {
        var transport = PinnedRepo();
        var (actions, items) = Load(transport, With(V2));
        var before = new Dictionary<string, string>(transport.Files);

        var review = await actions.ReviewNewerAsync(items.Single(i => i.Id == "tailscale-app"));

        review!.Title.Should().Be("Move to tailscale@2?");
        (review.From, review.To, review.Refusal).Should().Be((V1.Ref, V2.Ref, null));
        review.Details[0].Should().Be("Moves tailscale-app and Tailscale.Tailscale from version 1 to version 2.");
        review.Details[1].Should().Be("This machine's library has version 2; another machine whose library hasn't got it yet shows check failed for it until its library or HermitCrab updates.",
            "said before the changes, since the commands come from each machine's own library");
        review.Details.Should().Contain("macOS · tailscale-app (Homebrew)").And.Contain("Windows · Tailscale.Tailscale (WinGet)");
        review.Details.Should().Contain("    + exit 0").And.Contain("    - exit 1");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task The_review_says_an_item_keeps_its_own_check_and_names_an_entry_the_new_version_leaves()
    {
        var spec = PinnedPair.Replace("    recipe: tailscale@1\n  - id: Tailscale", "    recipe: tailscale@1\n    setup-check: \"mine\"\n  - id: Tailscale", StringComparison.Ordinal);
        var (actions, items) = Load(PinnedRepo(spec), With(MacOnly));

        var review = await actions.ReviewNewerAsync(items.Single(i => i.Id == "tailscale-app"));

        review!.Details.Should().Contain("Moves tailscale-app from version 1 to version 3.")
            .And.Contain("tailscale-app uses its own setup-check, which still wins over the recipe's, so its check stays as it is.")
            .And.Contain("Tailscale.Tailscale stays on tailscale@1: version 3 has nothing for it on every OS it's for.")
            .And.Contain("Windows · Tailscale.Tailscale (WinGet): version 3 has nothing for it.");
    }

    [TestMethod]
    public async Task Accepting_moves_every_item_pinned_to_the_old_version_that_the_new_one_fits()
    {
        var transport = PinnedRepo();
        var (actions, items) = Load(transport, With(V2));

        var result = await actions.AcceptNewerAsync(items.Single(i => i.Id == "tailscale-app"), V2.Ref);

        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Moved tailscale-app and Tailscale.Tailscale to tailscale@2 in hermitcrab.yaml, uncommitted until you save it. "
            + "This machine's library has version 2; another machine whose library hasn't got it yet shows check failed for it until its library or HermitCrab updates.");
        transport.Files[Spec].Should().Be(PinnedPair.Replace("recipe: tailscale@1", "recipe: tailscale@2", StringComparison.Ordinal));
        transport.Files[Brewfile].Should().Be("cask \"tailscale-app\"\n");
    }

    [TestMethod]
    public async Task Accepting_leaves_an_item_the_new_version_doesnt_fit_where_it_is()
    {
        var transport = PinnedRepo();
        var (actions, items) = Load(transport, With(MacOnly));

        (await actions.AcceptNewerAsync(items.Single(i => i.Id == "tailscale-app"), MacOnly.Ref)).Problem.Should().BeNull();

        Item(transport, "tailscale-app").Recipe.Should().Be(MacOnly.Ref);
        Item(transport, "Tailscale.Tailscale").Recipe.Should().Be(V1.Ref);
    }

    [TestMethod]
    public async Task Accepting_refuses_a_version_that_isnt_higher_and_writes_nothing()
    {
        var spec = PinnedPair.Replace("tailscale@1", "tailscale@2", StringComparison.Ordinal);
        var transport = PinnedRepo(spec);
        var (actions, items) = Load(transport, With(V2));
        var mac = items.Single(i => i.Id == "tailscale-app");

        (await actions.AcceptNewerAsync(mac, V1.Ref)).Problem.Should().Be("tailscale@1 isn't a newer version of tailscale-app's recipe that fits it, so nothing was written.");
        (await actions.AcceptNewerAsync(mac, V2.Ref)).Problem.Should().Be("tailscale@2 isn't a newer version of tailscale-app's recipe that fits it, so nothing was written.");
        transport.Files[Spec].Should().Be(spec);
    }

    [TestMethod]
    public async Task Accepting_refuses_anything_but_the_newer_version_the_library_has()
    {
        var transport = PinnedRepo();
        var (actions, items) = Load(transport, With(V2, MacOnly));
        var windows = items.Single(i => i.Id == "Tailscale.Tailscale");

        (await actions.AcceptNewerAsync(windows, V1.Ref)).Problem.Should().Be("tailscale@1 isn't a newer version of Tailscale.Tailscale's recipe that fits it, so nothing was written.");
        (await actions.AcceptNewerAsync(windows, MacOnly.Ref)).Problem.Should().Be("tailscale@3 isn't a newer version of Tailscale.Tailscale's recipe that fits it, so nothing was written.");
        transport.Files[Spec].Should().Be(PinnedPair);
    }

    [TestMethod]
    public async Task Accepting_refuses_when_the_recipe_changed_on_disk_since_it_was_read()
    {
        var transport = PinnedRepo();
        var (actions, items) = Load(transport, With(V2, MacOnly));
        var changed = PinnedPair.Replace("    recipe: tailscale@1\n  - id: Tailscale", "    recipe: tailscale@3\n  - id: Tailscale", StringComparison.Ordinal);
        transport.WithFile(Spec, changed);

        var result = await actions.AcceptNewerAsync(items.Single(i => i.Id == "tailscale-app"), V2.Ref);

        result.Problem.Should().Be("tailscale-app's recipe changed in hermitcrab.yaml since it was read, so nothing was written. Look at it again.");
        transport.Files[Spec].Should().Be(changed);
    }

    // ---- Library text is plain text ----

    [TestMethod]
    public void Library_text_shows_as_plain_text_without_escapes_or_control_characters()
    {
        var hostile = V1 with
        {
            Title = "Tail\u001b]0;owned\u0007scale\u001b[2J",
            Description = "Signed in\r\u001b[31m counts",
            Packages = [V1.Packages[0] with { Instructions = "sign\u009b2J in", Check = ["echo \u001b[1mhi"] }],
        };

        var shown = string.Join("\n", [LibraryText.Heading(hostile), .. LibraryText.Lines(hostile).Select(l => l.Key + l.Value), .. LibraryText.Changes(V1, hostile)]);

        shown.Should().NotContainAny("\u001b", "\u0007", "\u009b", "\r");
        LibraryText.Heading(hostile).Should().StartWith("Tail").And.Contain("scale recipe, version 1 (tailscale@1)");
    }

    [TestMethod]
    public void The_line_diff_marks_what_was_taken_out_before_what_was_put_in()
    {
        LibraryText.Diff(["a", "b", "c"], ["a", "x", "c", "d"]).Should().Equal(
            (' ', "a"), ('-', "b"), ('+', "x"), (' ', "c"), ('+', "d"));
        LibraryText.Diff([], ["a"]).Should().Equal(('+', "a"));
        LibraryText.Diff(["a"], []).Should().Equal(('-', "a"));
    }

    [TestMethod]
    public void A_check_shows_its_changes_with_a_line_either_side_and_folds_the_rest_keeping_each_lines_indent()
    {
        var mac = V1.Packages.Single(p => p.Os == "macos");
        string[] before = ["if true; then", "  one", "  two", "  three", "  old", "  a", "  b", "  c", "fi", "exit 1"];
        string[] after = ["if false; then", "  one", "  two", "  three", "  new", "  a", "  b", "  c", "fi", "exit 0"];
        var from = V1 with { Packages = [mac with { Check = before }] };
        var to = V1 with { Version = 2, Packages = [mac with { Check = after }] };

        LibraryText.Changes(from, to).Skip(1).TakeWhile(l => !l.StartsWith("  open", StringComparison.Ordinal)).Should().Equal(
            "  check:",
            "    - if true; then",
            "    + if false; then",
            "        one",
            "      … 1 line as before",
            "        three",
            "    -   old",
            "    +   new",
            "        a",
            "      … 2 lines as before",
            "      fi",
            "    - exit 1",
            "    + exit 0");
    }
}
