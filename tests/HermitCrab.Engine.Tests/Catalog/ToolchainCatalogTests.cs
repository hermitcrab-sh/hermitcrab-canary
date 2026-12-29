using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Catalog;

[TestClass]
public sealed class ToolchainCatalogTests
{
    private static ItemCatalogResult Build(string item, TargetOs os, params NativeSource[] sources) =>
        ItemCatalog.Build(SpecLoader.Parse("items:\n" + item).Spec!, sources, null, os);

    private static readonly NativeSource Winget = new WingetConfiguration(
        [new("Microsoft.DotNet.SDK.10", "Microsoft.DotNet.SDK.10", null, new(4, 5)), new("Git.Git", "Git.Git", null, new(9, 5))], []).ToNativeSource();

    [TestMethod]
    public void Through_mise_a_toolchain_stands_for_its_tools_entry_so_mise_checks_it_and_it_isnt_listed_twice()
    {
        var result = Build("  - id: node\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: \"24\"\n",
            TargetOs.MacOS, MiseConfigParser.Parse("[tools]\nnode = \"24\"\npython = \"3.14\"\n"));

        result.Diagnostics.Should().BeEmpty();
        result.Items.Select(i => (i.Id, i.Kind)).Should().Equal(("node", ItemKind.Toolchain), ("python", ItemKind.Package));
        var node = result.Items[0];
        node.Item.Backend.Should().Be(PackageBackend.Mise);
        node.Native!.Id.Should().Be("node");
    }

    [TestMethod]
    public void A_version_mises_config_doesnt_ask_for_is_warned_about_because_mise_installs_what_its_config_says()
    {
        var result = Build("  - id: node\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: \"24\"\n",
            TargetOs.MacOS, MiseConfigParser.Parse("[tools]\nnode = \"22\"\n"));

        result.Diagnostics.Should().ContainSingle().Which.Message.Should().Be(
            "Toolchain `node` asks for Node.js \"24\" in hermitcrab.yaml, but mise's config asks for \"22\"; mise installs what its config says.");
    }

    [TestMethod]
    public void Through_mise_with_no_entry_nothing_installs_it_and_that_is_said()
    {
        var result = Build("  - id: py\n    kind: toolchain\n    runtime: python\n    via: mise\n    version: \"3.14\"\n",
            TargetOs.MacOS, MiseConfigParser.Parse("[tools]\n"));

        result.Diagnostics.Should().ContainSingle().Which.Message.Should().Be(
            "Toolchain `py` is installed by mise, but mise config doesn't list python, so nothing installs it.");
        result.Items.Single().Item.Backend.Should().Be(PackageBackend.Mise, "mise still checks it, and says it isn't in its config");
    }

    [TestMethod]
    public void Official_on_windows_is_the_winget_resource_which_a_mac_doesnt_list_as_a_package_of_its_own()
    {
        const string Item = "  - id: dotnet\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n";

        var windows = Build(Item, TargetOs.Windows, Winget);
        windows.Items.Select(i => i.Id).Should().Equal("dotnet", "Git.Git");
        windows.Items[0].Native!.Id.Should().Be("Microsoft.DotNet.SDK.10");
        windows.Items[0].Item.Backend.Should().Be(PackageBackend.Winget);

        var mac = Build(Item, TargetOs.MacOS, Winget);
        mac.Items.Select(i => i.Id).Should().Equal("dotnet", "Git.Git");
        mac.Items[0].Native.Should().BeNull("on a Mac official is Microsoft's script, not this resource");
        mac.Items[0].Item.Backend.Should().BeNull();
    }

    [TestMethod]
    public void Through_fnm_a_toolchain_lives_in_the_spec_alone()
    {
        var result = Build("  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n",
            TargetOs.MacOS, MiseConfigParser.Parse("[tools]\nnode = \"22\"\n"));

        result.Items.Select(i => (i.Id, i.Kind)).Should().Equal(("node", ItemKind.Toolchain), ("node", ItemKind.Package));
        result.Items[0].Native.Should().BeNull();
    }

    [TestMethod]
    public void A_machines_only_fnm_toolchain_is_fnms_default_and_of_two_only_the_marked_one_is()
    {
        const string Two = "  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n" +
            "  - id: node-work\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n    profiles: [work]\n    default: true\n";
        var spec = SpecLoader.Parse("items:\n" + Two).Spec!;

        ItemCatalog.Build(spec, [], null, TargetOs.MacOS).Items.Select(i => (i.Id, i.Item.Default)).Should().Equal(("node", true), ("node-work", true));
        ItemCatalog.Build(spec, [], "work", TargetOs.MacOS).Items.Select(i => (i.Id, i.Item.Default)).Should().Equal(("node", false), ("node-work", true));
    }

    [TestMethod]
    public void Official_isnt_checked_where_it_isnt_offered_and_says_where_it_is()
    {
        var node = new CatalogItem(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Official, Version = "24" }, null);
        var mac = new FakeTransport().Target;

        Applicability.CantCheckHere(node, mac).Should().BeNull();
        Applicability.CantCheckHere(node, mac with { Os = TargetOs.Linux })!.Summary.Should().Be(
            "Node.js through the official installer is set up for macOS; this machine runs Linux. Here it's mise or fnm.");
        Applicability.CantCheckHere(node, mac with { Os = TargetOs.Windows })!.Summary.Should().Be(
            "Node.js through the official installer is set up for macOS; this machine runs Windows. Here it's mise or fnm.");
        Applicability.CantCheckHere(node with { Item = node.Item with { Via = ToolchainInstaller.Fnm } }, mac with { Os = TargetOs.Linux }).Should().BeNull();
    }
}
