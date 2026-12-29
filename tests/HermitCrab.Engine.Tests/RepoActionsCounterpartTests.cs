using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>Another OS's packages (<see cref="Counterparts"/>): which they are, where this OS's goes, and marking one as
/// having no version for this OS in its <c>os</c> list, and taking the mark off again.</summary>
[TestClass]
public sealed class RepoActionsCounterpartTests
{
    private static string Path(TargetOs os, string file) => os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

    private static (RepoActions Actions, FakeTransport Transport) Build(TargetOs os, string spec, IReadOnlyList<CatalogItem> items, IReadOnlyList<string>? profiles = null)
    {
        var transport = new FakeTransport().WithFile(Path(os, "hermitcrab.yaml"), spec);
        transport.Target = transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        return (new RepoActions(new Workspace(context, items, []) { RepoProfiles = profiles ?? [] }), transport);
    }

    private static CatalogItem Brew(string id, string subtype = "brew", string? file = null, string? profile = null, SpecItem? spec = null) =>
        new(spec ?? new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = subtype, File = file, Profile = profile })
        {
            InSpec = spec is not null,
        };

    private static CatalogItem Winget(string id, SpecItem? spec = null) =>
        new(spec ?? new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry(id) { Subtype = "WinGetPackage" }) { InSpec = spec is not null };

    private static ForeignPackage Foreign(CatalogItem item, TargetOs os) => Counterparts.Of(item, os)!;

    private static string Spec(FakeTransport transport, TargetOs os) => transport.Files[Path(os, "hermitcrab.yaml")];

    [TestMethod]
    public void Another_oses_packages_are_homebrews_on_windows_and_wingets_elsewhere_and_a_cask_on_linux_is_not_one()
    {
        Counterparts.Of(Brew("tmux"), TargetOs.Windows)!.Package.Should().Be(new PackageRef(PackageSourceKind.BrewFormula, "tmux"));
        Counterparts.Of(Brew("firefox", "cask"), TargetOs.Windows)!.Package.Kind.Should().Be(PackageSourceKind.BrewCask);
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.MacOS)!.Package.Kind.Should().Be(PackageSourceKind.Winget);
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.Linux).Should().NotBeNull();

        Counterparts.Of(Brew("tmux"), TargetOs.MacOS).Should().BeNull("Homebrew installs it here");
        Counterparts.Of(Brew("firefox", "cask"), TargetOs.Linux).Should().BeNull("Homebrew checks a cask on Linux, and pairing has no Linux package for it");
        Counterparts.Of(Brew("Xcode", "mas"), TargetOs.Windows).Should().BeNull("a Mac App Store line isn't a package to pair");
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.Windows).Should().BeNull();
    }

    [TestMethod]
    public void The_plain_name_a_search_starts_from_drops_a_taps_path_and_a_winget_publisher()
    {
        Counterparts.PlainName(new PackageRef(PackageSourceKind.BrewFormula, "tursodatabase/tap/turso")).Should().Be("turso");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.BrewCask, "firefox")).Should().Be("firefox");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox")).Should().Be("Firefox");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.Winget, "JetBrains.Toolbox.Beta")).Should().Be("Toolbox Beta");
    }

    [TestMethod]
    public void A_profiles_package_has_its_counterpart_go_in_this_oses_file_for_that_profile_and_a_shared_one_in_the_shared_file()
    {
        var work = Foreign(Brew("firefox", "cask", file: "Brewfile.work", profile: "work"), TargetOs.Windows);
        var shared = Foreign(Brew("jq"), TargetOs.Windows);
        PackageDestination[] options =
        [
            new("configuration.dsc.yaml", null),
            new("configuration.home.dsc.yaml", "home", ThisMachine: true),
            new("configuration.work.dsc.yaml", "work", ThisMachine: false),
        ];
        var winget = new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox");

        RepoActions.CounterpartDestination(winget, work, options).Should().Be((options[2], (string?)null));
        RepoActions.CounterpartDestination(winget, shared, options).Should().Be((options[0], (string?)null), "not this machine's profile: the original is every machine's");
    }

    /// <summary>Beside an install script drafted before a profile's file could go without the shared one, only the
    /// shared file is offered: a profile's package's counterpart says why it can't go in its profile's file, for itself
    /// alone.</summary>
    [TestMethod]
    public void A_profiles_counterpart_that_cant_go_in_its_profiles_file_yet_says_why_for_itself()
    {
        var work = Foreign(Brew("firefox", "cask", file: "Brewfile.work", profile: "work"), TargetOs.Windows);

        var (where, problem) = RepoActions.CounterpartDestination(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"), work, [new("configuration.dsc.yaml", null)]);

        where.Should().BeNull();
        problem.Should().Be("Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which its install script reads first. Choose every machine to add it.");
    }

    [TestMethod]
    public async Task On_windows_marking_a_homebrew_package_writes_an_entry_with_macos_and_linux_that_loads_and_undoing_restores_the_file_byte_for_byte()
    {
        const string before = "# My machines\nitems: []\n\n# Settings come later.\n";
        var item = Brew("tmux");
        var (actions, transport) = Build(TargetOs.Windows, before, [item]);

        var result = await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)]);

        result.Ok.Should().BeTrue(result.Problem);
        result.Summary.Should().Be("Marked tmux as having no Windows version, in hermitcrab.yaml.");
        Spec(transport, TargetOs.Windows).Should().Be("# My machines\nitems:\n  - id: \"tmux\"\n    kind: package\n    backend: brew\n    os: [macos, linux]\n\n# Settings come later.\n");
        var loaded = SpecLoader.Parse(Spec(transport, TargetOs.Windows));
        loaded.Diagnostics.Should().BeEmpty();
        loaded.Spec!.Items.Single().Os.Should().Equal(TargetOs.MacOS, TargetOs.Linux);

        // Loaded again, the item is marked; undoing it takes the whole entry out.
        var markedItem = Brew("tmux", spec: loaded.Spec.Items.Single());
        var (again, againTransport) = Build(TargetOs.Windows, Spec(transport, TargetOs.Windows), [markedItem]);
        var undone = await again.UnmarkAsync(Foreign(markedItem, TargetOs.Windows));

        undone.Ok.Should().BeTrue(undone.Problem);
        undone.Summary.Should().Be("Took tmux's mark off in hermitcrab.yaml: it's looked for again.");
        Spec(againTransport, TargetOs.Windows).Should().Be(before);
    }

    [TestMethod]
    public async Task On_a_mac_marking_a_winget_package_leaves_windows_and_undoing_restores_the_file_byte_for_byte_with_crlf_and_other_items()
    {
        const string before = "items:\r\n  - id: tmux   # every machine\r\n    kind: package\r\n    backend: brew\r\n    note: \"Terminal multiplexer\"\r\n\r\n# end\r\n";
        var item = Winget("Microsoft.PowerToys");
        var (actions, transport) = Build(TargetOs.MacOS, before, [item]);

        var result = await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.MacOS)]);

        result.Summary.Should().Be("Marked Microsoft.PowerToys as having no macOS version, in hermitcrab.yaml.");
        var marked = Spec(transport, TargetOs.MacOS);
        marked.Should().Be("items:\r\n  - id: tmux   # every machine\r\n    kind: package\r\n    backend: brew\r\n    note: \"Terminal multiplexer\"\r\n"
            + "  - id: \"Microsoft.PowerToys\"\r\n    kind: package\r\n    backend: winget\r\n    os: [windows]\r\n\r\n# end\r\n");
        var spec = SpecLoader.Parse(marked).Spec!;
        spec.Items.Should().HaveCount(2);
        spec.Items[0].Note.Should().Be("Terminal multiplexer");

        var markedItem = Winget("Microsoft.PowerToys", spec.Items[1]);
        var (again, againTransport) = Build(TargetOs.MacOS, marked, [markedItem]);
        (await again.UnmarkAsync(Foreign(markedItem, TargetOs.MacOS))).Ok.Should().BeTrue();

        Spec(againTransport, TargetOs.MacOS).Should().Be(before);
    }

    /// <summary>An entry with its own keys and comments keeps them: only <c>os</c> is added, and undoing takes only it
    /// out again.</summary>
    [TestMethod]
    public async Task An_existing_entry_keeps_its_keys_and_comments_and_gets_only_an_os_line()
    {
        const string before = "items:\n  # The terminal\n  - id: tmux\n    kind: package\n    backend: brew\n    note: \"Splits the terminal\"  # why\n    stage: 20\n";
        var entry = SpecLoader.Parse(before).Spec!.Items.Single();
        var item = Brew("tmux", spec: entry);
        var (actions, transport) = Build(TargetOs.Windows, before, [item]);

        (await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)])).Ok.Should().BeTrue();

        var marked = Spec(transport, TargetOs.Windows);
        marked.Should().Be(before + "    os: [macos, linux]\n");
        var after = SpecLoader.Parse(marked).Spec!.Items.Single();
        (after.Note, after.Stage).Should().Be(("Splits the terminal", 20));

        var markedItem = Brew("tmux", spec: after);
        var (again, againTransport) = Build(TargetOs.Windows, marked, [markedItem]);
        (await again.UnmarkAsync(Foreign(markedItem, TargetOs.Windows))).Ok.Should().BeTrue();
        Spec(againTransport, TargetOs.Windows).Should().Be(before, "the entry stays: it has more than the mark in it");
    }

    /// <summary>An <c>os</c> list already there only loses this OS, keeping its comment; undoing puts it back.</summary>
    [TestMethod]
    public async Task An_os_list_already_there_only_loses_this_os()
    {
        const string before = "items:\n  - id: htop\n    kind: package\n    backend: brew\n    os: [macos, windows]   # not on the servers\n";
        var entry = SpecLoader.Parse(before).Spec!.Items.Single();
        var item = Brew("htop", spec: entry);
        var (actions, transport) = Build(TargetOs.Windows, before, [item]);

        (await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)])).Ok.Should().BeTrue();

        Spec(transport, TargetOs.Windows).Should().Be("items:\n  - id: htop\n    kind: package\n    backend: brew\n    os: [macos] # not on the servers\n");

        var markedItem = Brew("htop", spec: SpecLoader.Parse(Spec(transport, TargetOs.Windows)).Spec!.Items.Single());
        var (again, againTransport) = Build(TargetOs.Windows, Spec(transport, TargetOs.Windows), [markedItem]);
        (await again.UnmarkAsync(Foreign(markedItem, TargetOs.Windows))).Ok.Should().BeTrue();
        Spec(againTransport, TargetOs.Windows).Should().Be("items:\n  - id: htop\n    kind: package\n    backend: brew\n    os: [macos, windows] # not on the servers\n");
    }

    /// <summary>A mark only takes out OSes the package manager doesn't run on, so on its own OS the package is checked
    /// and installed as before: it applies there, Homebrew on Linux still wants it, and the merged item is marked only
    /// where its OS can't install it.</summary>
    [TestMethod]
    public async Task On_its_own_os_a_marked_package_is_checked_and_installed_exactly_as_before()
    {
        var item = Brew("tmux");
        var (actions, transport) = Build(TargetOs.Windows, "items: []\n", [item]);
        await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)]);

        var spec = SpecLoader.Parse(Spec(transport, TargetOs.Windows)).Spec!;
        var brewfile = new NativeSource(NativeSourceKind.Brewfile, "Brewfile", [new NativeEntry("tmux") { Subtype = "brew" }]);
        var merged = ItemCatalog.Build(spec, [brewfile]).Items.Single();

        merged.Native.Should().NotBeNull("the entry merges with its Brewfile line");
        Counterparts.IsMarked(merged, TargetOs.Windows).Should().BeTrue();
        foreach (var os in new[] { TargetOs.MacOS, TargetOs.Linux })
        {
            Applicability.WhyNot(merged.Item, transport.Target with { Os = os }).Should().BeNull($"on {os} it's checked as before");
            Counterparts.IsMarked(merged, os).Should().BeFalse();
        }

        Prerequisites.WantsLinuxHomebrew([merged], null).Should().BeTrue();
        Applicability.WhyNot(merged.Item, transport.Target).Should().Be("Only for macOS and Linux; this machine runs Windows.");
    }

    [TestMethod]
    public async Task Marking_one_marked_already_or_limited_by_hand_changes_nothing_and_undoing_one_not_marked_says_so()
    {
        const string before = "items:\n  - id: tmux\n    kind: package\n    backend: brew\n    os: [macos]\n";
        var item = Brew("tmux", spec: SpecLoader.Parse(before).Spec!.Items.Single());
        var (actions, transport) = Build(TargetOs.Windows, before, [item]);

        (await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)])).Ok.Should().BeTrue();
        Spec(transport, TargetOs.Windows).Should().Be(before);

        var plain = Brew("jq");
        var (unmarked, _) = Build(TargetOs.Windows, "items: []\n", [plain]);
        (await unmarked.UnmarkAsync(Foreign(plain, TargetOs.Windows))).Problem.Should().Be("jq isn't marked as having no Windows version.");
    }

    [TestMethod]
    public async Task A_spec_with_errors_is_never_written()
    {
        const string broken = "items:\n  - id: tmux\n    kind: package\n    colour: blue\n";
        var item = Brew("jq");
        var (actions, transport) = Build(TargetOs.Windows, broken, [item]);

        var result = await actions.MarkNoCounterpartAsync([Foreign(item, TargetOs.Windows)]);

        result.Ok.Should().BeFalse();
        Spec(transport, TargetOs.Windows).Should().Be(broken);
    }
}
