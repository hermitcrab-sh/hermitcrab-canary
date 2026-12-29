using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Library;

/// <summary><c>recipe: tailscale@1</c> on a package: the library supplies its setup check and launch command.</summary>
[TestClass]
public sealed class RecipeTests
{
    private const string MacTailscale = "items:\n  - {id: tailscale-app, kind: package, backend: brew, os: macos, recipe: tailscale@1}\n";
    private const string WindowsTailscale = "items:\n  - {id: Tailscale.Tailscale, kind: package, backend: winget, os: windows, recipe: tailscale@1}\n";

    private static readonly Recipe Tailscale = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;

    // Every package is installed: what's left to check is its setup.
    private sealed class Installed : IBackend
    {
        public string Name => "packages";
        public bool Handles(CatalogItem item) => item.Kind == ItemKind.Package;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, ItemState.Ok, "Installed."))]);
    }

    private static IReadOnlyList<CatalogItem> Catalog(string yaml, TargetOs os, LibraryFile? library = null) =>
        ItemCatalog.Build(SpecLoader.Parse(yaml).Spec ?? throw new AssertFailedException("spec didn't parse"), [], null, os, library).Items;

    private static async Task<ItemResult> CheckAsync(CatalogItem item, FakeTransport transport) =>
        (await new Checker([new Installed()]).CheckAllAsync([item], Context(transport))).Single();

    [TestMethod]
    public void A_package_names_a_recipe_by_id_and_pinned_version_beside_its_stage_and_wait()
    {
        var loaded = SpecLoader.Parse("items:\n  - {id: tailscale-app, kind: package, backend: brew, recipe: tailscale@1, stage: 10, setup-wait: true}\n");

        loaded.Diagnostics.Should().BeEmpty();
        var item = loaded.Spec!.Items.Single();
        item.Recipe.Should().Be(new LibraryRef("tailscale", 1));
        (item.SetupCheck, item.SetupLaunch, item.Stage, item.SetupWait).Should().Be((null, null, 10, true), "the spec keeps only what it says");
    }

    [TestMethod]
    public void The_recipe_supplies_the_setup_check_launch_and_instructions_for_this_os()
    {
        var mac = Tailscale.Packages.Single(p => p.Os == "macos");
        var windows = Tailscale.Packages.Single(p => p.Os == "windows");

        var onMac = Catalog(MacTailscale, TargetOs.MacOS).Single();
        var onWindows = Catalog(WindowsTailscale, TargetOs.Windows).Single();

        (onMac.SetupCheck, onMac.SetupLaunch, onMac.RecipeProblem).Should().Be((mac.CheckCommand, "open -a Tailscale", null));
        onMac.Recipe!.Instructions.Should().Contain("sign in");
        onWindows.SetupCheck.Should().Be(windows.CheckCommand).And.Contain("tailscale.exe");
        onWindows.SetupLaunch.Should().StartWith("Start-Process -FilePath (Join-Path $env:ProgramFiles 'Tailscale\\tailscale-ipn.exe')");
        Catalog(MacTailscale, TargetOs.MacOS)[0].Item.SetupCheck.Should().BeNull("nothing is written into the spec item itself");
    }

    [TestMethod]
    public void The_recipe_ships_the_commands_of_the_written_out_tailscale_example()
    {
        var example = BuildCatalog(Fixtures.Fixture.Read("tailscale-own-check.yaml"));

        foreach (var package in Tailscale.Packages)
        {
            var written = example.Single(i => i.Id == package.Id).Item;
            package.CheckCommand.Should().Be(written.SetupCheck!.TrimEnd('\n'), package.Id);
            package.LaunchCommand.Should().Be(written.SetupLaunch, package.Id);
        }
    }

    [TestMethod]
    public void The_tailscale_example_names_the_recipe_in_one_line_for_each_os()
    {
        var example = Fixtures.Fixture.Read("tailscale.yaml");

        foreach (var package in Tailscale.Packages)
        {
            var os = package.Os == "macos" ? TargetOs.MacOS : TargetOs.Windows;
            var item = Catalog(example, os).Single(i => i.Id == package.Id);
            (item.Item.Recipe, item.Item.SetupCheck, item.Item.SetupLaunch).Should().Be((Tailscale.Ref, null, null), package.Id);
            (item.SetupCheck, item.SetupLaunch, item.RecipeProblem).Should().Be((package.CheckCommand, package.LaunchCommand, null), package.Id);
        }
    }

    [TestMethod]
    public void An_explicit_setup_check_or_launch_wins_over_the_recipes()
    {
        var check = Catalog("items:\n  - {id: tailscale-app, kind: package, backend: brew, recipe: tailscale@1, setup-check: my-check}\n", TargetOs.MacOS).Single();
        var launch = Catalog("items:\n  - {id: tailscale-app, kind: package, backend: brew, recipe: tailscale@1, setup-launch: my-launch}\n", TargetOs.MacOS).Single();

        (check.SetupCheck, check.SetupLaunch).Should().Be(("my-check", "open -a Tailscale"));
        (launch.SetupCheck, launch.SetupLaunch).Should().Be((Tailscale.Packages[0].CheckCommand, "my-launch"));
    }

    [TestMethod]
    [DataRow("tailscale", 5, 13)]
    [DataRow("Tailscale@1", 5, 13)]
    [DataRow("tailscale@latest", 5, 13)]
    [DataRow("tailscale@0", 5, 13)]
    public void A_malformed_recipe_is_an_error_at_its_value(string value, int line, int column)
    {
        var loaded = SpecLoader.Parse($"items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: {value}\n");

        loaded.Ok.Should().BeFalse();
        loaded.Diagnostics.Should().ContainSingle().Which.Should().Be(new SpecDiagnostic(DiagnosticSeverity.Error,
            "Item `tailscale-app`: `recipe` is a recipe's name and the version it's pinned to, such as `tailscale@1`.", new SourceLocation(line, column)));
    }

    [TestMethod]
    public void A_recipe_is_only_for_packages_and_a_blank_setup_check_beside_one_is_an_error()
    {
        SpecLoader.Parse("items:\n  - {id: x, kind: setting, check: 'true', apply: a.sh, recipe: tailscale@1}\n").Diagnostics
            .Should().ContainSingle(d => d.Message == "Item `x`: `recipe` only applies to package items, not setting.");
        SpecLoader.Parse("items:\n  - {id: tailscale-app, kind: package, backend: brew, recipe: [tailscale@1]}\n").Diagnostics
            .Should().ContainSingle(d => d.Message == "Item `tailscale-app`: `recipe` must be a single value, not a list or mapping.");
        SpecLoader.Parse("items:\n  - {id: tailscale-app, kind: package, backend: brew, recipe: tailscale@1, setup-check: ''}\n").Diagnostics
            .Should().ContainSingle(d => d.Message.Contains("`setup-check` needs a command; leave it out to use the recipe's."));
    }

    [TestMethod]
    [DataRow("nosuch@1", "tailscale-app", "brew", TargetOs.MacOS, "This HermitCrab's library has no recipe called nosuch, so it can't check this app's setup.")]
    [DataRow("tailscale@7", "tailscale-app", "brew", TargetOs.MacOS, "This HermitCrab's library has the tailscale recipe up to version 1, not 7, so it can't check this app's setup.")]
    [DataRow("tailscale@1", "tailscale", "brew", TargetOs.MacOS, "On macOS the tailscale@1 recipe is for tailscale-app (Homebrew), not this package, so its setup can't be checked.")]
    [DataRow("tailscale@1", "Tailscale.Tailscale", "brew", TargetOs.MacOS, "On macOS the tailscale@1 recipe is for tailscale-app (Homebrew), not this package")]
    [DataRow("tailscale@1", "tailscale-app", "brew", TargetOs.Linux, "The tailscale@1 recipe has nothing for Linux, so this app's setup can't be checked here.")]
    public async Task A_recipe_this_library_cant_give_the_package_loads_and_reports_why_it_cant_be_checked(
        string recipe, string id, string backend, TargetOs os, string why)
    {
        var yaml = $"items:\n  - {{id: {id}, kind: package, backend: {backend}, recipe: {recipe}, setup-wait: true}}\n";
        SpecLoader.Parse(yaml).Diagnostics.Should().BeEmpty("a recipe this HermitCrab hasn't got must not stop the spec loading");
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os };

        var item = Catalog(yaml, os).Single();
        var result = await CheckAsync(item, transport);

        item.SetupCheck.Should().BeNull();
        result.State.Should().Be(ItemState.CheckFailed, "an item whose setup can't be checked never counts as set up");
        result.Summary.Should().StartWith(why);
        MachineSetup.NeedsSetup(result).Should().BeTrue();
        transport.Calls.Should().BeEmpty("nothing runs for it");
    }

    [TestMethod]
    public async Task A_check_that_prints_nothing_shows_the_recipes_instructions()
    {
        var library = LibraryFileTests.Parse(LibraryFileTests.File(1, recipes: """
            {"id": "app", "version": 1, "title": "App", "description": "Signed in.",
             "packages": [{"os": "macos", "backend": "brew", "id": "app", "check": ["exit 1"], "instructions": "Sign in to App."}]}
            """));
        var transport = new FakeTransport().Expect(c => c.Executable == "/bin/sh" && c.Arguments[^1] == "exit 1", Results.Fail("", exitCode: 1));

        var item = Catalog("items:\n  - {id: app, kind: package, backend: brew, recipe: app@1}\n", TargetOs.MacOS, library).Single();
        var result = await CheckAsync(item, transport);

        (result.State, result.Summary).Should().Be((ItemState.Manual, "Installed. Sign in to App."));
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "Running", ItemState.Ok, "")]
    [DataRow(TargetOs.MacOS, "Stopped", ItemState.Ok, "")]
    [DataRow(TargetOs.MacOS, "NeedsMachineAuth", ItemState.Manual, "Installed. Signed in. Ask your tailnet's admin to approve this Mac.")]
    [DataRow(TargetOs.MacOS, "NeedsLogin", ItemState.Manual, "Installed. In Tailscale, allow its network extension and VPN configuration when macOS asks, then sign in.")]
    [DataRow(TargetOs.MacOS, null, ItemState.Manual, "then sign in.")]
    [DataRow(TargetOs.Windows, "Running", ItemState.Ok, "")]
    [DataRow(TargetOs.Windows, "NeedsMachineAuth", ItemState.Manual, "Installed. Signed in. Ask your tailnet's admin to approve this PC.")]
    [DataRow(TargetOs.Windows, "NeedsLogin", ItemState.Manual, "Installed. Choose Log in from the Tailscale icon in the taskbar notification area.")]
    public async Task Tailscale_through_its_recipe_is_set_up_once_signed_in_and_otherwise_says_what_to_do(TargetOs os, string? state, ItemState expected, string says)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var local = new LocalTransport();
        if (os == TargetOs.Windows && (await local.RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-Command", "exit 0"))).Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows recipe needs PowerShell.");
        }

        var item = Catalog(os == TargetOs.MacOS ? MacTailscale : WindowsTailscale, os).Single();
        await local.WithTempDirectoryAsync(async bin =>
        {
            // A stand-in tailscale, first on PATH: the real one is never run. No state is one that can't reach its app.
            var cli = Path.Combine(bin, "tailscale");
            await local.WriteFileAsync(cli, state is null ? "#!/bin/sh\nexit 1\n"
                : $"#!/bin/sh\n[ \"$*\" = \"status --json\" ] && printf '{{\\n  \"BackendState\": \"{state}\",\\n  \"AuthURL\": \"\"\\n}}\\n'\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            // The checker runs the recipe's check as on that OS; here it runs on this machine with the stand-in first.
            var transport = new FakeTransport().Expect(c => c.Executable is "/bin/sh" or "pwsh", c => local.RunAsync(c with
            {
                WorkingDirectory = null,
                Environment = new Dictionary<string, string> { ["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}" },
            }).GetAwaiter().GetResult());
            transport.Target = transport.Target with { Os = os };

            var result = await CheckAsync(item, transport);

            result.State.Should().Be(expected, result.Summary);
            if (says.Length > 0)
            {
                result.Summary.Should().EndWith(says);
            }

            transport.Calls.Should().ContainSingle().Which.Arguments[^1].Should().Be(item.SetupCheck);
            return true;
        });
    }

    [TestMethod]
    public async Task The_windows_recipe_commands_parse_without_running_any_launcher()
    {
        var windows = Tailscale.Packages.Single(p => p.Os == "windows");
        var script = string.Join('\n', new[] { windows.CheckCommand, windows.LaunchCommand! }
            .Select(s => $"[void][scriptblock]::Create('{s.Replace("'", "''", StringComparison.Ordinal)}')"));

        var run = await new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference = 'Stop'\n" + script));
        if (run.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows recipe needs PowerShell.");
        }

        run.Ok.Should().BeTrue("the scripts must parse: {0}", run.Stderr);
    }
}
