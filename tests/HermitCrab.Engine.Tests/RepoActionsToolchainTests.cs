using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsToolchainTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Brewfile = "/repo/Brewfile";

    private static RepoActions Build(FakeTransport transport, TargetOs os = TargetOs.MacOS)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        return new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], []));
    }

    /// <summary>A repo drafted on a Mac: a spec, a Brewfile and its install script, and what chezmoi ignores.</summary>
    private static FakeTransport Repo(string? miseSource = null) => new FakeTransport()
        .WithFile(Spec, "items: []\n")
        .WithFile(Brewfile, "brew \"git\"\n")
        .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n")
        .Expect(c => c.Arguments.Contains("source-path"), miseSource is null ? Results.Fail("not managed") : Results.Ok(miseSource + "\n"));

    private static SpecItem Loaded(FakeTransport transport) => SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();

    [TestMethod]
    public async Task Node_through_fnm_writes_the_item_fnm_in_the_brewfile_and_both_fnm_scripts()
    {
        var transport = Repo();

        var result = await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "24", note: "Each project's .nvmrc picks.");

        result.Problem.Should().BeNull();
        Loaded(transport).Should().BeEquivalentTo(new { Id = "node", Kind = ItemKind.Toolchain, Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24", Os = Array.Empty<TargetOs>(), Note = "Each project's .nvmrc picks." });
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"fnm\"\n");
        transport.Files.Should().ContainKeys(
            "/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl",
            "/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.ps1.tmpl");
        result.Summary.Should().Be("Added node to hermitcrab.yaml: Node.js 24 through fnm. Also wrote the chezmoi scripts that install it, fnm in the Brewfile. " +
            "Your shell needs eval \"$(fnm env --use-on-cd --shell zsh)\" in ~/.zshrc (bash: --shell bash, in ~/.bashrc), so the shell finds fnm's Node.");
    }

    [TestMethod]
    public async Task What_the_repo_has_already_is_left_as_it_is()
    {
        var transport = Repo()
            .WithFile(Brewfile, "tap \"x/y\"\nbrew \"fnm\"\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl", "# mine\n");

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "22", "node-22")).Problem.Should().BeNull();

        transport.Files[Brewfile].Should().Be("tap \"x/y\"\nbrew \"fnm\"\n");
        transport.Files["/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl"].Should().Be("# mine\n");
    }

    [TestMethod]
    public async Task Through_mise_the_tool_goes_under_tools_in_mises_config_source_template_and_all()
    {
        var transport = Repo("/repo/dot_config/mise/config.toml.tmpl")
            .WithFile("/repo/dot_config/mise/config.toml.tmpl", "[env]\nX = \"1\"\n\n[tools]\nripgrep = \"15\"\n{{ if eq .profile \"work\" }}go = \"1.25\"{{ end }}\n");

        var result = await Build(transport).AddToolchainAsync("python", ToolchainInstaller.Mise, "3.14");

        result.Problem.Should().BeNull();
        transport.Files["/repo/dot_config/mise/config.toml.tmpl"].Should().Be(
            "[env]\nX = \"1\"\n\n[tools]\npython = \"3.14\"\nripgrep = \"15\"\n{{ if eq .profile \"work\" }}go = \"1.25\"{{ end }}\n");
        transport.Files[Brewfile].Should().EndWith("brew \"mise\"\n");
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl");
        Loaded(transport).Via.Should().Be(ToolchainInstaller.Mise);
    }

    /// <summary>chezmoi would replace the user's own config with one that has only this tool.</summary>
    [TestMethod]
    public async Task A_mise_config_on_this_machine_but_not_in_the_repo_is_refused_and_nothing_is_written()
    {
        var transport = Repo().WithFile("/Users/t/.config/mise/config.toml", "[tools]\nnode = \"22\"\n");
        var before = transport.Files;

        var result = await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Mise, "24");

        result.Problem.Should().Be("~/.config/mise/config.toml is on this machine but not in the spec repo. Add it first (chezmoi add ~/.config/mise/config.toml), then the toolchain.");
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    [DataRow("node", "24")]
    [DataRow("go", "1.26")]
    public async Task With_no_mise_config_anywhere_one_is_started_with_just_this_tool(string runtime, string version)
    {
        var transport = Repo();

        (await Build(transport).AddToolchainAsync(runtime, ToolchainInstaller.Mise, version)).Problem.Should().BeNull();

        Loaded(transport).Should().BeEquivalentTo(new { Runtime = runtime, Via = ToolchainInstaller.Mise, Version = version });
        transport.Files["/repo/dot_config/mise/config.toml"].Should().Be($"[tools]\n{runtime} = \"{version}\"\n");
    }

    [TestMethod]
    public async Task A_tool_mises_config_asks_for_at_another_version_is_refused()
    {
        var transport = Repo("/repo/dot_config/mise/config.toml").WithFile("/repo/dot_config/mise/config.toml", "[tools]\nnode = \"22\"\n");

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Mise, "24")).Problem
            .Should().Be("mise's config already has node at \"22\". Add the toolchain at that version, or change it there first.");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public void A_tool_goes_into_a_new_tools_table_when_the_config_has_none()
    {
        RepoActions.WithMiseTool("[env]\nX = \"1\"\n", "dotnet", "10").Should().Be(("[env]\nX = \"1\"\n\n[tools]\ndotnet = \"10\"\n", null));
        RepoActions.WithMiseTool("", "node", "24").Should().Be(("[tools]\nnode = \"24\"\n", null));
    }

    /// <summary>jdx.mise depends on the Visual C++ redistributable, which failed inside winget configure on two fresh
    /// Windows Server VMs (0x8A150110), while a plain winget install worked: so mise's own script installs it.</summary>
    [TestMethod]
    public async Task Through_mise_on_windows_mise_isnt_put_in_the_winget_configuration_and_its_script_installs_it()
    {
        var configuration = RepoSetup.WingetConfiguration([("Git.Git", "winget")]);
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile("/repo\\configuration.dsc.yaml", configuration)
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

        (await Build(transport, TargetOs.Windows).AddToolchainAsync("node", ToolchainInstaller.Mise, "24")).Problem.Should().BeNull();

        transport.Files["/repo\\configuration.dsc.yaml"].Should().Be(configuration);
        transport.Files[$"/repo\\{RepoSetup.MiseScriptName.Replace('/', '\\')}.ps1.tmpl"]
            .Should().Contain("winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements");
    }

    [TestMethod]
    public async Task Official_on_windows_is_a_winget_resource_indented_as_the_others_and_the_item_is_for_windows()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile("/repo\\configuration.dsc.yaml", RepoSetup.WingetConfiguration([("Git.Git", "winget")]));

        var result = await Build(transport, TargetOs.Windows).AddToolchainAsync("dotnet", ToolchainInstaller.Official, "10");

        result.Problem.Should().BeNull();
        var configuration = WingetConfigurationParser.Parse(transport.Files["/repo\\configuration.dsc.yaml"]);
        configuration.Diagnostics.Should().BeEmpty();
        configuration.Packages.Select(p => (p.ResourceId, p.PackageId)).Should().Equal(("Git.Git", "Git.Git"), ("Microsoft.DotNet.SDK.10", "Microsoft.DotNet.SDK.10"));
        var item = SpecLoader.Parse(transport.Files["/repo\\hermitcrab.yaml"]).Spec!.Items.Single();
        item.Os.Should().Equal(TargetOs.Windows);
        transport.Files.Keys.Should().NotContain(k => k.Contains(".chezmoiscripts"), "the WinGet configuration's own script installs it");
    }

    /// <summary>The install manager comes from its MSI, which the toolchain's own script installs as an administrator:
    /// the WinGet configuration isn't touched.</summary>
    [TestMethod]
    public async Task Python_on_windows_writes_the_pymanager_script_and_leaves_the_winget_configuration_alone()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile("/repo\\configuration.dsc.yaml", RepoSetup.WingetConfiguration([("Git.Git", "winget")]));
        var before = transport.Files["/repo\\configuration.dsc.yaml"];

        var result = await Build(transport, TargetOs.Windows).AddToolchainAsync("python", ToolchainInstaller.Official, "3.14");

        result.Problem.Should().BeNull();
        transport.Files.Should().ContainKey("/repo\\.chezmoiscripts\\run_onchange_after_install-python-manager.ps1.tmpl");
        transport.Files["/repo\\configuration.dsc.yaml"].Should().Be(before);
        result.Summary.Should().Contain("The Python install manager comes from an MSI an administrator installs once:")
            .And.Contain("Your shell needs %LocalAppData%\\Python\\bin on your user PATH");
        SpecLoader.Parse(transport.Files["/repo\\hermitcrab.yaml"]).Spec!.Items.Single().Os.Should().Equal(TargetOs.Windows);
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "/repo/", "install-go-official.sh.tmpl")]
    [DataRow(TargetOs.Linux, "/repo/", "install-go-official.sh.tmpl")]
    [DataRow(TargetOs.Windows, "/repo\\", "install-go-msi.ps1.tmpl")]
    public async Task Official_go_writes_the_script_and_an_os_specific_spec(TargetOs os, string root, string script)
    {
        var transport = new FakeTransport().WithFile(root + "hermitcrab.yaml", "items: []\n");

        var result = await Build(transport, os).AddToolchainAsync("go", ToolchainInstaller.Official, "1.27");

        result.Problem.Should().BeNull();
        var item = SpecLoader.Parse(transport.Files[root + "hermitcrab.yaml"]).Spec!.Items.Single();
        item.Os.Should().Equal(os);
        item.Via.Should().Be(ToolchainInstaller.Official);
        transport.Files.Keys.Should().ContainSingle(k => k.EndsWith(script, StringComparison.Ordinal));
        transport.Files.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task Node_has_no_official_installer_on_windows_so_that_is_refused()
    {
        var transport = new FakeTransport();

        (await Build(transport, TargetOs.Windows).AddToolchainAsync("node", ToolchainInstaller.Official, "24")).Problem
            .Should().Be("the official installer doesn't install Node.js on Windows; here it's mise or fnm.");
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_version_its_installer_doesnt_take_is_refused()
    {
        (await Build(new FakeTransport(), TargetOs.Windows).AddToolchainAsync("rust", ToolchainInstaller.Official, "nightly")).Problem
            .Should().Be("rustup, through WinGet has Rust stable here, not nightly.");
    }

    [TestMethod]
    public async Task Official_dotnet_on_a_mac_is_microsofts_pkg_for_this_os_only_and_its_fix_runs_in_a_terminal()
    {
        var transport = Repo();

        var result = await Build(transport).AddToolchainAsync("dotnet", ToolchainInstaller.Official, "10");

        result.Problem.Should().BeNull();
        Loaded(transport).Should().BeEquivalentTo(new { Os = new[] { TargetOs.MacOS }, Installer = (string?)null });
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-dotnet-pkg.sh.tmpl");
        transport.Files.Keys.Should().NotContain(k => k.Contains("install-dotnet-official"));
        transport.Files[Brewfile].Should().Be("brew \"git\"\n", "Microsoft's .pkg needs nothing from Homebrew");
        result.Summary.Should().Contain("needs your password, so its fix is run in a terminal");
    }

    [TestMethod]
    public async Task Dotnet_per_user_is_named_in_the_spec_and_says_what_the_shell_needs()
    {
        var transport = Repo();

        var result = await Build(transport).AddToolchainAsync("dotnet", ToolchainInstaller.Official, "10", installer: "user");

        result.Problem.Should().BeNull();
        transport.Files[Spec].Should().Contain("    installer: user\n");
        Loaded(transport).Installer.Should().Be("user");
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-dotnet-official.sh.tmpl");
        result.Summary.Should().Contain("export DOTNET_ROOT=$HOME/.dotnet");
    }

    [TestMethod]
    public async Task A_second_fnm_toolchain_is_added_as_fnms_default_or_refused_until_one_is()
    {
        var transport = Repo().WithFile(Spec, "items:\n  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n");

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "22", "node-22")).Problem.Should().Be(
            "Toolchains `node` and `node-22` all install Node.js through fnm on a macOS machine, and fnm has one default: mark one of them `default: true`.");

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "22", "node-22", fnmDefault: true)).Problem.Should().BeNull();
        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Select(i => (i.Id, i.Default)).Should().Equal(("node", false), ("node-22", true));
    }

    [TestMethod]
    public async Task A_new_brewfile_gets_its_install_script_and_is_ignored_by_chezmoi()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n").Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "24")).Problem.Should().BeNull();

        transport.Files[Brewfile].Should().Be("brew \"fnm\"\n");
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl");
        transport.Files["/repo/.chezmoiignore"].Should().Be("Brewfile\n");
    }

    [TestMethod]
    public async Task An_id_already_in_the_spec_is_refused_before_anything_is_written()
    {
        var transport = Repo().WithFile(Spec, "items:\n  - id: node\n    kind: manual\n");
        var before = transport.Files;

        (await Build(transport).AddToolchainAsync("node", ToolchainInstaller.Fnm, "24")).Problem
            .Should().Be("Item `node`: duplicate id; it is already used on line 2.");
        transport.Files.Should().BeEquivalentTo(before);
    }
}
