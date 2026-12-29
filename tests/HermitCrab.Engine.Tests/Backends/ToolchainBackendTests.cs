using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class ToolchainBackendTests
{
    private static CatalogItem Toolchain(string runtime, ToolchainInstaller via, string version, NativeEntry? native = null, string? installer = null) =>
        Item(new SpecItem(runtime, ItemKind.Toolchain)
        {
            Runtime = runtime,
            Via = via,
            Version = version,
            Installer = installer,
            Default = via == ToolchainInstaller.Fnm,
            Backend = via == ToolchainInstaller.Mise ? PackageBackend.Mise : null,
        }, native);

    private static bool Runs(CommandRequest c, string executable, params string[] arguments) =>
        c.Executable == executable && c.Arguments.SequenceEqual(arguments);

    private static bool IsPathLookup(CommandRequest c, string command) => c.Executable == "/bin/sh" && c.Arguments[^1] == command;

    /// <summary>The Mac the fixtures were recorded on (tests/…/Fixtures/toolchains): fnm's Node 24 and Homebrew's 26,
    /// Homebrew's .NET and Microsoft's .pkg, Homebrew's Pythons, rustup's Rust; no mise, nothing per user in ~/.dotnet.</summary>
    private static FakeTransport RecordedMac(
        CliResult? mise = null, string? rustcOnPath = null, CliResult? dotnetPerUser = null, string? dotnetOnPath = null, string? receipts = null) => new FakeTransport()
        .Expect(c => c.Arguments is ["list", "--formula", "--versions"], Results.Ok(Fixture.Read("toolchains/brew-list-formula-versions.txt")))
        .Expect(c => c.Arguments is ["list", "--cask", "--versions"], Results.Ok(""))
        .Expect(c => c.Arguments is ["ls", "--installed", "--json"], mise ?? Results.NotStarted())
        .Expect(c => c.Arguments is ["list"], Results.Ok(Fixture.Read("fnm/list.txt")))
        .Expect(c => Runs(c, "/Users/tester/.dotnet/dotnet", "--list-sdks"), dotnetPerUser ?? Results.NotStarted())
        .Expect(c => Runs(c, "/usr/local/share/dotnet/dotnet", "--list-sdks"), Results.Ok(Fixture.Read("toolchains/dotnet-list-sdks-pkg.txt")))
        .Expect(c => Runs(c, "pkgutil", "--pkg-info", "org.nodejs.node.pkg"), Results.Fail(Fixture.Read("toolchains/pkgutil-no-receipt.txt")))
        .Expect(c => Runs(c, "pkgutil", "--pkgs"), Results.Ok(receipts ?? "com.apple.pkg.CLTools_Executables\ncom.microsoft.dotnet.sharedhost.component.osx.arm64\n"))
        .Expect(c => Runs(c, "/Users/tester/.cargo/bin/rustup", "toolchain", "list"), Results.Ok(Fixture.Read("toolchains/rustup-toolchain-list.txt")))
        .Expect(c => IsPathLookup(c, "node"), Results.Ok(Fixture.Read("toolchains/path-node.txt")))
        .Expect(c => IsPathLookup(c, "dotnet"), Results.Ok(dotnetOnPath ?? Fixture.Read("toolchains/path-dotnet.txt")))
        .Expect(c => IsPathLookup(c, "python3"), Results.Ok(Fixture.Read("toolchains/path-python3.txt")))
        .Expect(c => IsPathLookup(c, "rustc"), Results.Ok(rustcOnPath ?? Fixture.Read("toolchains/path-rustc.txt")));

    private static async Task<ItemResult> Check(CatalogItem item, FakeTransport transport) =>
        (await new ToolchainBackend().CheckAsync([item], Context(transport))).Should().ContainSingle().Subject;

    [TestMethod]
    public void Fnm_reads_the_recorded_list_without_its_shell_env()
    {
        var list = FnmList.Parse(Results.Ok(Fixture.Read("fnm/list.txt")));

        list.Should().BeEquivalentTo(new FnmList(["24.16.0"], "24.16.0", null));
        FnmList.Parse(Results.Ok(Fixture.Read("fnm/list-default-elsewhere.txt")))
            .Should().BeEquivalentTo(new FnmList(["22.11.0", "24.11.0"], "22.11.0", null), "system isn't a version fnm installed");
    }

    [TestMethod]
    public void Through_fnm_node_is_ok_when_fnm_has_the_version_and_it_is_the_default()
    {
        var node = Toolchain("node", ToolchainInstaller.Fnm, "24");
        var runtime = RuntimeCatalog.Find("node")!;
        ItemResult Judge(string list, string version = "24") =>
            ToolchainBackend.JudgeFnm(node with { Item = node.Item with { Version = version } }, runtime, FnmList.Parse(Results.Ok(list)));

        Judge(Fixture.Read("fnm/list.txt")).Should().Match<ItemResult>(r => r.State == ItemState.Ok && r.Summary == "Installed by fnm: v24.16.0, its default.");
        Judge(Fixture.Read("fnm/list-default-elsewhere.txt")).Should().Match<ItemResult>(r =>
            r.State == ItemState.Drifted && r.Summary == "fnm has v24.11.0, but its default is v22.11.0; a fix runs fnm default 24.");
        Judge(Fixture.Read("fnm/list.txt"), "22").Should().Match<ItemResult>(r =>
            r.State == ItemState.Missing && r.Summary == "fnm has no Node.js 22 (it has v24.16.0); a fix runs fnm install 22.");
        Judge("* system\n").Should().Match<ItemResult>(r =>
            r.State == ItemState.Missing && r.Summary == "fnm has no Node.js installed; a fix runs fnm install 24.");
        Judge("* v24.11.0\n* system\n").Should().Match<ItemResult>(r =>
            r.State == ItemState.Drifted && r.Summary == "fnm has v24.11.0, but no default version; a fix runs fnm default 24.");
        ToolchainBackend.JudgeFnm(node, runtime, FnmList.Parse(Results.NotStarted())).Should().Match<ItemResult>(r =>
            r.State == ItemState.CheckFailed && r.Summary == "fnm isn't installed here (couldn't start it).");
    }

    /// <summary>Of two toolchains through fnm, only the one marked default is judged on fnm's default.</summary>
    [TestMethod]
    public void A_toolchain_that_isnt_fnms_default_is_ok_once_fnm_has_it()
    {
        var node = Toolchain("node", ToolchainInstaller.Fnm, "24");

        ToolchainBackend.JudgeFnm(node with { Item = node.Item with { Default = false } }, RuntimeCatalog.Find("node")!,
            FnmList.Parse(Results.Ok(Fixture.Read("fnm/list-default-elsewhere.txt")))).Should().Match<ItemResult>(r =>
            r.State == ItemState.Ok && r.Summary == "Installed by fnm: v24.11.0.");
    }

    [TestMethod]
    [DataRow("v24.16.0", "24", true)]
    [DataRow("24.16.0", "24", true)]
    [DataRow("240.1.0", "24", false)]
    [DataRow("10.0.301", "10", true)]
    [DataRow("3.14.0", "3.14", true)]
    [DataRow("3.1", "3.14", false)]
    [DataRow("stable-aarch64-apple-darwin", "stable", true)]
    [DataRow("stable", "stable", true)]
    [DataRow("nightly-aarch64-apple-darwin", "stable", false)]
    public void A_version_matches_what_asks_for_it_or_anything_within_it(string version, string requested, bool matches)
    {
        ToolchainVersions.Matches(version, requested).Should().Be(matches);
    }

    [TestMethod]
    public void A_probe_that_cant_start_is_missing_one_that_hangs_is_check_failed_and_another_version_is_drifted()
    {
        var dotnet = Toolchain("dotnet", ToolchainInstaller.Official, "10", installer: "user");
        var runtime = RuntimeCatalog.Find("dotnet")!;
        var install = runtime.Installer(ToolchainInstaller.Official, TargetOs.MacOS, "user")!;
        ItemResult Judge(CliResult run) => ToolchainBackend.JudgeProbe(dotnet, runtime, install, ProbeResult.Parse(run, "~/.dotnet/dotnet", install.Probe!.Pattern));

        Judge(Results.NotStarted()).Should().Match<ItemResult>(r => r.State == ItemState.Missing && r.Summary == "Not installed: ~/.dotnet/dotnet isn't there.");
        Judge(Results.TimedOut()).Should().Match<ItemResult>(r => r.State == ItemState.CheckFailed && r.Summary == "~/.dotnet/dotnet didn't answer in time and was stopped.");
        Judge(Results.Ok("9.0.306 [/Users/tester/.dotnet/sdk]\n")).Should().Match<ItemResult>(r =>
            r.State == ItemState.Drifted && r.Summary == "Microsoft's dotnet-install script has .NET SDK 9.0.306, not 10; a fix installs 10.");
        Judge(Results.Ok(Fixture.Read("toolchains/dotnet-list-sdks-pkg.txt").Replace("/usr/local/share/dotnet", "/Users/tester/.dotnet"))).Should().Match<ItemResult>(r =>
            r.State == ItemState.Ok && r.Summary == "Installed by Microsoft's dotnet-install script: 10.0.301.");
    }

    /// <summary>The Mac the fixtures came from has .NET from Homebrew and from Microsoft's .pkg, and none per user.</summary>
    [TestMethod]
    public async Task On_the_recorded_mac_dotnet_per_user_is_missing_and_both_other_installs_are_named_with_how_to_remove_them()
    {
        var result = await Check(Toolchain("dotnet", ToolchainInstaller.Official, "10", installer: "user"), RecordedMac());

        result.State.Should().Be(ItemState.Missing);
        result.Summary.Should().Be("Not installed: /Users/tester/.dotnet/dotnet isn't there. Also installed by Homebrew and Microsoft's .pkg installer, " +
            "which HermitCrab leaves alone: the detail says how to remove them.");
        result.Toolchain!.Installer.Should().Be(ItemState.Missing);
        result.Toolchain.Others.Select(o => (o.Owner, o.What)).Should().Equal(
            ("Homebrew", "dotnet 10.0.400"),
            ("Microsoft's .pkg installer", "8.0.422 and 10.0.301"));
        result.Toolchain.Others[0].Remove.Should().StartWith("brew uninstall dotnet, and take it out of the Brewfile");
        result.Detail.Should().Contain("remove: Microsoft's dotnet-uninstall-pkgs.sh does it all");
    }

    /// <summary>The same Mac with .NET official by default, Microsoft's .pkg: that's the chosen copy now, and the per-user
    /// script's copy would be the other one; there's none, so Homebrew's is all that's left over.</summary>
    [TestMethod]
    public async Task On_the_recorded_mac_dotnet_through_the_pkg_is_installed_and_only_homebrews_is_another()
    {
        var result = await Check(Toolchain("dotnet", ToolchainInstaller.Official, "10"), RecordedMac());

        result.Toolchain!.Installer.Should().Be(ItemState.Ok);
        result.Summary.Should().StartWith("Installed by Microsoft's .pkg installer: 10.0.301.");
        result.Toolchain.Others.Select(o => (o.Owner, o.What)).Should().Equal(("Homebrew", "dotnet 10.0.400"));
        result.State.Should().Be(ItemState.Drifted);
    }

    /// <summary>Microsoft's .pkg leaves com.microsoft.dotnet.* receipts; SDKs in its place with none came some other way.</summary>
    [TestMethod]
    public async Task Dotnet_in_the_pkgs_place_with_no_pkg_receipt_is_named_as_something_else_with_no_removal_guess()
    {
        var result = await Check(Toolchain("dotnet", ToolchainInstaller.Official, "10", installer: "user"),
            RecordedMac(receipts: "com.apple.pkg.CLTools_Executables\n"));

        result.Toolchain!.Others.Should().Contain(new OtherInstall("something other than Microsoft's .pkg installer",
            "8.0.422 and 10.0.301 in /usr/local/share/dotnet",
            "No pkgutil receipt says Microsoft's .pkg installer put it there; find out what did before removing /usr/local/share/dotnet."));
        result.Toolchain.Others.Should().NotContain(o => o.Owner == "Microsoft's .pkg installer");
    }

    [TestMethod]
    public async Task On_the_recorded_mac_fnm_has_node_right_so_homebrews_node_alone_makes_it_drifted()
    {
        var result = await Check(Toolchain("node", ToolchainInstaller.Fnm, "24"), RecordedMac());

        result.State.Should().Be(ItemState.Drifted);
        result.Toolchain!.Installer.Should().Be(ItemState.Ok);
        result.Toolchain.Others.Should().ContainSingle().Which.Should().Be(new OtherInstall("Homebrew", "node 26.12.1",
            "brew uninstall node, and take it out of the Brewfile if it's listed there. brew refuses while other formulae depend on it; brew uses --installed node lists them."),
            "fnm's thirteen shells on PATH are its one Node, and Homebrew's link is the node brew already listed");
    }

    [TestMethod]
    public async Task Apples_python3_stub_on_path_isnt_an_install_but_homebrews_pythons_are()
    {
        var result = await Check(Toolchain("python", ToolchainInstaller.Official, "3.14"), RecordedMac());

        result.State.Should().Be(ItemState.Missing);
        result.Summary.Should().StartWith("Not installed: pkgutil lists none.");
        result.Toolchain!.Others.Select(o => o.What).Should().Equal("python@3.14 3.14.7", "python@3.15 3.15.0");
    }

    [TestMethod]
    public async Task Mises_copies_are_other_installs_when_fnm_owns_node()
    {
        var result = await Check(Toolchain("node", ToolchainInstaller.Fnm, "24"), RecordedMac(Results.Ok(Fixture.Read("mise/ls-installed.json"))));

        result.Toolchain!.Others.Where(o => o.Owner == "mise").Should().Equal(
            new OtherInstall("mise", "node 22.11.0", "mise uninstall node@22.11.0, and take node out of mise's config if it's listed there."),
            new OtherInstall("mise", "node 20.18.1", "mise uninstall node@20.18.1, and take node out of mise's config if it's listed there."));
    }

    /// <summary>mise's Rust is rustup's own ~/.cargo and ~/.rustup (mise's docs/lang/rust.md), so rustup isn't a second Rust.</summary>
    [TestMethod]
    public async Task Rustups_copy_isnt_another_install_when_mise_owns_rust()
    {
        var transport = RecordedMac(Results.Ok(Fixture.Read("mise/ls-installed.json")))
            .Expect(c => c.Arguments is ["ls", "--global", "--json"], Results.Ok("""{ "rust": [ { "version": "stable", "requested_version": "stable", "installed": true } ] }"""))
            .Expect(c => c.Arguments is ["outdated", "--json"], Results.Ok("{}"));

        var result = await Check(Toolchain("rust", ToolchainInstaller.Mise, "stable", new NativeEntry("rust") { Requested = ["stable"] }), transport);

        result.State.Should().Be(ItemState.Ok, "mise has it, and rustup's toolchains and rustc on PATH are where mise keeps them");
        result.Summary.Should().Be("Installed.");
        result.Toolchain!.Others.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "darwin/arm64")]
    [DataRow(TargetOs.Linux, "linux/amd64")]
    [DataRow(TargetOs.Windows, "windows/amd64")]
    public async Task Go_through_mise_reports_each_other_install_once(TargetOs os, string platform)
    {
        var windows = os == TargetOs.Windows;
        var systemGo = windows ? @"C:\Program Files\Go\bin\go.exe" : "/usr/local/go/bin/go";
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["ls", "--global", "--json"], Results.Ok(Fixture.Read("mise/ls-global.json")))
            .Expect(c => c.Arguments is ["outdated", "--json"], Results.Ok("{}"))
            .Expect(c => c.Arguments is ["ls", "--installed", "--json"], Results.Ok("{}"))
            .Expect(c => c.Arguments is ["list", "--formula", "--versions"], Results.Ok("go 1.26.4\ngo@1.25 1.25.1\ngoreleaser 2.16.0\n"))
            .Expect(c => Runs(c, systemGo, "version"), Results.Ok($"go version go1.25.3 {platform}\n"))
            .Expect(c => Runs(c, "where.exe", "go"), Results.Ok($"{systemGo}\r\n"))
            .Expect(c => IsPathLookup(c, "go"), Results.Ok($"/Users/tester/.local/share/mise/shims/go\t/opt/homebrew/bin/mise\n{systemGo}\t{systemGo}\n"));
        transport.Target = transport.Target with { Os = os, HomeDirectory = windows ? @"C:\Users\tester" : "/Users/tester" };

        var result = await Check(Toolchain("go", ToolchainInstaller.Mise, "1.24", new NativeEntry("go") { Requested = ["1.24"] }), transport);

        result.State.Should().Be(ItemState.Drifted);
        result.Toolchain!.Installer.Should().Be(ItemState.Ok);
        result.Toolchain.Others.Select(o => o.What).Should().Equal(windows ? new[] { "1.25.3" } : new[] { "go 1.26.4", "go@1.25 1.25.1", "1.25.3" });
        transport.Calls.Single(c => c.Executable == systemGo).Environment!["GOTOOLCHAIN"].Should().Be("local");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "1.27", ItemState.Ok)]
    [DataRow(TargetOs.Linux, "1.27.2", ItemState.Ok)]
    [DataRow(TargetOs.Windows, "1.26", ItemState.Drifted)]
    public async Task Official_go_checks_the_system_executable_and_does_not_count_it_twice(TargetOs os, string version, ItemState expected)
    {
        var path = os == TargetOs.Windows ? @"C:\Program Files\Go\bin\go.exe" : "/usr/local/go/bin/go";
        var transport = new FakeTransport()
            .Expect(c => Runs(c, path, "version"), Results.Ok("go version go1.27.2 linux/amd64\n"))
            .Expect(c => Runs(c, "where.exe", "go") || IsPathLookup(c, "go"), Results.Ok(path))
            .Expect(_ => true, Results.NotStarted());
        transport.Target = transport.Target with { Os = os };

        var result = await Check(Toolchain("go", ToolchainInstaller.Official, version), transport);

        result.State.Should().Be(expected);
        result.Toolchain!.Others.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Through_mise_a_toolchain_is_judged_by_mise_as_its_other_tools_are()
    {
        var transport = RecordedMac()
            .Expect(c => c.Arguments is ["ls", "--global", "--json"], Results.Ok("""{ "node": [ { "version": "22.11.0", "requested_version": "22", "installed": true } ] }"""))
            .Expect(c => c.Arguments is ["outdated", "--json"], Results.Ok("{}"));

        var result = await Check(Toolchain("node", ToolchainInstaller.Mise, "24", new NativeEntry("node") { Requested = ["24"] }), transport);

        result.Toolchain!.Installer.Should().Be(ItemState.Drifted);
        result.Summary.Should().StartWith("mise's config here asks for \"22\"; the repo's asks for \"24\".");
        result.Id.Should().Be("node");
        result.Item.Kind.Should().Be(ItemKind.Toolchain, "the verdict is handed back to the toolchain, not the package it was checked as");
        result.Toolchain.Others.Select(o => o.Owner).Should().Equal("Homebrew", "fnm");
    }

    /// <summary>mise installs .NET into DOTNET_ROOT when that's set (its src/plugins/core/dotnet.rs), and each version's
    /// install_path is a link to that root: so with DOTNET_ROOT=~/.dotnet, ~/.dotnet is mise's, not dotnet-install's.</summary>
    private static FakeTransport MiseDotnetInDotnetRoot() => RecordedMac(
            Results.Ok("""{ "dotnet": [ { "version": "10.0.100", "requested_version": "10", "install_path": "/Users/tester/.local/share/mise/installs/dotnet/10.0.100", "installed": true } ] }"""),
            dotnetPerUser: Results.Ok("10.0.100 [/Users/tester/.dotnet/sdk]\n"),
            dotnetOnPath: "/Users/tester/.dotnet/dotnet\t/Users/tester/.dotnet/dotnet\n" + Fixture.Read("toolchains/path-dotnet.txt"))
        .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].StartsWith("for p", StringComparison.Ordinal), Results.Ok("/Users/tester/.dotnet\n"))
        .Expect(c => c.Arguments is ["ls", "--global", "--json"], Results.Ok("""{ "dotnet": [ { "version": "10.0.100", "requested_version": "10", "installed": true } ] }"""))
        .Expect(c => c.Arguments is ["outdated", "--json"], Results.Ok("{}"));

    [TestMethod]
    public async Task Mises_dotnet_in_dotnet_root_is_mises_own_not_another_install()
    {
        var transport = MiseDotnetInDotnetRoot();

        var result = await Check(Toolchain("dotnet", ToolchainInstaller.Mise, "10", new NativeEntry("dotnet") { Requested = ["10"] }), transport);

        result.Toolchain!.Installer.Should().Be(ItemState.Ok);
        result.Toolchain.Others.Select(o => o.Owner).Should().Equal("Homebrew", "Microsoft's .pkg installer");
        transport.Calls.Should().Contain(c => c.Executable == "/bin/sh" && c.Arguments.Contains("/Users/tester/.local/share/mise/installs/dotnet/10.0.100"),
            "mise is asked where its .NET is, by following its install_path");
    }

    [TestMethod]
    public async Task With_the_pkg_chosen_mises_dotnet_in_dotnet_root_is_one_other_install_named_as_mises()
    {
        var result = await Check(Toolchain("dotnet", ToolchainInstaller.Official, "10"), MiseDotnetInDotnetRoot());

        result.Toolchain!.Others.Select(o => (o.Owner, o.What)).Should().Equal(("Homebrew", "dotnet 10.0.400"), ("mise", "dotnet 10.0.100"));
    }

    [TestMethod]
    public void The_install_managers_real_list_gives_one_tag_per_install()
    {
        // Recorded on Windows Server 2025 with pymanager 26.4 from its MSI: each install's record also carries a "tag" in
        // every run-for entry (3.13.17-64, 3.13-64, 3-64), which aren't installs of their own.
        var python = RuntimeCatalog.Find("python")!;
        var manager = python.Installer(ToolchainInstaller.Official, TargetOs.Windows)!;
        var probe = ProbeResult.Parse(Results.Ok(Fixture.Read("pymanager/recorded-list-only-managed.jsonl")), "pymanager", manager.Probe!.Pattern);

        probe.Versions.Should().Equal("3.13-64");
        ToolchainBackend.JudgeProbe(Toolchain("python", ToolchainInstaller.Official, "3.13"), python, manager, probe).Summary
            .Should().Be("Installed by the Python install manager: 3.13-64.");
    }

    [TestMethod]
    public void The_install_manager_lists_its_pythons_with_their_platform_and_a_version_takes_them()
    {
        var python = RuntimeCatalog.Find("python")!;
        var manager = python.Installer(ToolchainInstaller.Official, TargetOs.Windows)!;
        var probe = ProbeResult.Parse(Results.Ok(Fixture.Read("pymanager/list-only-managed.jsonl")), "pymanager", manager.Probe!.Pattern);

        probe.Versions.Should().Equal("3.14-64", "3.13-64");
        ToolchainBackend.JudgeProbe(Toolchain("python", ToolchainInstaller.Official, "3.14"), python, manager, probe).Summary
            .Should().Be("Installed by the Python install manager: 3.14-64.");
        ToolchainBackend.JudgeProbe(Toolchain("python", ToolchainInstaller.Official, "3.12"), python, manager, probe).State
            .Should().Be(ItemState.Drifted);
        manager.Probe.Command.Should().Equal("pymanager", "list", "--only-managed", "--format=jsonl");
    }

    /// <summary>
    /// The manager comes from an MSI only an administrator installs. Without it, in a session that isn't elevated (or
    /// can't say), the toolchain waits on an administrator, and the detail says what one runs. Elevated, or with the
    /// manager there, a fix does it and nobody is waited on; a probe that hung is a check that failed, as anywhere.
    /// </summary>
    [TestMethod]
    public void Without_the_install_manager_an_unelevated_session_waits_on_an_administrator()
    {
        var python = RuntimeCatalog.Find("python")!;
        var manager = python.Installer(ToolchainInstaller.Official, TargetOs.Windows)!;
        var item = Toolchain("python", ToolchainInstaller.Official, "3.14");
        var windows = new FakeTransport().Target with { Os = TargetOs.Windows, IsElevated = false };
        ProbeResult Probe(CliResult result) => ProbeResult.Parse(result, "pymanager", manager.Probe!.Pattern);
        var absent = Probe(Results.NotStarted());

        var waiting = ToolchainBackend.JudgeProbe(item, python, manager, absent, windows);
        waiting.Should().Match<ItemResult>(r => r.State == ItemState.Missing && r.NeedsPerson == PersonNeeded.Administrator);
        waiting.Summary.Should().Be("Not installed: pymanager isn't there. The Python install manager comes from an MSI an administrator installs once, " +
            "and this session isn't elevated: the detail says what an administrator runs, and then a fix installs Python 3.14.");
        waiting.Detail.Should().Be("As an administrator, in PowerShell:\n" + string.Join('\n', RuntimeCatalog.MsiFor(manager)!.AdminCommands));
        ToolchainBackend.JudgeProbe(item, python, manager, absent, windows with { IsElevated = null }).NeedsPerson
            .Should().Be(PersonNeeded.Administrator, "a session that can't say isn't taken to be elevated");

        ToolchainBackend.JudgeProbe(item, python, manager, absent, windows with { IsElevated = true })
            .Should().Match<ItemResult>(r => r.State == ItemState.Missing && r.NeedsPerson == null && r.Summary == "Not installed: pymanager isn't there.");
        ToolchainBackend.JudgeProbe(item, python, manager, Probe(Results.Ok("")), windows)
            .Should().Match<ItemResult>(r => r.State == ItemState.Missing && r.NeedsPerson == null, "with the manager there, pymanager install needs nobody");
        ToolchainBackend.JudgeProbe(item, python, manager, Probe(Results.TimedOut()), windows)
            .Should().Match<ItemResult>(r => r.State == ItemState.CheckFailed && r.NeedsPerson == null);
        ToolchainBackend.JudgeProbe(Toolchain("dotnet", ToolchainInstaller.Official, "10"), RuntimeCatalog.Find("dotnet")!,
                RuntimeCatalog.Find("dotnet")!.Installer(ToolchainInstaller.Official, TargetOs.Linux)!, ProbeResult.Parse(Results.NotStarted(), "dotnet", "x"), windows)
            .NeedsPerson.Should().BeNull("only an installer with an MSI waits on an administrator");
    }

    /// <summary>The item keeps the verdict's mark whatever else is installed beside it.</summary>
    [TestMethod]
    public void The_item_carries_its_installers_wait_on_an_administrator_beside_other_installs()
    {
        var python = RuntimeCatalog.Find("python")!;
        var manager = python.Installer(ToolchainInstaller.Official, TargetOs.Windows)!;
        var item = Toolchain("python", ToolchainInstaller.Official, "3.14");
        var verdict = new ItemResult(item, ItemState.Missing, "Not installed.") { NeedsPerson = PersonNeeded.Administrator };
        var target = new FakeTransport().Target with { Os = TargetOs.Windows };

        ToolchainBackend.Combine(item, python, manager, verdict, [], [], target).NeedsPerson.Should().Be(PersonNeeded.Administrator);
        ToolchainBackend.Combine(item, python, manager, verdict, [new ToolchainBackend.Found("homebrew", new OtherInstall("Homebrew", "python 3.13", "brew uninstall python"))], [], target)
            .NeedsPerson.Should().Be(PersonNeeded.Administrator);
        ToolchainBackend.Combine(item, python, manager, verdict with { NeedsPerson = null }, [], [], target).NeedsPerson.Should().BeNull();
    }

    /// <summary>The MSI puts the manager in Program Files and that folder on the machine PATH, which a process started
    /// before it was installed doesn't have: the check asks it there.</summary>
    [TestMethod]
    public async Task The_install_manager_is_asked_in_program_files_when_it_isnt_on_this_process_path()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Executable == "pymanager", Results.NotStarted())
            .Expect(c => c.Executable == "C:\\Program Files\\PyManager\\pymanager.exe" && c.Arguments is ["list", "--only-managed", "--format=jsonl"],
                Results.Ok(Fixture.Read("pymanager/list-only-managed.jsonl")))
            .Expect(_ => true, Results.NotStarted());
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester", IsElevated = false };

        var result = await Check(Toolchain("python", ToolchainInstaller.Official, "3.14"), transport);

        result.Summary.Should().StartWith("Installed by the Python install manager: 3.14-64.");
        result.NeedsPerson.Should().BeNull();
    }

    /// <summary>
    /// The layout a Windows VM ended with: the MSI's own python.exe shim in Program Files\PyManager, which it puts on the
    /// machine PATH, and %LocalAppData%\Python\bin, on PATH once the shell note is followed. Both are the install
    /// manager's, so official Python is ok, with nothing else installed (the VM said "drifted … an installer HermitCrab
    /// doesn't know" for the first).
    /// </summary>
    [TestMethod]
    public async Task The_install_managers_own_python_shims_are_its_install_not_another()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Executable == "pymanager", Results.Ok(Fixture.Read("pymanager/list-only-managed.jsonl")))
            .Expect(c => c.Executable == "where.exe" && c.Arguments is ["python"],
                Results.Ok("C:\\Program Files\\PyManager\\python.exe\r\nC:\\Users\\tester\\AppData\\Local\\Python\\bin\\python.exe\r\n"))
            .Expect(_ => true, Results.NotStarted());
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester", IsElevated = false };

        var result = await Check(Toolchain("python", ToolchainInstaller.Official, "3.13"), transport);

        result.Should().Match<ItemResult>(r => r.State == ItemState.Ok && r.Summary == "Installed by the Python install manager: 3.13-64.");
        result.Toolchain!.Others.Should().BeEmpty();
    }

    /// <summary>python.org's full installer puts an all-users Python in Program Files\Python3XX: a copy there is its,
    /// not an unknown installer's.</summary>
    [TestMethod]
    public void An_all_users_python_from_the_full_installer_is_named_as_its()
    {
        var python = RuntimeCatalog.Find("python")!;
        var windows = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester" };
        const string Copy = "C:\\Program Files\\Python313\\python.exe";

        // Parenthesised, so a null owner is asserted on rather than skipping the assertion.
        (ToolchainBackend.OwnerOf(python, Copy, Copy, windows)?.Name).Should().Be("python.org's full installer");
        (ToolchainBackend.OwnerOf(python, "C:\\Program Files\\PyManager\\python.exe", "C:\\Program Files\\PyManager\\python.exe", windows)?.Name)
            .Should().Be("the Python install manager");
        ToolchainBackend.OwnerOf(python, "C:\\Program Files\\Tools\\python.exe", "C:\\Program Files\\Tools\\python.exe", windows).Should().BeNull();
    }

    [TestMethod]
    public void A_copy_on_path_is_whose_its_place_is_or_where_its_links_lead()
    {
        var node = RuntimeCatalog.Find("node")!;
        var mac = new FakeTransport().Target;

        ToolchainBackend.OwnerOf(node, "/usr/local/bin/node", "/usr/local/Cellar/node/24.1.0/bin/node", mac)!.Value.Name
            .Should().Be("Homebrew", "an Intel Mac's Homebrew links into /usr/local/bin");
        ToolchainBackend.OwnerOf(node, "/usr/local/bin/node", "/usr/local/bin/node", mac)!.Value.Name
            .Should().Be("nodejs.org's .pkg installer", "the .pkg's node is a file of its own there");
        ToolchainBackend.OwnerOf(node, "/Users/tester/.local/share/mise/shims/node", "/opt/homebrew/Cellar/mise/2026.11.6/bin/mise", mac)!.Value.Name
            .Should().Be("mise", "a mise shim is a link to mise itself, which Homebrew may have installed");
        ToolchainBackend.OwnerOf(node, "/Users/tester/bin/node", "/Users/tester/bin/node", mac).Should().BeNull();
    }

    [TestMethod]
    public async Task A_copy_on_path_no_installer_accounts_for_is_named_by_where_it_is()
    {
        var result = await Check(Toolchain("rust", ToolchainInstaller.Official, "stable"),
            RecordedMac(rustcOnPath: "/Users/tester/bin/rustc\t/Users/tester/bin/rustc\n" + Fixture.Read("toolchains/path-rustc.txt")));

        result.State.Should().Be(ItemState.Drifted, "rustup has stable, but something else put a rustc first on PATH");
        result.Toolchain!.Others.Should().ContainSingle().Which.Should().Be(new OtherInstall(
            "an installer HermitCrab doesn't know", "/Users/tester/bin/rustc", "Find out what put /Users/tester/bin/rustc there; HermitCrab can't say how it goes."));
    }

    [TestMethod]
    public async Task On_windows_official_is_a_winget_package_and_winget_configure_test_judges_it()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\configuration.dsc.yaml", "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Microsoft.DotNet.SDK.10\n      settings:\n        id: Microsoft.DotNet.SDK.10\n        source: winget\n")
            .Expect(c => c.Arguments is ["configure", "test", ..], Results.Ok("WinGetPackage [Microsoft.DotNet.SDK.10]\n  System is in the described configuration state.\n"))
            .Expect(c => c.Arguments is ["list", ..], Results.Ok(""))
            .Expect(c => c.Executable.EndsWith("dotnet.exe", StringComparison.Ordinal), Results.NotStarted())
            .Expect(c => c.Arguments is ["ls", "--installed", "--json"], Results.NotStarted())
            .Expect(c => c.Executable == "where.exe", Results.Fail("INFO: Could not find files for the given pattern(s)."));
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester" };
        var item = Toolchain("dotnet", ToolchainInstaller.Official, "10", new NativeEntry("Microsoft.DotNet.SDK.10"));

        var result = await Check(item with { Item = item.Item with { Backend = PackageBackend.Winget } }, transport);

        result.State.Should().Be(ItemState.Ok);
        result.Summary.Should().Be("Installed as configured.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("list") && c.Arguments.Contains("--formula"), "there's no Homebrew on Windows");
    }

    [TestMethod]
    public async Task A_check_never_installs_removes_or_changes_anything()
    {
        var transport = RecordedMac(Results.Ok(Fixture.Read("mise/ls-installed.json")));

        await new ToolchainBackend().CheckAsync(
            [Toolchain("node", ToolchainInstaller.Fnm, "24"), Toolchain("dotnet", ToolchainInstaller.Official, "10"), Toolchain("python", ToolchainInstaller.Official, "3.14")],
            Context(transport));

        string[] changes = ["install", "uninstall", "default", "use", "remove", "rm"];
        transport.Calls.SelectMany(c => c.Arguments).Should().NotContain(a => changes.Contains(a));
        transport.Calls.Count(c => c.Arguments is ["list", "--formula", "--versions"]).Should().Be(1, "Homebrew is asked once for every toolchain");
    }
}
