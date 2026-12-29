using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Status;

/// <summary>
/// "Not in setup": what the package managers say is installed (recorded <c>brew info --installed</c>, <c>winget export</c>
/// and <c>mise ls --global</c> output), against what a repo lists. One test for each thing that keeps a package off the
/// list.
/// </summary>
[TestClass]
public sealed class NotInSetupTests
{
    private static readonly IReadOnlySet<string> NoneLeftOut = new HashSet<string>();

    private static InstalledScanResult Mac() => new(
    [
        new InstalledToolScan(InstalledScan.Homebrew, InstalledScan.ParseBrewInfo(Fixture.Read("brew/info-installed.json"))!),
        new InstalledToolScan(InstalledScan.Mise, MiseFixture()),
    ]);

    private static InstalledScanResult Windows(int? notReinstallable = null) => new(
    [
        new InstalledToolScan(InstalledScan.WinGet, InstalledScan.ParseWingetExport(Fixture.Read("winget/export.json"))!),
        new InstalledToolScan(InstalledScan.Mise, MiseFixture()),
    ])
    { NotReinstallable = notReinstallable };

    private static IReadOnlyList<InstalledPackage> MiseFixture() =>
        [.. MiseList.Parse(Results.Ok(Fixture.Read("mise/recorded-ls-global.json"))).Tools.Keys.Order()
            .Select(t => new InstalledPackage(new PackageRef(PackageSourceKind.Mise, t)))];

    /// <summary>A repo with these files, for a machine on <paramref name="profile"/> when the repo has profiles.</summary>
    private static async Task<Workspace> Repo(Dictionary<string, string> files, string? mise = null, string? profile = null)
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo\n"))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(mise is null ? ".zshrc\n" : ".zshrc\n.config/mise/config.toml\n"))
            .Expect(c => c.Arguments.Contains("cat"), Results.Ok(mise ?? ""))
            .Expect(c => c.Arguments.Contains("data"), Results.Ok(profile is null ? "{}" : $$"""{"profile":"{{profile}}"}"""));
        foreach (var (path, text) in files)
        {
            transport.WithFile($"/repo/{path}", text);
        }

        if (profile is not null)
        {
            transport.WithFile("/repo/.chezmoi.toml.tmpl", Profiles.Template(["home", "work"]));
        }

        var load = await Workspace.LoadAsync(transport, "/repo");
        load.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        return load.Workspace!;
    }

    private static NotInSetupResult Compare(Workspace repo, InstalledScanResult scan, TargetOs os = TargetOs.MacOS, IReadOnlySet<string>? leftOut = null) =>
        NotInSetup.Compare(scan, repo.AllItems, os, repo.Profile, leftOut ?? NoneLeftOut);

    private static IEnumerable<string> Ids(IEnumerable<UnlistedPackage> packages) => packages.Select(p => p.Id);

    // --- What the package managers said ---

    [TestMethod]
    public void Homebrew_lists_formulae_installed_on_request_and_every_cask_not_dependencies()
    {
        var packages = InstalledScan.ParseBrewInfo(Fixture.Read("brew/info-installed.json"))!;

        packages.Select(p => (p.Ref.Kind, p.Id)).Should().Equal(
            (PackageSourceKind.BrewFormula, "asciiquarium"),
            (PackageSourceKind.BrewFormula, "depot/tap/depot"),
            (PackageSourceKind.BrewFormula, "gh"),
            (PackageSourceKind.BrewCask, "antigravity-cli"),
            (PackageSourceKind.BrewCask, "claude-code"),
            (PackageSourceKind.BrewCask, "rigsmith/tap/clauderig-ui"));
        var depot = packages.Single(p => p.Id == "depot/tap/depot");
        depot.Version.Should().Be("2.102.4");
        depot.Homepage.Should().Be("https://depot.dev");
        depot.OtherIds.Should().Equal("depot");
        var claude = packages.Single(p => p.Id == "claude-code");
        (claude.Version, claude.Name, claude.Homepage).Should().Be(("2.1.308", "Claude Code", "https://claude.com/product/claude-code"));
        packages.Single(p => p.Id == "rigsmith/tap/clauderig-ui").OtherIds.Should().Contain("clauderig-ui");
    }

    [TestMethod]
    public void Package_names_and_versions_are_untrusted_text_and_come_back_printable()
    {
        const string json = """
            {"formulae":[{"name":"evil\u001b[31m","full_name":"evil\u001b[31m","homepage":"javascript:alert(1)","installed":[{"version":"1.0\u0007","installed_on_request":true}]}],"casks":[]}
            """;

        var evil = InstalledScan.ParseBrewInfo(json)!.Single();

        (evil.Id + evil.Version).Should().NotContainAny(["\u001b", "\u0007"], "the printable helper replaces control characters");
        evil.Version.Should().StartWith("1.0");
        evil.Homepage.Should().BeNull("only a web address is a homepage");
        InstalledScan.ParseBrewInfo("not json").Should().BeNull();
    }

    [TestMethod]
    public void Winget_export_gives_each_package_its_source_and_version_and_says_how_many_it_cant_install_again()
    {
        var packages = InstalledScan.ParseWingetExport(Fixture.Read("winget/export.json"))!;

        packages.Should().Contain(p => p.Id == "Tailscale.Tailscale" && p.Version == "1.104.1" && p.Ref.Channel == "winget");
        InstalledScan.CountNotReinstallable("""
            Installed package is not available from any source: Contoso Widget
            Installed package is not available from any source: Old VPN Client
            Installed version of package is not available from any source: Microsoft.Edge 159.0.4316.62
            Some other line
            """).Should().Be(2, "with --include-versions winget also prints this for a package it still exports");
        InstalledScan.CountNotReinstallable("").Should().Be(0);
    }

    [TestMethod]
    public async Task The_scan_asks_homebrew_and_mise_without_updating_anything_and_a_tool_that_fails_is_a_line_beside_the_rest()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Take(2).SequenceEqual(["info", "--json=v2"]), Results.Ok(Fixture.Read("brew/info-installed.json")))
            .Expect(c => c.Arguments.Take(2).SequenceEqual(["ls", "--global"]), Results.Fail("mise ERROR config.toml: unknown field"));
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));

        var scan = await InstalledScan.ScanAsync(context);

        scan.Tools.Select(t => (t.Tool, t.Packages.Count)).Should().Equal((InstalledScan.Homebrew, 6), (InstalledScan.Mise, 0));
        scan.Tools[1].Problem.Should().StartWith("mise couldn't list its tools: ");
        var brew = transport.Calls.First(c => c.Arguments.Contains("info"));
        brew.Arguments.Should().Equal("info", "--json=v2", "--installed");
        brew.Environment!["HOMEBREW_NO_AUTO_UPDATE"].Should().Be("1");
        brew.RemovedEnvironment.Should().BeEquivalentTo(["TMUX", "HOMEBREW_TMUX"], "a listing works inside tmux too");
        transport.Calls.Should().NotContain(c => c.Executable == "winget", "WinGet is only asked on Windows");
    }

    [TestMethod]
    public void Homebrews_reason_is_its_last_error_line_but_never_the_one_that_only_says_a_brew_it_ran_failed()
    {
        static string Line(string stderr) => InstalledScan.BrewErrorLine(Results.Fail(stderr));
        const string Wrapper = "Error: Failure while executing; `/opt/homebrew/bin/brew services list --json` exited with 1. Here's the output:";

        Line("==> Downloading\nWarning: stale\nError: No such keg\n").Should().Be("No such keg");
        Line($"Error: Invalid usage: `brew services` cannot run under tmux!\n{Wrapper}\n").Should().Be("Invalid usage: `brew services` cannot run under tmux!",
            "the reason printed before, when only the other brew's stdout was kept");
        Line($"{Wrapper}\nError: Invalid usage: `brew services` cannot run under tmux!\n").Should().Be("Invalid usage: `brew services` cannot run under tmux!",
            "the reason inside the output, when it was kept");
        Line($"{Wrapper}\n").Should().Be(Wrapper["Error: ".Length..], "with nothing else, that's still the line to show");
        Line("killed\n").Should().Be("killed");
    }

    [TestMethod]
    public async Task On_windows_winget_export_includes_versions_and_counts_what_it_cant_install_again()
    {
        var transport = new FakeTransport
        {
            Target = new TargetInfo(TargetOs.Windows, "Windows 11", "x64", "test-pc", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake.")
            {
                TempDirectory = @"C:\Temp",
            },
        };
        transport.Expect(c => c.Executable == "winget", c =>
            {
                transport.WithFile(c.Arguments[2], Fixture.Read("winget/export.json"));
                return Results.Fail("Installed package is not available from any source: Contoso Widget\n");
            })
            .Expect(c => c.Arguments.Contains("ls"), Results.NotStarted());
        var context = new CheckContext(transport, transport.Target, @"C:\repo", new FleetState("t"));

        var scan = await InstalledScan.ScanAsync(context);

        scan.Tools.Select(t => t.Tool).Should().Equal(InstalledScan.WinGet);
        scan.NotReinstallable.Should().Be(1);
        transport.Calls.Single(c => c.Executable == "winget").Arguments.Should().Contain("--include-versions");
        transport.Files.Should().BeEmpty("the export's file is deleted");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("info"), "Homebrew isn't asked on Windows");
    }

    // --- What keeps a package off the list ---

    [TestMethod]
    public async Task What_nothing_in_the_repo_has_is_listed_with_the_tool_that_installed_it()
    {
        var repo = await Repo(new() { ["Brewfile"] = "" });

        var result = Compare(repo, Mac());

        Ids(result.Unlisted).Should().Equal("antigravity-cli", "asciiquarium", "claude-code", "depot/tap/depot", "dotnet", "gh", "node",
            "python", "rigsmith/tap/clauderig-ui", "shfmt");
        result.Unlisted.Single(p => p.Id == "gh").Tool.Should().Be(InstalledScan.Homebrew);
        result.Unlisted.Single(p => p.Id == "shfmt").Tool.Should().Be(InstalledScan.Mise);
        result.Problems.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_package_the_repo_lists_is_left_off_by_any_of_its_names_as_the_add_search_matches_them()
    {
        var repo = await Repo(new()
        {
            // gh as itself, the tap's formula by its short name, a cask by its token; shfmt in mise's config.
            ["Brewfile"] = "brew \"gh\"\nbrew \"depot\"\ncask \"claude-code\"\n",
        }, mise: "[tools]\nshfmt = \"latest\"\n");

        var result = Compare(repo, Mac());

        Ids(result.Unlisted).Should().NotContain(["gh", "depot/tap/depot", "claude-code", "shfmt"]);
        Ids(result.Unlisted).Should().Contain("asciiquarium");
    }

    [TestMethod]
    public async Task A_name_listed_as_another_kind_is_not_the_same_package()
    {
        var repo = await Repo(new() { ["Brewfile"] = "cask \"gh\"\n" });

        Ids(Compare(repo, Mac()).Unlisted).Should().Contain("gh", "the Brewfile has a cask called gh, not the formula");
    }

    [TestMethod]
    public async Task Either_half_of_a_linked_pair_is_in_the_setup()
    {
        var repo = await Repo(new() { ["Brewfile"] = "brew \"awscli\" # winget: Amazon.AWSCLI\n" });
        var scan = new InstalledScanResult(
        [
            new InstalledToolScan(InstalledScan.WinGet,
                [new InstalledPackage(new PackageRef(PackageSourceKind.Winget, "Amazon.AWSCLI")), new InstalledPackage(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"))]),
        ]);

        Ids(Compare(repo, scan, TargetOs.Windows).Unlisted).Should().Equal("Tailscale.Tailscale");
    }

    [TestMethod]
    public async Task A_winget_package_in_the_configuration_is_in_the_setup_and_windows_own_parts_are_never_listed()
    {
        var repo = await Repo(new() { ["configuration.dsc.yaml"] = Fixture.Read("winget/configuration.dsc.yaml") });

        var result = Compare(repo, Windows());

        Ids(result.Unlisted).Should().NotContain(["Git.Git", "Microsoft.PowerShell"]);
        Ids(result.Unlisted).Should().NotContain(["Microsoft.VCLibs.14", "Microsoft.UI.Xaml.2.8", "Microsoft.AppInstaller", "Microsoft.WindowsAppRuntime.2"],
            "a draft leaves the parts of Windows out too");
        Ids(result.Unlisted).Should().Contain(["Tailscale.Tailscale", "GitHub.cli", "Microsoft.WindowsTerminal"]);
    }

    [TestMethod]
    public async Task What_a_toolchain_brings_is_in_the_setup_its_installer_its_mise_tool_and_homebrews_copies_of_its_runtime()
    {
        var scan = new InstalledScanResult(
        [
            new InstalledToolScan(InstalledScan.Homebrew,
            [
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "fnm")),
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "node@22")),
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "mise")),
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep")),
            ]),
            new InstalledToolScan(InstalledScan.Mise, MiseFixture()),
        ]);
        var repo = await Repo(new()
        {
            ["hermitcrab.yaml"] = """
                items:
                  - id: node
                    kind: toolchain
                    runtime: node
                    via: fnm
                    version: "22"
                  - id: python
                    kind: toolchain
                    runtime: python
                    via: mise
                    version: "3.12"
                """,
        }, mise: "[tools]\npython = \"3.12\"\n");

        var result = Compare(repo, scan);

        Ids(result.Unlisted).Should().Equal("dotnet", "node", "ripgrep", "shfmt");
        // node is mise's here, and the node toolchain goes through fnm, so mise's node is another copy nothing lists.
    }

    [TestMethod]
    public async Task On_windows_a_toolchains_winget_package_and_mises_own_are_in_the_setup()
    {
        var scan = new InstalledScanResult(
        [
            new InstalledToolScan(InstalledScan.WinGet,
            [
                new InstalledPackage(new PackageRef(PackageSourceKind.Winget, "Rustlang.Rustup")),
                new InstalledPackage(new PackageRef(PackageSourceKind.Winget, "jdx.mise")),
                new InstalledPackage(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale")),
            ]),
        ]);
        var repo = await Repo(new()
        {
            ["hermitcrab.yaml"] = "items:\n  - id: rust\n    kind: toolchain\n    runtime: rust\n    via: official\n    version: stable\n",
        }, mise: "[tools]\nshfmt = \"latest\"\n");

        Ids(Compare(repo, scan, TargetOs.Windows).Unlisted).Should().Equal("Tailscale.Tailscale");
        var noMise = await Repo(new() { ["hermitcrab.yaml"] = "items: []\n" });
        Ids(Compare(noMise, scan, TargetOs.Windows).Unlisted).Should().Contain("jdx.mise", "with no mise tools, mise's package is like any other");
    }

    [TestMethod]
    public async Task HermitCrabs_prerequisites_are_listed_like_any_package_but_hermitcrab_itself_never_is()
    {
        var scan = new InstalledScanResult(
        [
            new InstalledToolScan(InstalledScan.Homebrew,
            [
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "chezmoi")),
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "git")),
                new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "acme/tap/hermitcrab")),
            ]),
        ]);
        var repo = await Repo(new() { ["Brewfile"] = "" });

        Ids(Compare(repo, scan).Unlisted).Should().Equal("chezmoi", "git");
    }

    [TestMethod]
    public async Task What_the_repo_has_only_for_another_profile_says_so_rather_than_being_listed()
    {
        var repo = await Repo(new()
        {
            ["hermitcrab.yaml"] = "items: []\n",
            ["Brewfile"] = "",
            ["Brewfile.work"] = "cask \"claude-code\"\n",
            ["Brewfile.home"] = "brew \"gh\"\n",
        }, profile: "home");

        var result = Compare(repo, Mac());

        Ids(result.Unlisted).Should().NotContain(["claude-code", "gh"]);
        result.OtherProfiles.Should().ContainSingle().Which.Should().Match<OtherProfilePackage>(o =>
            o.Package.Id == "claude-code" && o.Profiles == "work" && o.File == "Brewfile.work");
    }

    [TestMethod]
    public async Task A_package_also_in_a_file_this_machine_uses_isnt_called_another_profiles()
    {
        var repo = await Repo(new()
        {
            ["hermitcrab.yaml"] = "items: []\n",
            ["Brewfile"] = "cask \"claude-code\"\n",
            ["Brewfile.work"] = "cask \"claude-code\"\n",
            ["Brewfile.home"] = "",
        }, profile: "home");

        var result = Compare(repo, Mac());

        Ids(result.Unlisted).Should().NotContain("claude-code");
        result.OtherProfiles.Should().BeEmpty("the base Brewfile has it for every profile, and the catalog joins both lines into one item");
    }

    [TestMethod]
    public async Task What_a_person_left_out_here_is_apart_and_a_tool_that_failed_is_a_problem_beside_the_others()
    {
        var repo = await Repo(new() { ["Brewfile"] = "" });
        var scan = Mac() with
        {
            Tools = [.. Mac().Tools.Take(1), new InstalledToolScan(InstalledScan.Mise, [], "mise couldn't list its tools: it timed out.")],
        };

        var result = Compare(repo, scan, leftOut: new HashSet<string> { "cask:claude-code", "formula:gh" });

        Ids(result.LeftOut).Should().Equal("claude-code", "gh");
        Ids(result.Unlisted).Should().NotContain(["claude-code", "gh"]).And.Contain("asciiquarium");
        result.Problems.Should().Equal("mise couldn't list its tools: it timed out.");
    }

    [TestMethod]
    public void The_fleet_key_names_the_kind_so_a_formula_and_a_cask_of_one_name_are_apart()
    {
        NotInSetup.KeyOf(new PackageRef(PackageSourceKind.BrewFormula, "gh")).Should().Be("formula:gh");
        NotInSetup.KeyOf(new PackageRef(PackageSourceKind.BrewCask, "gh")).Should().Be("cask:gh");
        NotInSetup.KeyOf(new PackageRef(PackageSourceKind.Winget, "9NBLGGH4NNS1") { Channel = "msstore" }).Should().Be("winget:9NBLGGH4NNS1");
        NotInSetup.KeyOf(new PackageRef(PackageSourceKind.Mise, "node")).Should().Be("mise:node");
    }

    [TestMethod]
    public void Uninstalling_one_says_nothing_will_install_it_again_rather_than_that_the_spec_would()
    {
        var gh = new UnlistedPackage(new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "gh")) { Version = "2.103.3" }, InstalledScan.Homebrew);

        var plan = NotInSetup.UninstallPlan(gh, TargetOs.MacOS)!;

        plan.InSpec.Should().BeFalse();
        plan.Notes[0].Should().Be("It isn't in the setup, so nothing installs it again.");
        plan.Notes.Should().NotContain(n => n.Contains("spec", StringComparison.Ordinal));
        plan.What.Should().Contain("gh");
    }
}
