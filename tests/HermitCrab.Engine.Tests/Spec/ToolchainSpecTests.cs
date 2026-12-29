using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ToolchainSpecTests
{
    private static SpecLoadResult Parse(string item) => SpecLoader.Parse("items:\n" + item);

    private static IEnumerable<string> Errors(SpecLoadResult result) =>
        result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message);

    [TestMethod]
    public void A_toolchain_names_its_runtime_who_installs_it_and_its_version()
    {
        var result = Parse("""
              - id: node
                kind: toolchain
                runtime: node
                via: fnm
                version: "24"
                os: [macos]
                profiles: [work]
                note: Each project's .nvmrc picks its version.
            """);

        result.Diagnostics.Should().BeEmpty();
        result.Spec!.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new SpecItem("node", ItemKind.Toolchain)
        {
            Runtime = "node",
            Via = ToolchainInstaller.Fnm,
            Version = "24",
            Os = [TargetOs.MacOS],
            Profiles = ["work"],
            Note = "Each project's .nvmrc picks its version.",
        }, o => o.Excluding(i => i.Location));
    }

    [TestMethod]
    public void Each_part_it_lacks_is_an_error_that_says_what_it_can_be()
    {
        Errors(Parse("  - id: x\n    kind: toolchain\n")).Should().BeEquivalentTo(
            "Item `x`: a toolchain needs a `runtime`: node, python, dotnet, rust or go.",
            "Item `x`: a toolchain needs `via`, who installs it: mise, fnm or official.",
            "Item `x`: a toolchain needs a `version`, such as \"24\".");
    }

    [TestMethod]
    public void A_runtime_or_installer_nobody_knows_is_refused()
    {
        Errors(Parse("  - id: x\n    kind: toolchain\n    runtime: ruby\n    via: mise\n    version: \"3.4\"\n"))
            .Should().Equal("Item `x`: `runtime` is `ruby`; expected one of: node, python, dotnet, rust, go.");
        Errors(Parse("  - id: x\n    kind: toolchain\n    runtime: node\n    via: nvm\n    version: \"24\"\n"))
            .Should().Equal("Item `x`: `via` is `nvm`; expected one of: mise, fnm, official.");
    }

    [TestMethod]
    public void An_installer_the_runtime_isnt_offered_with_is_refused()
    {
        Errors(Parse("  - id: py\n    kind: toolchain\n    runtime: python\n    via: fnm\n    version: \"3.14\"\n"))
            .Should().Equal("Item `py`: fnm doesn't install Python; choose mise or official.");
    }

    [TestMethod]
    public void A_version_yaml_would_read_as_a_number_must_be_quoted()
    {
        Errors(Parse("  - id: py\n    kind: toolchain\n    runtime: python\n    via: mise\n    version: 3.10\n")).Should().Equal(
            "Item `py`: write the version in quotes, `version: \"3.10\"`. Unquoted, YAML reads it as a number, which turns 3.10 into 3.1.");
        Errors(Parse("  - id: py\n    kind: toolchain\n    runtime: python\n    via: mise\n    version: \"3.10\"\n")).Should().BeEmpty();
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: 24\n")).Should().BeEmpty("a whole number reads back the same");
    }

    /// <summary>The version is written into a chezmoi script's shell commands.</summary>
    [TestMethod]
    public void A_version_that_isnt_written_like_one_is_refused()
    {
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24; rm -rf ~\"\n")).Should().Equal(
            "Item `n`: `24; rm -rf ~` can't be a version: use letters, digits, dots, dashes and underscores.");
    }

    [TestMethod]
    public void An_installer_names_one_of_the_choices_own_and_only_where_it_has_more_than_one()
    {
        var user = Parse("  - id: d\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    installer: user\n    version: \"10\"\n");
        user.Diagnostics.Should().BeEmpty();
        user.Spec!.Items.Single().Installer.Should().Be("user");

        Errors(Parse("  - id: d\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    installer: shared\n    version: \"10\"\n"))
            .Should().Equal("Item `d`: `installer` is `shared`; .NET SDK through the official installer can be system or user.");
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: fnm\n    installer: user\n    version: \"24\"\n"))
            .Should().Equal("Item `n`: Node.js through fnm has no `installer` to choose; leave it out.");
    }

    [TestMethod]
    public void An_os_the_item_names_must_be_one_its_choice_is_offered_on_and_the_error_says_what_is()
    {
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: official\n    version: \"24\"\n    os: [macos, windows]\n"))
            .Should().Equal("Item `n`: Node.js through the official installer isn't offered on Windows; there it's mise or fnm.");
        Errors(Parse("  - id: d\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    installer: user\n    version: \"10\"\n    os: windows\n"))
            .Should().Equal("Item `d`: .NET SDK through the official installer (user) isn't offered on Windows; there it's mise or official.");
    }

    [TestMethod]
    public void Official_go_has_one_numeric_version_per_machine()
    {
        const string First = "  - id: go\n    kind: toolchain\n    runtime: go\n    via: official\n    version: \"1.27\"\n    os: linux\n    profiles: home\n";
        const string Second = "  - id: other\n    kind: toolchain\n    runtime: go\n    via: official\n    version: \"1.26.4\"\n";

        Errors(Parse(First + Second)).Should().ContainSingle().Which.Should().Contain("same system Go installation");
        Errors(Parse(First + Second + "    profiles: work\n")).Should().BeEmpty();
        Errors(Parse(First + Second + "    os: windows\n")).Should().BeEmpty();
        Errors(Parse(First.Replace("1.27", "latest", StringComparison.Ordinal))).Should().ContainSingle().Which.Should().Contain("release line");
    }

    private const string TwoFnm = """
          - id: node
            kind: toolchain
            runtime: node
            via: fnm
            version: "24"
          - id: node-22
            kind: toolchain
            runtime: node
            via: fnm
            version: "22"

        """;

    [TestMethod]
    public void Two_fnm_toolchains_on_one_machine_need_one_of_them_marked_default()
    {
        Errors(Parse(TwoFnm)).Should().Equal(
            "Toolchains `node` and `node-22` all install Node.js through fnm on a macOS machine, and fnm has one default: mark one of them `default: true`.");
        Errors(Parse(TwoFnm + "    default: true\n")).Should().BeEmpty();
        Errors(Parse(TwoFnm.Replace("version: \"24\"", "version: \"24\"\n    default: true") + "    default: true\n")).Should().Equal(
            "Toolchains `node` and `node-22` are each `default: true` on a macOS machine, and fnm has one default: keep it on one.");
    }

    /// <summary>Worked out per kind of machine: these two never meet on one, so neither needs marking.</summary>
    [TestMethod]
    public void Fnm_toolchains_for_different_oses_or_profiles_dont_meet_and_need_no_default()
    {
        Errors(Parse(TwoFnm.Replace("version: \"22\"", "version: \"22\"\n    os: windows").Replace("version: \"24\"", "version: \"24\"\n    os: macos"))).Should().BeEmpty();
        Errors(Parse(TwoFnm + "    profiles: [work]\n")).Should().Equal(
            "Toolchains `node` and `node-22` all install Node.js through fnm on a macOS machine of the work profile, and fnm has one default: mark one of them `default: true`.");
    }

    [TestMethod]
    public void Default_is_a_flag_for_fnm_toolchains_only()
    {
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: \"24\"\n    default: true\n"))
            .Should().Equal("Item `n`: `default` is only for fnm toolchains, which share fnm's one default Node.");
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n    default: yes please\n"))
            .Should().Equal("Item `n`: `default` is true or false.");
    }

    [TestMethod]
    public void A_toolchains_keys_belong_to_toolchains_and_a_packages_backend_isnt_one()
    {
        Errors(Parse("  - id: n\n    kind: manual\n    via: fnm\n")).Should().Equal("Item `n`: `via` only applies to toolchain items, not manual.");
        Errors(Parse("  - id: n\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: \"24\"\n    backend: mise\n"))
            .Should().Equal("Item `n`: `backend` only applies to package items, not toolchain.");
    }
}
