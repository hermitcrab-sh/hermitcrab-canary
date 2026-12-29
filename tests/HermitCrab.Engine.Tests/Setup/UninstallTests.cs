using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>Uninstalling one item a person picked: the command for each place it came from, and the runner that refuses
/// anything a person hasn't confirmed.</summary>
[TestClass]
public sealed class UninstallTests
{
    private static CatalogItem Brew(string id, string subtype) =>
        Item(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = subtype });

    private static ItemResult Installed(CatalogItem item, string? version = null) =>
        new(item, ItemState.Ok, "Installed.") { Version = version is null ? null : new PackageVersion(version, null, false) };

    private static CatalogItem Toolchain(string runtime, ToolchainInstaller via, string version, PackageBackend? backend = null, NativeEntry? native = null) =>
        Item(new SpecItem(runtime, ItemKind.Toolchain) { Runtime = runtime, Via = via, Version = version, Backend = backend }, native);

    private static ItemResult Toolchain(CatalogItem item, ItemState installer, ItemState? state = null, string? version = null) =>
        new(item, state ?? installer, "")
        {
            Toolchain = new ToolchainFindings(installer, state is ItemState.Drifted && installer == ItemState.Ok ? [new OtherInstall("Homebrew", "node 26.1.0", "brew uninstall node")] : []),
            Version = version is null ? null : new PackageVersion(version, null, false),
        };

    private static string[] Lines(UninstallPlan? plan) => [.. plan!.Commands.Select(c => c.Display)];

    [TestMethod]
    public void A_formula_is_brew_uninstall_with_its_version_in_what_it_removes()
    {
        var plan = Uninstalls.For(Brew("ripgrep", "brew"), Installed(Brew("ripgrep", "brew"), "14.1.1"), TargetOs.MacOS);

        plan!.What.Should().Be("Homebrew formula ripgrep 14.1.1");
        plan.Commands.Should().ContainSingle().Which.Should().BeEquivalentTo(new UninstallCommand("brew", ["uninstall", "ripgrep"]));
        plan.CanRun.Should().BeTrue();
        plan.Notes.Should().Contain(n => n.Contains("next apply would install it again"));
    }

    [TestMethod]
    public void A_cask_is_brew_uninstall_cask_by_its_native_name()
    {
        var item = Brew("homebrew/cask/ghostty", "cask");

        Lines(Uninstalls.For(item, Installed(item), TargetOs.MacOS)).Should().Equal("brew uninstall --cask homebrew/cask/ghostty");
    }

    [TestMethod]
    public void A_winget_package_is_winget_uninstall_by_exact_id()
    {
        var item = Item(new SpecItem("Microsoft.PowerToys", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Microsoft.PowerToys"));

        Lines(Uninstalls.For(item, Installed(item, "0.86.0"), TargetOs.Windows)).Should().Equal("winget uninstall --id Microsoft.PowerToys --exact");
    }

    [TestMethod]
    public void A_mise_package_is_mise_uninstall_at_the_version_installed_and_says_the_config_line_stays()
    {
        var item = Item(new SpecItem("npm:prettier", ItemKind.Package) { Backend = PackageBackend.Mise }, new NativeEntry("npm:prettier"));

        var plan = Uninstalls.For(item, Installed(item, "3.3.3"), TargetOs.MacOS);

        Lines(plan).Should().Equal("mise uninstall npm:prettier@3.3.3");
        plan!.Notes.Should().Contain("Its line in mise's config stays until you remove it from the spec; the next apply would install it again.");
    }

    [TestMethod]
    public void A_mise_package_with_no_version_known_has_nothing_to_name()
    {
        var item = Item(new SpecItem("npm:prettier", ItemKind.Package) { Backend = PackageBackend.Mise }, new NativeEntry("npm:prettier"));

        Uninstalls.For(item, Installed(item), TargetOs.MacOS).Should().BeNull();
    }

    [TestMethod]
    public void A_mise_toolchain_is_mise_uninstall_at_the_version_its_check_saw()
    {
        var item = Toolchain("node", ToolchainInstaller.Mise, "22", PackageBackend.Mise, new NativeEntry("node"));

        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Ok, version: "22.11.0"), TargetOs.Linux)).Should().Equal("mise uninstall node@22.11.0");
    }

    [TestMethod]
    public void An_fnm_toolchain_is_fnm_uninstall_even_when_only_its_default_is_off()
    {
        var item = Toolchain("node", ToolchainInstaller.Fnm, "22");

        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.MacOS)).Should().Equal("fnm uninstall 22");
        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Drifted), TargetOs.MacOS)).Should().Equal("fnm uninstall 22");
    }

    [TestMethod]
    public void A_rustup_toolchain_is_rustup_toolchain_uninstall_on_every_os()
    {
        var item = Toolchain("rust", ToolchainInstaller.Official, "stable");

        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.MacOS)).Should().Equal("rustup toolchain uninstall stable");
        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.Windows)).Should().Equal("rustup toolchain uninstall stable");
    }

    /// <summary>No --yes: the install manager asks before it uninstalls by default, and the person answers it.</summary>
    [TestMethod]
    public void Python_from_the_install_manager_is_pymanager_uninstall_of_its_tag_and_it_asks_first()
    {
        var item = Toolchain("python", ToolchainInstaller.Official, "3.13");

        var plan = Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.Windows);

        Lines(plan).Should().Equal("pymanager uninstall 3.13");
        plan!.Commands.Single().Arguments.Should().NotContain(a => a == "-y" || a == "--yes");
    }

    [TestMethod]
    public void Official_dotnet_on_windows_is_its_winget_package()
    {
        var item = Toolchain("dotnet", ToolchainInstaller.Official, "10", PackageBackend.Winget);

        Lines(Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.Windows)).Should().Equal("winget uninstall --id Microsoft.DotNet.SDK.10 --exact");
    }

    [TestMethod]
    public void Dotnets_pkg_on_a_mac_runs_nothing_and_gives_microsofts_steps_and_page()
    {
        var item = Toolchain("dotnet", ToolchainInstaller.Official, "10");

        var plan = Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.MacOS);

        plan!.CanRun.Should().BeFalse();
        plan.Commands.Should().BeEmpty();
        plan.ManualSteps.Should().Contain("sudo rm -rf /usr/local/share/dotnet/sdk/$version").And.Contain("sudo pkgutil --forget");
        plan.Link.Should().Be("https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions?pivots=os-macos");
    }

    [TestMethod]
    public void Nodes_pkg_on_a_mac_runs_nothing_and_says_what_to_take_out()
    {
        var item = Toolchain("node", ToolchainInstaller.Official, "24");

        var plan = Uninstalls.For(item, Toolchain(item, ItemState.Ok), TargetOs.MacOS);

        plan!.CanRun.Should().BeFalse();
        plan.ManualSteps.Should().Contain("sudo pkgutil --forget org.nodejs.node.pkg");
    }

    [TestMethod]
    public void A_toolchain_drifted_only_by_another_install_is_still_its_own_installers_to_uninstall()
    {
        var item = Toolchain("node", ToolchainInstaller.Fnm, "22");

        var plan = Uninstalls.For(item, Toolchain(item, ItemState.Ok, ItemState.Drifted), TargetOs.MacOS);

        Lines(plan).Should().Equal(["fnm uninstall 22"], "only the chosen installer's copy is uninstalled");
        plan!.Notes.Should().Contain("This leaves Homebrew's node 26.1.0 where it is; to remove that too: brew uninstall node");
    }

    [TestMethod]
    public void Nothing_is_offered_for_what_isnt_seen_installed()
    {
        var ripgrep = Brew("ripgrep", "brew");
        var rust = Toolchain("rust", ToolchainInstaller.Official, "stable");

        Uninstalls.For(ripgrep, null, TargetOs.MacOS).Should().BeNull("never checked");
        Uninstalls.For(ripgrep, new ItemResult(ripgrep, ItemState.Missing, ""), TargetOs.MacOS).Should().BeNull();
        Uninstalls.For(ripgrep, new ItemResult(ripgrep, ItemState.CheckFailed, ""), TargetOs.MacOS).Should().BeNull();
        Uninstalls.For(ripgrep, new ItemResult(ripgrep, ItemState.CantCheckHere, ""), TargetOs.Windows).Should().BeNull();
        Uninstalls.For(rust, Toolchain(rust, ItemState.Missing), TargetOs.MacOS).Should().BeNull();
        Uninstalls.For(rust, Toolchain(rust, ItemState.Drifted), TargetOs.MacOS).Should().BeNull("rustup has other toolchains, not this one");
    }

    [TestMethod]
    public void Dotfiles_settings_manual_steps_and_wishes_have_no_uninstall()
    {
        CatalogItem[] items =
        [
            Item(new SpecItem("zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, new NativeEntry(".zshrc")),
            Item(new SpecItem("caps", ItemKind.Setting) { Check = "true" }),
            Item(new SpecItem("signin", ItemKind.Manual)),
            Item(new SpecItem("someday", ItemKind.Wish)),
        ];

        foreach (var item in items)
        {
            Uninstalls.For(item, new ItemResult(item, ItemState.Ok, ""), TargetOs.MacOS).Should().BeNull(item.Id);
        }
    }

    [TestMethod]
    public void Display_quotes_only_what_a_shell_would_need()
    {
        new UninstallCommand("brew", ["uninstall", "--cask", "homebrew/cask/ghostty"]).Display.Should().Be("brew uninstall --cask homebrew/cask/ghostty");
        new UninstallCommand("tool", ["a b", "it's"]).Display.Should().Be("tool 'a b' 'it'\\''s'");
    }

    // ---- Uninstaller ----

    private static readonly UninstallPlan TwoCommands = new("node", "Node.js.",
        [new UninstallCommand("fnm", ["uninstall", "22"]), new UninstallCommand("mise", ["uninstall", "node@22.11.0"])], []);

    [TestMethod]
    public async Task Without_a_persons_confirmation_nothing_runs()
    {
        var transport = new FakeTransport().Expect(_ => true, Results.Ok());

        var outcome = await Uninstaller.RunAsync(transport, TwoCommands, confirmedByPerson: false);

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().StartWith("Nothing was uninstalled");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_plan_with_no_commands_runs_nothing()
    {
        var transport = new FakeTransport().Expect(_ => true, Results.Ok());
        var manual = new UninstallPlan("dotnet", ".NET 10.", [], [], ManualSteps: "by hand");

        var outcome = await Uninstaller.RunAsync(transport, manual, confirmedByPerson: true);

        outcome.Ok.Should().BeFalse();
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task It_runs_exactly_the_planned_commands_with_the_terminal()
    {
        var transport = new FakeTransport().Expect(_ => true, Results.Ok());

        var outcome = await Uninstaller.RunAsync(transport, TwoCommands, confirmedByPerson: true);

        outcome.Should().Be(new UninstallOutcome(true, "Uninstalled node."));
        transport.Calls.Select(c => (c.Executable, string.Join(' ', c.Arguments))).Should().Equal(
            ("fnm", "uninstall 22"), ("mise", "uninstall node@22.11.0"));
        transport.Calls.Should().OnlyContain(c => c.Interactive, "an uninstaller's question or sudo's password prompt must reach the person");
    }

    [TestMethod]
    public async Task It_stops_at_the_first_command_that_fails()
    {
        var transport = new FakeTransport().Expect(_ => true, Results.Fail("", 1));

        var outcome = await Uninstaller.RunAsync(transport, TwoCommands, confirmedByPerson: true);

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().Be("node wasn't uninstalled: fnm uninstall 22 failed (exit code 1); what it said is above.");
        transport.Calls.Should().ContainSingle();
    }

    [TestMethod]
    public async Task A_failure_after_a_command_worked_says_it_is_partly_uninstalled()
    {
        var transport = new FakeTransport()
            .Expect("fnm", ["uninstall"], Results.Ok())
            .Expect(_ => true, Results.Fail("", 2));

        var outcome = await Uninstaller.RunAsync(transport, TwoCommands, confirmedByPerson: true);

        outcome.Summary.Should().StartWith("node is only partly uninstalled: mise uninstall node@22.11.0 failed (exit code 2)");
    }
}
