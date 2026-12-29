using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>Homebrew on Linux, installed as a prerequisite only when the repo's Brewfile has something Linux installs.</summary>
[TestClass]
public sealed class LinuxHomebrewTests
{
    private static readonly TargetInfo Linux = new(
        TargetOs.Linux, "Debian 13", "x64", "linbox", "tester", "/home/tester", SessionKind.Ssh, "Fake.")
    { TempDirectory = "/tmp" };

    private static CatalogItem Brew(string id, string subtype, params TargetOs[] os) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew, Os = os }, new NativeEntry(id) { Subtype = subtype });

    private static readonly CatalogItem Ripgrep = Brew("ripgrep", "brew");
    private static readonly CatalogItem Ghostty = Brew("ghostty", "cask");
    private static readonly CatalogItem Xcode = Brew("xcode", "mas");
    private static readonly CatalogItem Setting = new(new SpecItem("caps", ItemKind.Setting) { Check = "true" }, null);

    [TestMethod]
    public void A_brewfile_with_a_formula_wants_homebrew_on_linux()
    {
        Prerequisites.WantsLinuxHomebrew([Ghostty, Ripgrep], profile: null).Should().BeTrue();
    }

    [TestMethod]
    public void A_brewfile_of_only_casks_and_mac_app_store_apps_doesnt()
    {
        Prerequisites.WantsLinuxHomebrew([Ghostty, Xcode], profile: null).Should().BeFalse();
    }

    [TestMethod]
    public void No_brewfile_doesnt()
    {
        Prerequisites.WantsLinuxHomebrew([Setting], profile: null).Should().BeFalse();
    }

    [TestMethod]
    public void A_formula_the_spec_keeps_to_macos_or_another_profile_doesnt()
    {
        Prerequisites.WantsLinuxHomebrew([Brew("mas", "brew", TargetOs.MacOS)], profile: null).Should().BeFalse();
        var work = new CatalogItem(new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["work"] }, new NativeEntry("awscli") { Subtype = "brew" });
        Prerequisites.WantsLinuxHomebrew([work], profile: "home").Should().BeFalse();
        Prerequisites.WantsLinuxHomebrew([work], profile: "work").Should().BeTrue("the profile's Brewfile counts on a machine of that profile");
    }

    /// <summary>A clean Debian box: no Homebrew and none of its requirements.</summary>
    private static FakeTransport CleanDebian() => new FakeTransport { Target = Linux }
        .WithFile("/etc/os-release", "ID=debian\n")
        .Expect("git", ["--version"], Results.Ok("git version 2.47.2\n"))
        .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

    [TestMethod]
    public async Task On_linux_its_requirements_come_first_then_homebrews_installer_with_sudo()
    {
        var transport = CleanDebian();

        var plan = await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Ripgrep], null);

        plan!.Items.Select(i => (i.Name, i.State)).Should().Equal(
            (Prerequisites.BrewRequirements, PrerequisiteState.Missing), (Prerequisites.Homebrew, PrerequisiteState.Missing));
        plan.Items[0].Detail.Should().StartWith("Missing: a C compiler, make, curl, file, procps.", "git is here");
        plan.Items[0].Install.Single().Shown.Should().Be("sudo sh -c 'apt-get update && apt-get install -y build-essential procps curl file git'");
        plan.Items[1].Install.Select(c => c.Shown).Should().Equal("sudo -v", Prerequisites.HomebrewInstaller);
        plan.Items[1].Install[1].Environment.Should().Contain("NONINTERACTIVE", "1");
    }

    [TestMethod]
    public async Task Only_casks_or_no_brewfile_plans_nothing_and_runs_nothing()
    {
        var transport = CleanDebian();

        (await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Ghostty, Xcode], null)).Should().BeNull();
        (await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Setting], null)).Should().BeNull();
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task On_macos_homebrew_is_step_ones_not_this()
    {
        var transport = new FakeTransport();

        (await Prerequisites.DetectLinuxHomebrewAsync(transport, transport.Target, [Ripgrep], null)).Should().BeNull();
    }

    [TestMethod]
    public async Task Homebrew_already_here_is_present()
    {
        var transport = new FakeTransport { Target = Linux }
            .Expect("/home/linuxbrew/.linuxbrew/bin/brew", ["--version"], Results.Ok("Homebrew 4.6.0\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var plan = await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Ripgrep], null);

        plan!.IsComplete.Should().BeTrue();
    }

    [TestMethod]
    public async Task On_linux_too_a_homebrew_this_user_cant_write_to_isnt_ok()
    {
        var transport = new FakeTransport { Target = Linux }
            .Expect("brew", ["--version"], Results.Ok("Homebrew 4.6.0\n"))
            .Expect("brew", ["--prefix"], Results.Ok("/home/linuxbrew/.linuxbrew\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Fail("", 1));

        var plan = await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Ripgrep], null);

        plan!.Items.Single().State.Should().Be(PrerequisiteState.CantInstall);
        plan.Items.Single().Detail.Should().Contain("sudo chown -R tester /home/linuxbrew/.linuxbrew");
    }

    [TestMethod]
    public async Task A_distro_the_docs_dont_list_is_explained_and_homebrew_waits_for_it()
    {
        var transport = CleanDebian().WithFile("/etc/os-release", "ID=gentoo\n");

        var plan = await Prerequisites.DetectLinuxHomebrewAsync(transport, Linux, [Ripgrep], null);

        plan!.Items.Should().OnlyContain(i => i.State == PrerequisiteState.CantInstall);
        plan.Items[0].Detail.Should().Contain("https://docs.brew.sh/Homebrew-on-Linux#requirements");
        plan.ToInstall.Should().BeEmpty();
    }

    [TestMethod]
    public void As_root_the_requirements_install_without_sudo()
    {
        Prerequisites.BrewTools("ID=fedora\n", ["make"], root: true).Install.Single().Shown
            .Should().Be("dnf group install -y development-tools && dnf install -y procps-ng curl file");
    }

    /// <summary>Through setup: --yes installs Homebrew on Linux for a formula, and never for a Brewfile of casks.</summary>
    [TestMethod]
    public async Task Setup_installs_homebrew_on_linux_only_for_a_brewfile_with_something_for_linux()
    {
        foreach (var (items, wanted) in new[] { (new[] { Ripgrep }, true), ([Ghostty], false), ([Setting], false) })
        {
            var transport = CleanDebian()
                .Expect(c => c.Interactive || c.Arguments.Contains(Prerequisites.HomebrewInstaller), Results.Ok())
                .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
                .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
                .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
                .Expect("/bin/sh", ["-c", "printf '%s' \"${SHELL:-}\""], Results.Ok("/bin/bash"));
            var workspace = new Workspace(Context(transport) with { Target = Linux }, items, [],
                checker: new Checker([new AllOk()]));

            await new SetupRun(transport, new YesHost()).MachineAsync(workspace, new SetupOptions(Yes: true));

            transport.Calls.Any(c => c.Arguments.Contains(Prerequisites.HomebrewInstaller))
                .Should().Be(wanted, $"for {string.Join(", ", items.Select(i => i.Id))}");
        }
    }

    private sealed class AllOk : IBackend
    {
        public string Name => "ok";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, ItemState.Ok, ""))]);
    }

    private sealed class YesHost : ISetupHost
    {
        public void Say(string text) { }

        public bool Confirm(string question) => throw new AssertFailedException($"--yes shouldn't ask: {question}");

        public string? Choose(string question, IReadOnlyList<string> choices) => null;

        public string? Path { get; set; } = "/usr/bin";

        public bool HasTerminal => false;
    }
}
