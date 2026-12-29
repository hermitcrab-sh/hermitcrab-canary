using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>A package and its other OS's pair (<see cref="PackagePairing"/>) added together: one
/// <see cref="RepoActions.AddPackagesAsync"/> call, each in its own package manager's file, whichever OS adds them.</summary>
[TestClass]
public sealed class RepoActionsPairTests
{
    private const string GitOnly = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    private static RepoActions Build(FakeTransport transport, TargetOs os = TargetOs.MacOS, string? profile = null, IReadOnlyList<string>? profiles = null)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t")) { Profile = profile };
        return new RepoActions(new Workspace(context, [], []) { RepoProfiles = profiles ?? [] });
    }

    // The repo's files as one OS writes them: on Windows a path joins "/repo" with a backslash.
    private static string Path(TargetOs os, string file) => os == TargetOs.Windows ? $"/repo\\{file.Replace('/', '\\')}" : $"/repo/{file}";

    private static FakeTransport Repo(TargetOs os, params (string File, string Text)[] files)
    {
        var transport = new FakeTransport().WithFile(Path(os, "hermitcrab.yaml"), "items: []\n");
        foreach (var (file, text) in files)
        {
            transport.WithFile(Path(os, file), text);
        }

        return transport;
    }

    private static PackageHit Hit(PackageSourceKind kind, string id) => new(new PackageRef(kind, id), id);

    // The pair as PackagePairing gives it: a WinGet id with no source, which the configuration writes as winget's.
    private static PackageHit Pair(PackageSourceKind kind, string id, string name) => new PackagePair(new PackageRef(kind, id), name).ToHit();

    // Each file by its name in the repo, whichever OS's separator wrote it.
    private static Dictionary<string, string> ByName(FakeTransport transport) =>
        transport.Files.ToDictionary(f => f.Key.Replace('\\', '/'), f => f.Value);

    [TestMethod]
    public async Task A_package_and_its_pair_are_written_in_one_call_and_the_confirmation_names_both()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport);
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var (where, problem) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile", null));

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile", null)), new PackageAddition(pair, where!)]);

        problem.Should().BeNull();
        where.Should().Be(new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false));
        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Added 2 packages: cask \"firefox\" to Brewfile; Mozilla.Firefox (from winget) to configuration.dsc.yaml. "
            + "firefox shows as missing until f installs it. Mozilla.Firefox is for Windows, so nothing installs it here.");
        transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\ncask \"firefox\"\n");
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.dsc.yaml"]).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Mozilla.Firefox");
        transport.Files["/repo/configuration.dsc.yaml"].Should().EndWith("        id: Mozilla.Firefox\n        source: winget\n");
    }

    /// <summary>Windows adds the WinGet package and offers the cask: the same two entries, the other way round.</summary>
    [TestMethod]
    public async Task On_windows_the_pair_is_the_cask_and_it_is_for_macs()
    {
        var transport = Repo(TargetOs.Windows, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport, TargetOs.Windows);
        var pair = Pair(PackageSourceKind.BrewCask, "firefox", "Firefox");
        var (where, _) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("configuration.dsc.yaml", null));

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(Hit(PackageSourceKind.Winget, "Mozilla.Firefox"), new PackageDestination("configuration.dsc.yaml", null)), new PackageAddition(pair, where!)]);

        result.Summary.Should().Be("Added 2 packages: Mozilla.Firefox (from winget) to configuration.dsc.yaml; cask \"firefox\" to Brewfile. "
            + "Mozilla.Firefox shows as missing until f installs it. firefox is for macOS, so nothing installs it here.");
        transport.Files["/repo\\Brewfile"].Should().Be("brew \"git\"\ncask \"firefox\"\n");
    }

    /// <summary>The package itself refused (Brewfile lists it already), or its pair (a WinGet package the configuration
    /// can't take, or one its file lists already): either way nothing at all is written.</summary>
    [TestMethod]
    [DataRow("firefox", "Mozilla.Firefox", "firefox is already in Brewfile.")]
    [DataRow("mise", "jdx.mise", "jdx.mise isn't put in the WinGet configuration")]
    [DataRow("git", "Git.Git", "Git.Git is already in configuration.dsc.yaml.")]
    public async Task A_refusal_on_either_side_writes_nothing(string cask, string winget, string says)
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"wget\"\ncask \"firefox\"\n"), ("configuration.dsc.yaml", GitOnly));
        var before = ByName(transport);

        var result = await Build(transport).AddPackagesAsync(
        [
            new PackageAddition(Hit(PackageSourceKind.BrewCask, cask), new PackageDestination("Brewfile", null)) { Note = "Browser", Stage = 20 },
            new PackageAddition(Pair(PackageSourceKind.Winget, winget, winget), new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false)) { Note = "Browser", Stage = 20 },
        ]);

        result.Problem.Should().Contain(says);
        ByName(transport).Should().BeEquivalentTo(before, "neither file, nor the spec, was written");
    }

    /// <summary>A Mac adding the first WinGet package (and Windows the first Homebrew one) writes exactly what adding it
    /// on its own OS does: the file, its before_ install script and its .chezmoiignore line.</summary>
    [TestMethod]
    [DataRow(TargetOs.MacOS, TargetOs.Windows, PackageSourceKind.Winget, "Mozilla.Firefox", "configuration.dsc.yaml")]
    [DataRow(TargetOs.Windows, TargetOs.MacOS, PackageSourceKind.BrewCask, "firefox", "Brewfile")]
    [DataRow(TargetOs.Windows, TargetOs.MacOS, PackageSourceKind.BrewFormula, "jq", "Brewfile")]
    public async Task The_first_package_for_the_other_os_creates_its_file_and_script_as_that_os_would(TargetOs from, TargetOs on, PackageSourceKind kind, string id, string file)
    {
        var elsewhere = Repo(from);
        var there = Repo(on);
        var pair = Pair(kind, id, id);
        var away = Build(elsewhere, from);
        var (where, _) = await away.PairDestinationAsync(pair.Ref, new PackageDestination("x", null));

        var fromElsewhere = await away.AddPackagesAsync([new PackageAddition(pair, where!)]);
        var fromThere = await Build(there, on).AddPackageAsync(Hit(kind, id), new PackageDestination(file, null));

        (fromElsewhere.Problem, fromThere.Problem).Should().Be((null, null));
        ByName(elsewhere).Should().BeEquivalentTo(ByName(there));
        var script = kind == PackageSourceKind.Winget ? "run_onchange_before_install-packages.ps1.tmpl" : "run_onchange_before_install-packages.sh.tmpl";
        ByName(elsewhere).Keys.Should().Contain(["/repo/" + file, "/repo/.chezmoiscripts/" + script, "/repo/.chezmoiignore"]);
        ByName(elsewhere)["/repo/.chezmoiignore"].Should().Contain(file);
        fromElsewhere.Summary.Should().EndWith($"{id} is for {(kind == PackageSourceKind.Winget ? "Windows" : kind == PackageSourceKind.BrewCask ? "macOS" : "macOS and Linux")}, so nothing installs it here.");
    }

    /// <summary>For: the shared file's pair goes in the other shared file, and a profile's in that profile's file,
    /// never installed here, whether or not the repo has the other shared file.</summary>
    [TestMethod]
    public async Task For_maps_to_the_same_machines_file_on_the_other_os()
    {
        var both = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var brewOnly = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"));
        var winget = new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox");
        var actions = Build(both, profile: "work", profiles: ["travel"]);

        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile", null))).Should().Be(
            (new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false), (string?)null));
        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile.work", "work"))).Should().Be(
            (new PackageDestination("configuration.work.dsc.yaml", "work", ThisMachine: false), (string?)null));
        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile.travel", "travel", ThisMachine: false))).Should().Be(
            (new PackageDestination("configuration.travel.dsc.yaml", "travel", ThisMachine: false), (string?)null));
        (await Build(brewOnly, profile: "work").PairDestinationAsync(winget, new PackageDestination("Brewfile.work", "work"))).Should().Be(
            (new PackageDestination("configuration.work.dsc.yaml", "work", ThisMachine: false), (string?)null), "a profile's file needs no shared one beside it");
    }

    /// <summary>A new repo, as a drafted one is on either OS: a profile chosen, this OS's shared file, and no shared file
    /// for the other OS. The pair goes in the profile's file for the other OS, so only that profile's machines get it:
    /// no shared file is written, and the new install script is the one that runs only the files the repo has.</summary>
    [TestMethod]
    [DataRow(TargetOs.Windows, "configuration.standard.dsc.yaml", PackageSourceKind.BrewCask, "firefox", "Brewfile.standard", "Brewfile", "run_onchange_before_install-packages.sh.tmpl")]
    [DataRow(TargetOs.MacOS, "Brewfile.standard", PackageSourceKind.Winget, "Mozilla.Firefox", "configuration.standard.dsc.yaml", "configuration.dsc.yaml", "run_onchange_before_install-packages.ps1.tmpl")]
    public async Task In_a_new_repo_a_profiles_pair_goes_in_that_profiles_file_and_no_shared_file_is_written(
        TargetOs os, string mainFile, PackageSourceKind pairKind, string pairId, string pairFile, string otherShared, string script)
    {
        // As drafted before this change: this OS's shared file and its script, which includes that file whatever.
        var windows = os == TargetOs.Windows;
        var transport = Repo(os, windows ? ("configuration.dsc.yaml", GitOnly) : ("Brewfile", "brew \"git\"\n"),
            windows ? (".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", Setup.OlderPackageScripts.Winget)
                : (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", Setup.OlderPackageScripts.Brew),
            (".chezmoiignore", "hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nBrewfile.*\nconfiguration.*.dsc.yaml\n.hermitcrab/**\n"));
        var actions = Build(transport, os, profile: "standard", profiles: ["standard"]);
        var main = new PackageAddition(windows ? Hit(PackageSourceKind.Winget, "Mozilla.Firefox") : Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination(mainFile, "standard"));
        var pair = Pair(pairKind, pairId, pairId);

        (await actions.PackageDestinationsAsync(pair.Ref)).Select(d => d.File).Should().Equal(otherShared, pairFile);
        var (where, problem) = await actions.PairDestinationAsync(pair.Ref, main.Destination);
        var result = await actions.AddPackagesAsync([main, new PackageAddition(pair, where!)]);

        problem.Should().BeNull();
        where.Should().Be(new PackageDestination(pairFile, "standard", ThisMachine: false));
        result.Problem.Should().BeNull();
        result.Summary.Should().EndWith($"{pairId} is for standard machines on {(windows ? "macOS" : "Windows")}, so nothing installs it here.");
        var files = ByName(transport);
        files.Should().NotContainKey("/repo/" + otherShared, "a shared file would give the pair to every machine");
        files["/repo/.chezmoiscripts/" + script].Should().Be(windows ? RepoSetup.BrewScript : RepoSetup.WingetScript);
        files["/repo/" + pairFile].Should().Contain(windows ? "cask \"firefox\"" : "id: Mozilla.Firefox");
        files["/repo/.chezmoiignore"].Should().Be("hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nBrewfile.*\nconfiguration.*.dsc.yaml\n.hermitcrab/**\n", "a drafted repo ignores both already");
    }

    /// <summary>The install script a pair adds is LF whatever line endings its template has: in a build from a Windows
    /// checkout they're CRLF, and the <c>.sh.tmpl</c> it wrote for the Mac pair couldn't run on a Mac.</summary>
    [TestMethod]
    public async Task The_script_a_pair_adds_is_lf_even_from_a_crlf_template()
    {
        var actions = Build(Repo(TargetOs.Windows), TargetOs.Windows);
        var writes = new List<(string, string)>();

        var added = await actions.AddNewAsync(RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript.Replace("\n", "\r\n", StringComparison.Ordinal), writes, default);

        added.Should().BeTrue();
        writes.Should().ContainSingle().Which.Item2.Should().Be(RepoSetup.BrewScript).And.NotContain("\r");
    }

    /// <summary>A file the repo has keeps its own line endings when a package goes in it; the files the pair adds are LF.</summary>
    [TestMethod]
    public async Task Beside_a_crlf_brewfile_the_pairs_new_files_are_lf_and_the_brewfile_keeps_its_crlf()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\r\n"));
        var actions = Build(transport);
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var (where, _) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile", null));

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile", null)), new PackageAddition(pair, where!)]);

        result.Problem.Should().BeNull();
        var files = ByName(transport);
        files["/repo/Brewfile"].Should().StartWith("brew \"git\"\r\n").And.Contain("cask \"firefox\"");
        files["/repo/configuration.dsc.yaml"].Should().Contain("id: Mozilla.Firefox").And.NotContain("\r");
        files["/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl"].Should().Be(RepoSetup.WingetScript);
    }

    /// <summary>An install script drafted before the shared file had its stat fails without that file, under its
    /// name now or the one before scripts ran first: beside one, a profile's file isn't offered, the pair says why, and
    /// AddPackagesAsync writes nothing rather than a file that script would fail on.</summary>
    [TestMethod]
    [DataRow("run_onchange_before_install-packages.ps1.tmpl")]
    [DataRow("run_onchange_install-packages.ps1.tmpl")]
    public async Task Beside_an_older_install_script_a_profile_file_with_no_shared_one_is_refused(string script)
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), (".chezmoiscripts/" + script, Setup.OlderPackageScripts.Winget));
        var actions = Build(transport, profile: "work", profiles: ["work"]);
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var before = ByName(transport);

        (await actions.PackageDestinationsAsync(pair.Ref)).Select(d => d.File).Should().Equal("configuration.dsc.yaml");
        (await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile.work", "work"))).Should().Be(((PackageDestination?)null,
            "Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which its install script reads first. Choose every machine to add both."));
        var result = await actions.AddPackagesAsync([new PackageAddition(pair, new PackageDestination("configuration.work.dsc.yaml", "work", ThisMachine: false))]);

        result.Problem.Should().Be("Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which its install script reads first. Choose every machine to add it.");
        ByName(transport).Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public void Only_a_script_that_includes_the_shared_file_without_its_stat_needs_it()
    {
        RepoActions.ReadsSharedFile(Setup.OlderPackageScripts.Brew, "Brewfile").Should().BeTrue();
        RepoActions.ReadsSharedFile(Setup.OlderPackageScripts.Winget, "configuration.dsc.yaml").Should().BeTrue();
        RepoActions.ReadsSharedFile(RepoSetup.BrewScript, "Brewfile").Should().BeFalse();
        RepoActions.ReadsSharedFile(RepoSetup.WingetScript, "configuration.dsc.yaml").Should().BeFalse();
        RepoActions.ReadsSharedFile(Setup.OlderPackageScripts.Brew.Replace("\n", "\r\n", StringComparison.Ordinal), "Brewfile").Should().BeTrue("saved CRLF on Windows, it's the same script");
        RepoActions.ReadsSharedFile(RepoSetup.BrewScript.Replace("\n", "\r\n", StringComparison.Ordinal), "Brewfile").Should().BeFalse("saved CRLF on Windows, it's the same script");
        RepoActions.ReadsSharedFile("#!/bin/sh\nbrew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile.work\"\n", "Brewfile").Should().BeFalse("a profile's file isn't the shared one");
        RepoActions.ReadsSharedFile("#!/bin/sh\nbrew bundle --file=\"$HOME/dotfiles/Brewfile\"\n", "Brewfile").Should().BeTrue("written by hand, it still runs the shared file");
    }

    /// <summary>A repo with only a profile's file, then a package for every machine: the shared file is created as any
    /// first one is, the script stays as it was, and it runs both from then on (PackageScriptRenderTests).</summary>
    [TestMethod]
    public async Task A_shared_package_added_later_beside_only_a_profile_file_creates_the_shared_file()
    {
        var transport = Repo(TargetOs.Windows, ("configuration.dsc.yaml", GitOnly), ("Brewfile.standard", "cask \"firefox\"\n"),
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", RepoSetup.BrewScript));
        var actions = Build(transport, TargetOs.Windows, profile: "standard", profiles: ["standard"]);
        var jq = Pair(PackageSourceKind.BrewFormula, "jq", "jq");

        var result = await actions.AddPackagesAsync([new PackageAddition(jq, new PackageDestination("Brewfile", null, ThisMachine: false))]);

        result.Problem.Should().BeNull();
        var files = ByName(transport);
        files["/repo/Brewfile"].Should().Be("brew \"jq\"\n");
        files["/repo/Brewfile.standard"].Should().Be("cask \"firefox\"\n");
        files["/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"].Should().Be(RepoSetup.BrewScript);
    }

    [TestMethod]
    public async Task A_pair_for_a_profile_says_whose_machines_it_is_for()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport, profile: "work");
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var (where, _) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile.work", "work"));

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile.work", "work")), new PackageAddition(pair, where!)]);

        result.Summary.Should().EndWith("Mozilla.Firefox is for work machines on Windows, so nothing installs it here.");
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.work.dsc.yaml"]).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
    }

    /// <summary>Stage numbers order every OS's setup (SetupRun groups each OS's items by them), so the pair gets the
    /// package's stage, and its note: it is the same app.</summary>
    [TestMethod]
    public async Task The_note_and_stage_go_with_the_pair_and_only_the_cask_is_kept_to_macs()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));

        var result = await Build(transport).AddPackagesAsync(
        [
            new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile", null)) { Note = "Browser", Stage = 20 },
            new PackageAddition(Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox"), new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false)) { Note = "Browser", Stage = 20 },
        ]);

        result.Problem.Should().BeNull();
        var items = SpecLoader.Parse(transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items;
        items.Select(i => (i.Id, i.Backend, i.Stage, i.Note)).Should().Equal(
            ("firefox", (PackageBackend?)PackageBackend.Brew, (int?)20, "Browser"), ("Mozilla.Firefox", PackageBackend.Winget, 20, "Browser"));
        items[0].Os.Should().Equal(TargetOs.MacOS);
        items[1].Os.Should().BeEmpty();
        result.Summary.Should().Contain(", with 2 notes and 2 stages in hermitcrab.yaml.");
    }

    [TestMethod]
    [DataRow(PackageSourceKind.Winget, TargetOs.MacOS, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Linux, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Windows, null)]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Windows, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Linux, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.MacOS, null)]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Windows, "macOS and Linux")]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Linux, null)]
    [DataRow(PackageSourceKind.Mise, TargetOs.Windows, null)]
    public void Other_os_names_where_a_package_installs_when_it_isnt_here(PackageSourceKind kind, TargetOs os, string? other) =>
        Build(new FakeTransport(), os).OtherOs(new PackageRef(kind, "x")).Should().Be(other);
}
