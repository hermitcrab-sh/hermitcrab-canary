using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsRemoveTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Brewfile = "/repo/Brewfile";
    private const string Winget = "/repo/configuration.dsc.yaml";
    private const string Kept = "It stays installed on this machine; HermitCrab just stops managing it.";

    private static RepoActions Build(FakeTransport transport, TargetOs os = TargetOs.MacOS, params CatalogItem[] items)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        return new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []));
    }

    // Every command the removal runs needs a rule: chezmoi names no mise config unless a test says it does.
    private static FakeTransport Repo(string spec = "items: []\n", string? miseSource = null) => new FakeTransport()
        .WithFile(Spec, spec)
        .Expect(c => c.Arguments.Contains("source-path"), miseSource is null ? Results.Fail("not managed") : Results.Ok(miseSource + "\n"));

    private static CatalogItem Listed(string id, PackageBackend backend, string? file = null) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = backend }, new NativeEntry(id) { File = file, Profile = file?[(file.IndexOf('.') + 1)..] });

    // The spec's own item, as the catalog has it, with or without a native entry.
    private static CatalogItem InSpec(string yaml, string id, NativeEntry? native = null)
    {
        var item = SpecLoader.Parse(yaml).Spec!.Items.Single(i => i.Id == id);
        return new CatalogItem(native is null || item.Kind != ItemKind.Toolchain ? item : item with { Backend = PackageBackend.Mise }, native) { InSpec = true };
    }

    private static IReadOnlyList<string> Ids(string yaml) => [.. SpecLoader.Parse(yaml).Spec!.Items.Select(i => i.Id)];

    // ---- Native files ----

    /// <summary>Its neighbours share its name's start (ripgrep-all) or end, so a match by prefix or the wrong line
    /// would show here; every other byte, the comment and the missing newline at the end included, stays.</summary>
    [TestMethod]
    public async Task A_brewfile_package_loses_exactly_its_line_and_nothing_else_changes()
    {
        const string brewfile = "tap \"x/y\"\nbrew \"ripgrep-all\"\nbrew \"ripgrep\" # search\nbrew \"x/y/ripgrep2\"\ncask \"ghostty\"";
        var transport = Repo().WithFile(Brewfile, brewfile);

        var result = await Build(transport).RemoveAsync(Listed("ripgrep", PackageBackend.Brew));

        result.Problem.Should().BeNull();
        result.Summary.Should().Be($"Removed ripgrep from the Brewfile. {Kept}");
        transport.Files[Brewfile].Should().Be("tap \"x/y\"\nbrew \"ripgrep-all\"\nbrew \"x/y/ripgrep2\"\ncask \"ghostty\"");
        transport.Files[Spec].Should().Be("items: []\n");
        transport.Calls.Should().BeEmpty("nothing is uninstalled");
    }

    [TestMethod]
    public async Task A_package_from_a_profiles_brewfile_is_taken_out_of_that_file_only()
    {
        var transport = Repo()
            .WithFile(Brewfile, "brew \"jq\"\nbrew \"git\"\n")
            .WithFile("/repo/Brewfile.work", "brew \"git\"\nbrew \"jq\"\ncask \"slack\"\n");

        var result = await Build(transport).RemoveAsync(Listed("jq", PackageBackend.Brew, "Brewfile.work"));

        result.Summary.Should().Be($"Removed jq from Brewfile.work. {Kept}");
        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"git\"\ncask \"slack\"\n");
        transport.Files[Brewfile].Should().Be("brew \"jq\"\nbrew \"git\"\n");
    }

    [TestMethod]
    public async Task A_winget_package_loses_its_whole_resource_and_its_neighbours_stay_byte_for_byte()
    {
        var transport = Repo().WithFile(Winget, RepoSetup.WingetConfiguration([("Git.GitLFS", "winget"), ("Git.Git", "winget"), ("jqlang.jq", "winget")]));

        var result = await Build(transport).RemoveAsync(Listed("Git.Git", PackageBackend.Winget));

        result.Problem.Should().BeNull();
        result.Summary.Should().Be($"Removed Git.Git from configuration.dsc.yaml. {Kept}");
        transport.Files[Winget].Should().Be(RepoSetup.WingetConfiguration([("Git.GitLFS", "winget"), ("jqlang.jq", "winget")]));
    }

    private const string GitResource = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";
    private const string DeveloperMode = "    - resource: Microsoft.Windows.Developer/DeveloperMode\n      id: dev\n      settings:\n        Ensure: Present\n";

    /// <summary>A bare <c>resources:</c> reads as no list at all, which the parser refuses, so the last package leaves
    /// <c>resources: []</c>: the key's indent, its comment, the line endings and every other line stay.</summary>
    [TestMethod]
    [DataRow("properties:\n  configurationVersion: 0.2.0\n  resources:\n" + GitResource, "properties:\n  configurationVersion: 0.2.0\n  resources: []\n")]
    [DataRow("properties:\r\n  configurationVersion: 0.2.0\r\n  resources:\r\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\r\n      id: Git.Git\r\n      settings:\r\n        id: Git.Git\r\n        source: winget\r\n",
        "properties:\r\n  configurationVersion: 0.2.0\r\n  resources: []\r\n")]
    [DataRow("properties:\n  resources: # mine\n" + GitResource, "properties:\n  resources: [] # mine\n")]
    [DataRow("# Packages\nproperties:\n  resources:\n  # tools\n  - resource: Microsoft.WinGet.DSC/WinGetPackage\n    id: Git.Git\n    settings:\n      id: Git.Git\n\n  configurationVersion: 0.2.0",
        "# Packages\nproperties:\n  resources: []\n  # tools\n\n  configurationVersion: 0.2.0")]
    public void The_last_winget_package_leaves_an_empty_resources_list(string yaml, string expected)
    {
        var (text, problem) = RepoActions.WithoutWingetPackages(yaml, new HashSet<string>(["Git.Git"]));

        problem.Should().BeNull();
        text.Should().Be(expected);
        var after = WingetConfigurationParser.Parse(text!);
        after.Diagnostics.Should().BeEmpty();
        after.Packages.Should().BeEmpty();
    }

    [TestMethod]
    public void Every_package_left_out_at_once_leaves_an_empty_list_too() =>
        RepoActions.WithoutWingetPackages(RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("jqlang.jq", "winget")]), new HashSet<string>(["Git.Git", "jqlang.jq"]))
            .Should().Be(("properties:\n  configurationVersion: 0.2.0\n  resources: []\n", (string?)null));

    /// <summary>A setting's resource left in the list keeps it a list, so nothing is written in its place.</summary>
    [TestMethod]
    [DataRow("properties:\n  resources:\n" + DeveloperMode + GitResource, "properties:\n  resources:\n" + DeveloperMode)]
    [DataRow("properties:\n  resources:\n" + GitResource + DeveloperMode, "properties:\n  resources:\n" + DeveloperMode)]
    public void The_last_package_beside_a_setting_leaves_the_setting_and_no_empty_list(string yaml, string expected) =>
        RepoActions.WithoutWingetPackages(yaml, new HashSet<string>(["Git.Git"])).Should().Be((expected, (string?)null));

    [TestMethod]
    [DataRow("configuration.dsc.yaml")]
    [DataRow("configuration.work.dsc.yaml")]
    public async Task The_only_winget_package_in_a_file_can_be_removed(string file)
    {
        var path = "/repo/" + file;
        var transport = Repo().WithFile(path, RepoSetup.WingetConfiguration([("Git.Git", "winget")]));

        var result = await Build(transport).RemoveAsync(Listed("Git.Git", PackageBackend.Winget, file == "configuration.dsc.yaml" ? null : file));

        result.Problem.Should().BeNull();
        result.Summary.Should().Be($"Removed Git.Git from {file}. {Kept}");
        transport.Files[path].Should().Be("properties:\n  configurationVersion: 0.2.0\n  resources: []\n");
    }

    [TestMethod]
    public async Task A_mise_tool_loses_its_line_in_the_source_chezmoi_names()
    {
        const string source = "/repo/dot_config/mise/config.toml.tmpl";
        var transport = Repo(miseSource: source).WithFile(source, "[env]\nX = \"1\"\n\n[tools]\ngolangci-lint = \"latest\"\ngo = \"1.25\"\ngopls = \"latest\"\n");

        var result = await Build(transport).RemoveAsync(Listed("go", PackageBackend.Mise));

        result.Summary.Should().Be($"Removed go from mise's config. {Kept} chezmoi apply takes it out of ~/.config/mise/config.toml here too, so mise stops providing it.");
        transport.Files[source].Should().Be("[env]\nX = \"1\"\n\n[tools]\ngolangci-lint = \"latest\"\ngopls = \"latest\"\n");
    }

    // ---- The spec ----

    private const string Commented = """
        # My machine
        items:
          # Shell
          - id: ripgrep-all
            kind: package
            backend: brew
            note: "rga"

          - id: ripgrep
            kind: package
            backend: brew
            # why
            note: >-
              search
              fast
          - id: Ripgrep
            kind: manual
          # last
          - id: zed
            kind: wish
            os: [macos]

        """;

    [TestMethod]
    public void The_first_item_goes_with_its_lines_and_the_comment_and_blank_line_around_it_stay() =>
        RepoActions.WithoutSpecItem(Commented, "ripgrep-all").Should().Be(("""
            # My machine
            items:
              # Shell

              - id: ripgrep
                kind: package
                backend: brew
                # why
                note: >-
                  search
                  fast
              - id: Ripgrep
                kind: manual
              # last
              - id: zed
                kind: wish
                os: [macos]

            """, (string?)null));

    /// <summary>Ripgrep is another item: ids are matched exactly, as the loader keeps them.</summary>
    [TestMethod]
    public void A_middle_item_goes_with_its_own_comment_and_folded_note_and_its_neighbours_stay()
    {
        var (text, problem) = RepoActions.WithoutSpecItem(Commented, "ripgrep");

        problem.Should().BeNull();
        text.Should().Be("""
            # My machine
            items:
              # Shell
              - id: ripgrep-all
                kind: package
                backend: brew
                note: "rga"

              - id: Ripgrep
                kind: manual
              # last
              - id: zed
                kind: wish
                os: [macos]

            """);
        Ids(text!).Should().Equal("ripgrep-all", "Ripgrep", "zed");

        // Ripgrep comes after ripgrep, so matching ids regardless of case would take ripgrep out instead.
        Ids(RepoActions.WithoutSpecItem(Commented, "Ripgrep").Text!).Should().Equal("ripgrep-all", "ripgrep", "zed");
    }

    [TestMethod]
    public void The_last_item_goes_and_the_comment_before_it_stays()
    {
        var (text, _) = RepoActions.WithoutSpecItem(Commented, "zed");

        text.Should().Be(Commented[..Commented.IndexOf("  - id: zed", StringComparison.Ordinal)]);
        Ids(text!).Should().Equal("ripgrep-all", "ripgrep", "Ripgrep");
    }

    [TestMethod]
    [DataRow("items:\n  - id: a\n    kind: manual\n", "items: []\n")]
    [DataRow("items: # mine\n  - id: a\n    kind: wish\n", "items: [] # mine\n")]
    [DataRow("items:\r\n  - id: a\r\n    kind: wish\r\n", "items: []\r\n")]
    public void The_last_remaining_item_leaves_an_empty_list(string yaml, string expected)
    {
        var (text, problem) = RepoActions.WithoutSpecItem(yaml, "a");

        problem.Should().BeNull();
        text.Should().Be(expected);
        SpecLoader.Parse(text!).Spec!.Items.Should().BeEmpty();
    }

    [TestMethod]
    public void Items_written_at_the_keys_own_indent_work_too() =>
        RepoActions.WithoutSpecItem("items:\n- id: a\n  kind: manual\n- id: b\n  kind: wish\n", "a")
            .Should().Be(("items:\n- id: b\n  kind: wish\n", (string?)null));

    [TestMethod]
    [DataRow("items: [{id: a, kind: manual}, {id: b, kind: wish}]\n", "a", "Couldn't find where a starts in hermitcrab.yaml; edit it by hand.")]
    [DataRow("items:\n  - id: a\n    kind: manual\n", "A", "Couldn't find A in hermitcrab.yaml; edit it by hand.")]
    [DataRow("items:\n  - id: a\n    kind: nonsense\n  - id: b\n    kind: wish\n", "b", "hermitcrab.yaml has errors, so b can't be taken out of it safely; edit it by hand.")]
    public void What_cant_be_found_or_isnt_a_block_item_is_refused(string yaml, string id, string problem) =>
        RepoActions.WithoutSpecItem(yaml, id).Should().Be(((string?)null, problem));

    /// <summary>Two fnm toolchains left with no default is an error the loader raises, so the removal is refused.</summary>
    [TestMethod]
    public async Task A_removal_that_would_leave_the_spec_broken_is_refused_and_nothing_is_written()
    {
        const string yaml = "items:\n  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n    default: true\n"
            + "  - id: node-22\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n"
            + "  - id: node-20\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"20\"\n";
        var transport = Repo(yaml).WithFile("/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl", "x");
        var before = transport.Files;

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "node"));

        result.Problem.Should().StartWith("Taking node out would leave hermitcrab.yaml with an error (Toolchains `node-22` and `node-20`").And.EndWith("; edit it by hand.");
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task A_package_in_the_brewfile_and_the_spec_loses_both_and_nothing_else()
    {
        var transport = Repo(Commented).WithFile(Brewfile, "brew \"ripgrep-all\"\nbrew \"ripgrep\"\nbrew \"git\"\n");
        var item = InSpec(Commented, "ripgrep", new NativeEntry("ripgrep") { Subtype = "brew" });

        var result = await Build(transport).RemoveAsync(item);

        result.Summary.Should().Be($"Removed ripgrep from the Brewfile and hermitcrab.yaml. {Kept}");
        transport.Files[Brewfile].Should().Be("brew \"ripgrep-all\"\nbrew \"git\"\n");
        transport.Files[Spec].Should().Be(RepoActions.WithoutSpecItem(Commented, "ripgrep").Text);
        transport.Files.Keys.Should().BeEquivalentTo(Spec, Brewfile);
    }

    /// <summary>hermitcrab.yaml is written after the Brewfile: when that write fails, the Brewfile is put back, so the
    /// item isn't left half removed and a second try still finds it.</summary>
    [TestMethod]
    public async Task A_write_that_fails_part_way_puts_every_file_back()
    {
        const string brewfile = "brew \"ripgrep-all\"\nbrew \"ripgrep\"\nbrew \"git\"\n";
        var transport = Repo(Commented).WithFile(Brewfile, brewfile);
        transport.FailWrite = path => path == Spec;
        var item = InSpec(Commented, "ripgrep", new NativeEntry("ripgrep") { Subtype = "brew" });

        var result = await Build(transport).RemoveAsync(item);

        result.Problem.Should().Be("Couldn't take ripgrep out (Can't write /repo/hermitcrab.yaml.), so every file is as it was.");
        transport.Files[Brewfile].Should().Be(brewfile);
        transport.Files[Spec].Should().Be(Commented);

        transport.FailWrite = null;
        (await Build(transport).RemoveAsync(item)).Problem.Should().BeNull("a second try finds everything where it was");
    }

    [TestMethod]
    public async Task A_package_only_the_spec_names_loses_just_its_entry()
    {
        var transport = Repo(Commented).WithFile(Brewfile, "brew \"git\"\n");

        var result = await Build(transport).RemoveAsync(InSpec(Commented, "ripgrep-all"));

        result.Summary.Should().Be($"Removed ripgrep-all from hermitcrab.yaml. {Kept}");
        Ids(transport.Files[Spec]).Should().Equal("ripgrep", "Ripgrep", "zed");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
    }

    /// <summary>Every file is worked out before any is written: the Brewfile line can't go, so the spec stays too.</summary>
    [TestMethod]
    public async Task One_file_that_cant_be_edited_means_none_is()
    {
        const string yaml = "items:\n  - id: postgresql\n    kind: package\n    backend: brew\n    note: db\n";
        const string brewfile = "brew \"git\"\nbrew \"postgresql\",\n  restart_service: true\n";
        var transport = Repo(yaml).WithFile(Brewfile, brewfile);

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "postgresql", new NativeEntry("postgresql")));

        result.Problem.Should().Be("postgresql goes on past its line in the Brewfile; take it out by hand.");
        transport.Files[Brewfile].Should().Be(brewfile);
        transport.Files[Spec].Should().Be(yaml);
    }

    [TestMethod]
    public async Task An_encrypted_mise_config_is_refused_and_nothing_is_written()
    {
        const string yaml = "items:\n  - id: go\n    kind: package\n    backend: mise\n    note: Go\n";
        var transport = Repo(yaml, "/repo/dot_config/mise/encrypted_config.toml.age").WithFile("/repo/dot_config/mise/encrypted_config.toml.age", "age…");

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "go", new NativeEntry("go")));

        result.Problem.Should().Be("mise's config is encrypted in the spec repo; take go out with chezmoi edit ~/.config/mise/config.toml.");
        transport.Files[Spec].Should().Be(yaml);
    }

    [TestMethod]
    public async Task An_entry_the_file_doesnt_have_is_refused_rather_than_said_to_be_gone()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"ripgrep-all\"\n");

        var result = await Build(transport).RemoveAsync(Listed("ripgrep", PackageBackend.Brew));

        result.Problem.Should().Be("Couldn't find ripgrep in the Brewfile; edit it by hand.");
        transport.Files[Brewfile].Should().Be("brew \"ripgrep-all\"\n");
    }

    // ---- Settings, manual steps, wishes ----

    [TestMethod]
    [DataRow("signin", "Removed signin from hermitcrab.yaml.")]
    [DataRow("cursor", "Removed cursor from hermitcrab.yaml.")]
    [DataRow("dock", "Removed dock from hermitcrab.yaml. Its script .chezmoiscripts/run_onchange_dock.sh.tmpl stays in the repo.")]
    public async Task A_setting_manual_step_or_wish_loses_just_its_entry(string id, string summary)
    {
        const string yaml = "items:\n  - id: signin\n    kind: manual\n    note: Sign in\n  - id: cursor\n    kind: wish\n"
            + "  - id: dock\n    kind: setting\n    os: macos\n    check: \"true\"\n    apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"\n";
        var transport = Repo(yaml).WithFile("/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl", "defaults write x y\n");

        var result = await Build(transport).RemoveAsync(InSpec(yaml, id));

        result.Summary.Should().Be(summary);
        Ids(transport.Files[Spec]).Should().Equal(new[] { "signin", "cursor", "dock" }.Where(i => i != id));
        transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should().Be("defaults write x y\n");
        transport.Calls.Should().BeEmpty();
    }

    // ---- Dotfiles ----

    [TestMethod]
    public async Task A_dotfile_is_forgotten_by_chezmoi_and_its_note_goes_and_nothing_else_is_written()
    {
        const string yaml = "items:\n  - id: zshrc\n    kind: dotfile\n    path: ~/.zshrc\n    note: Prompt\n  - id: signin\n    kind: manual\n";
        var transport = Repo(yaml).Expect(c => c.Arguments.Contains("forget"), Results.Ok());
        var before = transport.Files;

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "zshrc", new NativeEntry(".zshrc")));

        result.Summary.Should().Be("Stopped managing ~/.zshrc with chezmoi and removed it from hermitcrab.yaml. The file stays on this machine as it is.");
        var call = transport.Calls.Single();
        call.Executable.Should().Be("chezmoi");
        call.Arguments.Should().Equal("--source", "/repo", "--no-tty", "forget", "--force", "--", "/Users/t/.zshrc");
        transport.Files[Spec].Should().Be("items:\n  - id: signin\n    kind: manual\n");
        transport.Files.Keys.Should().BeEquivalentTo(before.Keys);
    }

    [TestMethod]
    public async Task A_dotfile_only_chezmoi_has_is_just_forgotten_and_a_failure_changes_nothing()
    {
        var item = new CatalogItem(new SpecItem(".config/ghostty/config", ItemKind.Dotfile) { Path = "~/.config/ghostty/config" }, new NativeEntry(".config/ghostty/config"));
        var ok = Repo().Expect(c => c.Arguments.Contains("forget"), Results.Ok());

        (await Build(ok).RemoveAsync(item)).Summary.Should().Be("Stopped managing ~/.config/ghostty/config with chezmoi. The file stays on this machine as it is.");
        ok.Calls.Single().Arguments.Should().EndWith("/Users/t/.config/ghostty/config");
        ok.Files[Spec].Should().Be("items: []\n");

        const string yaml = "items:\n  - id: zshrc\n    kind: dotfile\n    path: ~/.zshrc\n";
        var failing = Repo(yaml).Expect(c => c.Arguments.Contains("forget"), Results.Fail("chezmoi: ~/.zshrc: not managed"));
        (await Build(failing).RemoveAsync(InSpec(yaml, "zshrc", new NativeEntry(".zshrc")))).Problem.Should().Be("chezmoi: ~/.zshrc: not managed");
        failing.Files[Spec].Should().Be(yaml);
    }

    // ---- Toolchains ----

    private const string FnmSh = "/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl";
    private const string FnmPs1 = "/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.ps1.tmpl";
    private const string DotnetPkg = "/repo/.chezmoiscripts/run_onchange_after_install-dotnet-pkg.sh.tmpl";

    private const string Toolchains = "items:\n  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n    default: true\n"
        + "  - id: node-22\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n"
        + "  - id: dotnet\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n    os: macos\n";

    private static FakeTransport ToolchainRepo(string yaml) => Repo(yaml)
        .WithFile(Brewfile, "brew \"git\"\nbrew \"fnm\"\n")
        .WithFile(FnmSh, "sh").WithFile(FnmPs1, "ps1").WithFile(DotnetPkg, "pkg");

    [TestMethod]
    public async Task A_toolchain_whose_script_another_still_uses_leaves_the_script_and_fnm()
    {
        var transport = ToolchainRepo(Toolchains);

        var result = await Build(transport).RemoveAsync(InSpec(Toolchains, "node-22"));

        result.Summary.Should().Be($"Removed node-22 from hermitcrab.yaml. {Kept} The chezmoi script that installs it stays, for node.");
        Ids(transport.Files[Spec]).Should().Equal("node", "dotnet");
        transport.Files.Keys.Should().Contain([FnmSh, FnmPs1, DotnetPkg]);
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"fnm\"\n");
    }

    /// <summary>fnm in the Brewfile is what installs the Node toolchains: taking it out would leave a new machine unable
    /// to install them, so it's refused, naming them, and nothing is written.</summary>
    [TestMethod]
    public async Task A_package_a_remaining_toolchain_installs_with_is_refused_naming_it()
    {
        var transport = ToolchainRepo(Toolchains);
        var spec = SpecLoader.Parse(Toolchains).Spec!.Items.Select(i => new CatalogItem(i, null) { InSpec = true }).ToArray();
        var fnm = new CatalogItem(new SpecItem("fnm", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("fnm") { Subtype = "brew" });
        var before = transport.Files.ToDictionary();

        var actions = Build(transport, TargetOs.MacOS, [.. spec, fnm]);
        var removed = await actions.RemoveAsync(fnm);
        var leftOut = await actions.LeaveOutAsync([fnm]);

        removed.Problem.Should().Be("node and node-22 are installed with fnm, so it stays: without it a new machine couldn't install them. Remove node and node-22 first.");
        leftOut.Problem.Should().Be(removed.Problem, "x (leave out) is refused the same way");
        transport.Files.Should().Equal(before, "nothing was written");

        var git = new CatalogItem(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("git") { Subtype = "brew" });
        (await Build(transport, TargetOs.MacOS, [.. spec, git]).RemoveAsync(git)).Problem.Should().BeNull("git installs no toolchain");
    }

    [TestMethod]
    public async Task The_last_toolchain_a_script_serves_takes_its_scripts_and_no_other_out()
    {
        var yaml = RepoActions.WithoutSpecItem(Toolchains, "node-22").Text!;
        var transport = ToolchainRepo(yaml);

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "node"));

        result.Summary.Should().Be($"Removed node from hermitcrab.yaml. Also took out the chezmoi scripts that installed it. {Kept} fnm itself stays in the package file, in case anything else uses it.");
        transport.Files.Keys.Should().NotContain(k => k == FnmSh || k == FnmPs1);
        transport.Files[DotnetPkg].Should().Be("pkg");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"fnm\"\n", "fnm in the Brewfile may serve something else");
        Ids(transport.Files[Spec]).Should().Equal("dotnet");
    }

    [TestMethod]
    public async Task A_mise_toolchain_loses_its_tools_entry_and_mises_scripts_go_only_with_the_last_tool()
    {
        const string source = "/repo/dot_config/mise/config.toml";
        const string yaml = "items:\n  - id: python\n    kind: toolchain\n    runtime: python\n    via: mise\n    version: \"3.14\"\n";
        var scripts = new[] { $"/repo/{RepoSetup.MiseScriptName}.sh.tmpl", $"/repo/{RepoSetup.MiseScriptName}.ps1.tmpl" };
        FakeTransport Mise(string config) => Repo(yaml, source).WithFile(source, config).WithFile(scripts[0], "sh").WithFile(scripts[1], "ps1");

        var shared = Mise("[tools]\npython = \"3.14\"\nripgrep = \"latest\"\n");
        var kept = await Build(shared).RemoveAsync(InSpec(yaml, "python", new NativeEntry("python")));

        kept.Problem.Should().BeNull();
        shared.Files[source].Should().Be("[tools]\nripgrep = \"latest\"\n");
        shared.Files.Keys.Should().Contain(scripts);
        kept.Summary.Should().StartWith($"Removed python from mise's config and hermitcrab.yaml. {Kept}");

        var last = Mise("[tools]\npython = \"3.14\"\n");
        (await Build(last).RemoveAsync(InSpec(yaml, "python", new NativeEntry("python")))).Summary.Should().Contain("Also took out the chezmoi scripts that installed it.");
        last.Files[source].Should().Be("[tools]\n");
        last.Files.Keys.Should().NotContain(k => scripts.Contains(k));
        last.Files[Spec].Should().Be("items: []\n");
    }

    /// <summary>On a Mac the catalog doesn't give an official Windows toolchain its WinGet resource, but the shared WinGet
    /// configuration has it, put there when it was added on Windows.</summary>
    [TestMethod]
    public async Task An_official_windows_toolchain_loses_its_winget_resource_even_from_a_mac()
    {
        const string yaml = "items:\n  - id: dotnet\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n    os: windows\n";
        var transport = Repo(yaml).WithFile(Winget, RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("Microsoft.DotNet.SDK.10", "winget")]));

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "dotnet"));

        result.Summary.Should().Be($"Removed dotnet from configuration.dsc.yaml and hermitcrab.yaml. {Kept}");
        transport.Files[Winget].Should().Be(RepoSetup.WingetConfiguration([("Git.Git", "winget")]));
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task An_official_windows_toolchain_only_a_profiles_winget_file_lists_loses_it_from_there()
    {
        const string yaml = "items:\n  - id: dotnet\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n    os: windows\n    profiles: [work]\n";
        const string work = "/repo/configuration.work.dsc.yaml";
        var shared = RepoSetup.WingetConfiguration([("Git.Git", "winget")]);
        var transport = Repo(yaml).WithFile(Winget, shared)
            .WithFile(work, RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("Microsoft.DotNet.SDK.10", "winget")]));

        var result = await Build(transport).RemoveAsync(InSpec(yaml, "dotnet"));

        result.Problem.Should().BeNull();
        transport.Files[work].Should().Be(RepoSetup.WingetConfiguration([("Git.Git", "winget")]));
        transport.Files[Winget].Should().Be(shared, "the shared file never listed it");
    }

    [TestMethod]
    public async Task Something_the_repo_doesnt_have_is_refused()
    {
        var transport = Repo();
        var stray = new CatalogItem(new SpecItem("x", ItemKind.Wish), null);

        (await Build(transport).RemoveAsync(stray)).Problem.Should().Be("x isn't in the spec repo.");
        transport.Files[Spec].Should().Be("items: []\n");
    }
}
