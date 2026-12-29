using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>Install mise from Settings: mise goes into the spec as a mise toolchain puts it there, then the fix of its one
/// item runs in the terminal, and mise is found again afterwards.</summary>
[TestClass]
public sealed class MiseInstallTests
{
    private const string Brewfile = "/repo/Brewfile";
    private const string PackageScript = "/repo/" + RepoSetup.PackageScriptName + ".sh.tmpl";

    private static RepoActions Build(FakeTransport transport, TargetOs os = TargetOs.MacOS) =>
        new(new Workspace(Context(transport, os), [], []));

    private static CheckContext Context(FakeTransport transport, TargetOs os = TargetOs.MacOS)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        return new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
    }

    /// <summary>The terminal apply of mise's Windows install script, the run after mise's config.</summary>
    private static bool MiseScriptApply(CommandRequest c) =>
        c.Interactive && c.Arguments.Contains("apply") && c.Arguments[^1].EndsWith("install-mise-tools.ps1", StringComparison.Ordinal);

    /// <summary>chezmoi is called as `chezmoi --source DIR --no-tty VERB …`; match on the verb.</summary>
    private static bool Chezmoi(CommandRequest c, params string[] verb) =>
        c.Arguments.Count >= 3 + verb.Length && c.Arguments.Skip(3).Take(verb.Length).SequenceEqual(verb);

    /// <summary>A repo drafted on a Mac: a spec, a Brewfile, and what chezmoi ignores. chezmoi knows no scripts yet.</summary>
    private static FakeTransport Repo() => new FakeTransport()
        .WithFile("/repo/hermitcrab.yaml", "items: []\n")
        .WithFile(Brewfile, "brew \"git\"\n")
        .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n")
        .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

    /// <summary>The same repo, with the Brewfile's install script that chezmoi has run before.</summary>
    private static FakeTransport WithBrewScript(FakeTransport transport) => transport
        .WithFile(PackageScript, RepoSetup.BrewScript)
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(RepoSetup.PackageScriptName + ".sh.tmpl\n"))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{\"entryState\":{\"/Users/t/.chezmoiscripts/install-packages.sh\":{}}}"));

    [TestMethod]
    public async Task On_a_mac_mise_goes_into_the_brewfile_exactly_as_adding_a_mise_toolchain_puts_it_there()
    {
        var viaToolchain = Repo();
        (await Build(viaToolchain).AddToolchainAsync("node", ToolchainInstaller.Mise, "24")).Problem.Should().BeNull();
        var transport = Repo();

        var result = await Build(transport).AddMiseAsync();

        result.Problem.Should().BeNull();
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"mise\"\n").And.Be(viaToolchain.Files[Brewfile]);
        transport.Files.Keys.Should().NotContain(k => k.Contains("mise-tools") || k.Contains("dot_config"), "a Mac needs only the Brewfile line");
        result.Summary.Should().Be("Added mise to the spec: Brewfile.");
    }

    [TestMethod]
    public async Task Mise_already_in_the_brewfile_isnt_added_again_and_the_offer_is_only_the_install()
    {
        var transport = WithBrewScript(Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"mise\"\n"));
        var before = transport.Files;

        var offer = await Build(transport).OfferMiseAsync();
        var result = await Build(transport).AddMiseAsync();

        offer.InSpec.Should().BeTrue();
        offer.Problem.Should().BeNull();
        result.Summary.Should().Be("mise is in the spec already.");
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task The_offer_names_the_file_the_line_and_the_commands_and_writes_nothing()
    {
        var transport = WithBrewScript(Repo());
        var before = transport.Files;

        var offer = await Build(transport).OfferMiseAsync();

        offer.Problem.Should().BeNull();
        offer.Additions.Should().Equal(new MiseAddition("Brewfile", "brew \"mise\""));
        offer.Commands.Should().Equal(
            "chezmoi --source /repo --no-tty state delete --bucket=entryState --key=/Users/t/.chezmoiscripts/install-packages.sh",
            "chezmoi --source /repo --no-tty apply --force /Users/t/.chezmoiscripts/install-packages.sh");
        transport.Files.Should().BeEquivalentTo(before);
    }

    /// <summary>A repo with no Brewfile gets one, with its install script, which chezmoi has never run: applying it is all.</summary>
    [TestMethod]
    public async Task With_no_brewfile_the_offer_adds_one_and_its_script_and_applies_that_script()
    {
        var transport = new FakeTransport()
            .WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

        var offer = await Build(transport).OfferMiseAsync();

        offer.Additions.Should().Equal(
            new MiseAddition("Brewfile", "brew \"mise\""),
            new MiseAddition(RepoSetup.PackageScriptName + ".sh.tmpl", "a new chezmoi script that installs it"),
            new MiseAddition(".chezmoiignore", "Brewfile"));
        offer.Commands.Should().Equal("chezmoi --source /repo --no-tty apply --force /Users/t/.chezmoiscripts/install-packages.sh");
    }

    /// <summary>jdx.mise's VC++ dependency fails inside winget configure, so on Windows mise's own script installs it, and
    /// that script renders only beside a mise config.</summary>
    [TestMethod]
    public async Task On_windows_mise_comes_from_its_own_script_with_a_config_to_render_beside_and_not_the_winget_configuration()
    {
        var configuration = RepoSetup.WingetConfiguration([("Git.Git", "winget")]);
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile("/repo\\configuration.dsc.yaml", configuration)
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

        var result = await Build(transport, TargetOs.Windows).AddMiseAsync();

        result.Problem.Should().BeNull();
        transport.Files["/repo\\configuration.dsc.yaml"].Should().Be(configuration);
        transport.Files["/repo\\dot_config\\mise\\config.toml"].Should().Be("[tools]\n");
        transport.Files[$"/repo\\{RepoSetup.MiseScriptName.Replace('/', '\\')}.ps1.tmpl"]
            .Should().Contain("winget install --id jdx.mise -e --source winget");

        var again = await Build(transport, TargetOs.Windows).AddMiseAsync();
        again.Summary.Should().Be("mise is in the spec already.");
    }

    [TestMethod]
    public async Task On_windows_a_mise_config_on_the_machine_but_not_in_the_repo_is_refused()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile("/Users/t\\.config\\mise\\config.toml", "[tools]\nnode = \"22\"\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
        var before = transport.Files;

        (await Build(transport, TargetOs.Windows).OfferMiseAsync()).Problem.Should().StartWith("~/.config/mise/config.toml is on this machine but not in the spec repo.");
        transport.Files.Should().BeEquivalentTo(before);
    }

    /// <summary>A new Windows machine has no ~/.config/mise, and chezmoi doesn't create a missing parent of a target it's
    /// named: the apply failed with "open C:/Users/…/.config/mise/config.toml: The system cannot find the path
    /// specified". The offer shows the folders being made, as the fix it runs makes them; with the folder there, it's the
    /// plain apply.</summary>
    [TestMethod]
    [DataRow(false, "apply --force --recursive=false /Users/t\\.config /Users/t\\.config\\mise /Users/t\\.config\\mise\\config.toml")]
    [DataRow(true, "apply --force /Users/t\\.config\\mise\\config.toml")]
    public async Task On_windows_the_offer_makes_mises_config_folder_when_the_home_folder_lacks_it(bool there, string config)
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
        if (there)
        {
            transport.WithFolder("/Users/t\\.config\\mise");
        }

        var offer = await Build(transport, TargetOs.Windows).OfferMiseAsync();

        offer.Problem.Should().BeNull();
        offer.Commands.Should().Equal(
            $"chezmoi --source /repo --no-tty {config}",
            "chezmoi --source /repo --no-tty apply --force /Users/t\\.chezmoiscripts\\install-mise-tools.ps1");
    }

    [TestMethod]
    public async Task On_windows_installing_mise_makes_its_configs_folder_and_shows_the_command_that_does()
    {
        var transport = WindowsRepo(RepoSetup.MiseWindowsScript)
            .Expect(c => c.Interactive && c.Arguments.Contains("apply"), Results.Ok())
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted())
            .Expect(c => c.Executable == "powershell", Results.Ok("C:\\Windows\n"));
        var said = new List<string>();

        await MiseInstall.InstallAsync(Context(transport, TargetOs.Windows), said.Add);

        // The config first, in its own run: named together, chezmoi ran the after_ script first (path order), and mise
        // installed nothing from a config that wasn't there yet.
        transport.Calls.Where(c => c.Interactive).Select(c => c.Arguments).Should().BeEquivalentTo(new[]
        {
            new[] { "--source", "/repo", "apply", "--force", "--recursive=false", "/Users/t\\.config", "/Users/t\\.config\\mise", "/Users/t\\.config\\mise\\config.toml" },
            ["--source", "/repo", "apply", "--force", "/Users/t\\.chezmoiscripts\\install-mise-tools.ps1"],
        }, o => o.WithStrictOrdering());
        said.Should().Equal(
            "chezmoi --source /repo --no-tty apply --force --recursive=false /Users/t\\.config /Users/t\\.config\\mise /Users/t\\.config\\mise\\config.toml",
            "chezmoi --source /repo --no-tty apply --force /Users/t\\.chezmoiscripts\\install-mise-tools.ps1");
    }

    private static FakeTransport Installable(FakeTransport transport, CliResult apply) => WithBrewScript(transport)
        .Expect(c => Chezmoi(c, "state", "delete"), Results.Ok())
        .Expect(c => c.Interactive && c.Arguments.Contains("apply"), apply);

    [TestMethod]
    public async Task After_the_apply_mise_is_found_again_and_a_new_shell_finding_it_says_so()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Ok())
            .WithFile("/Users/t/.zshrc", "command -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\"\n")
            .Expect(c => c.Executable == "mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0 macos-arm64\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1] == "command -v mise", Results.Ok("/opt/homebrew/bin/mise\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("-l -i -c"), Results.Ok("/opt/homebrew/bin/mise\n"));
        var said = new List<string>();

        var outcome = await MiseInstall.InstallAsync(Context(transport), said.Add);

        outcome.Ok.Should().BeTrue();
        outcome.Mise.Should().Be(new BackendStatus("mise", true, "2026.12.0", "/opt/homebrew/bin/mise"));
        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, and its row in Settings is on.");
        said.Should().HaveCount(2).And.Contain(c => c.EndsWith("apply --force /Users/t/.chezmoiscripts/install-packages.sh"));
        var calls = transport.Calls.ToList();
        calls.FindIndex(c => c.Interactive).Should().BeLessThan(calls.FindIndex(c => c.Arguments is ["--version"]), "mise is probed after the apply");
        calls.Single(c => c.Interactive).Arguments.Should().NotContain("--no-tty", "the terminal is the person's, so a prompt reaches them");
    }

    [TestMethod]
    public async Task Mise_found_off_a_new_shells_path_says_where_it_is_and_what_the_profile_needs()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Ok())
            .Expect(c => c.Executable == "/opt/homebrew/bin/mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Arguments is ["--version"] && c.Executable.EndsWith("mise"), Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("-l -i -c"), Results.Fail("", 1))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("SHELL:-"), Results.Ok("/bin/zsh"));

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Ok.Should().BeTrue();
        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, but a new shell won't find it yet. Add to ~/.zshrc: " +
            "[ -x /opt/homebrew/bin/brew ] && eval \"$(/opt/homebrew/bin/brew shellenv)\"  then  command -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\". Then open a new shell.");
    }

    /// <summary>mise on PATH isn't mise activated: its tools are on PATH only where the profile activates it.</summary>
    [TestMethod]
    public async Task Mise_on_path_in_a_profile_that_doesnt_activate_it_gets_the_activation_line()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Ok())
            .WithFile("/Users/t/.zshrc", "export EDITOR=vim\n")
            .Expect(c => c.Executable == "mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1] == "command -v mise", Results.Ok("/opt/homebrew/bin/mise\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("-l -i -c"), Results.Ok("/opt/homebrew/bin/mise\n"));

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, and its row in Settings is on. For the tools it installs to be on PATH, add to ~/.zshrc: " +
            "command -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\".");
    }

    /// <summary>A profile shared with machines that lack mise mustn't put ~/.local/bin ahead of the system's there: the
    /// PATH line is behind a test that mise is in it, as ShellLine's lines are.</summary>
    [TestMethod]
    public async Task The_path_line_for_a_folder_off_path_only_takes_effect_where_mise_is()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Ok())
            .Expect(c => c.Executable == "/Users/t/.local/bin/mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Arguments is ["--version"] && c.Executable.EndsWith("mise"), Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("-l -i -c"), Results.Fail("", 1))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("SHELL:-"), Results.Ok("/bin/bash"));

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /Users/t/.local/bin/mise, but a new shell won't find it yet. Add to ~/.bashrc: " +
            "[ -x \"$HOME/.local/bin/mise\" ] && export PATH=\"$HOME/.local/bin:$PATH\"  then  command -v mise >/dev/null 2>&1 && eval \"$(mise activate bash)\". Then open a new shell.");
    }

    /// <summary>winget writes its Links folder to the PATH in the registry, which this process, started before, doesn't
    /// have: mise is looked for on the PATH read afresh, as the prerequisites do for chezmoi.</summary>
    [TestMethod]
    public async Task On_windows_mise_is_found_on_the_path_read_again_from_the_registry()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .WithFile($"/repo\\{RepoSetup.MiseScriptName.Replace('/', '\\')}.ps1.tmpl", RepoSetup.MiseWindowsScript)
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(RepoSetup.MiseScriptName + ".ps1.tmpl\n"))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{}"))
            .Expect(c => c.Interactive && c.Arguments.Contains("apply"), Results.Ok())
            .Expect(c => c.Executable == "C:\\Tools\\mise\\mise.exe" && c.Arguments is ["--version"], Results.Ok("2026.12.0 windows-x64\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted())
            .Expect(c => c.Executable == "powershell" && c.Arguments.Any(a => a.Contains("GetEnvironmentVariable('Path','Machine')")), Results.Ok("C:\\Windows;C:\\Tools\\mise\n"))
            .Expect(c => c.Executable == "powershell.exe", Results.Ok("C:\\Windows;C:\\Tools\\mise"));

        var outcome = await MiseInstall.InstallAsync(Context(transport, TargetOs.Windows));

        outcome.Ok.Should().BeTrue();
        outcome.Mise.Should().Be(new BackendStatus("mise", true, "2026.12.0", "C:\\Tools\\mise\\mise.exe"));
        transport.Calls.Should().Contain(c => c.Executable == "/Users/t\\AppData\\Local\\Microsoft\\WinGet\\Links\\mise.exe", "WinGet's Links folder is looked in first");
    }

    [TestMethod]
    public async Task On_windows_an_encrypted_mise_config_is_refused_so_the_script_is_never_a_silent_no_op()
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo\\dot_config\\mise\\encrypted_config.toml.age\n"));
        var before = transport.Files;

        var offer = await Build(transport, TargetOs.Windows).OfferMiseAsync();
        var added = await Build(transport, TargetOs.Windows).AddMiseAsync();

        offer.Problem.Should().StartWith("mise's config is encrypted in the spec repo");
        added.Problem.Should().Be(offer.Problem);
        transport.Files.Should().BeEquivalentTo(before, "no script that would render empty is written");
    }

    /// <summary>A Brewfile no script runs would list mise and install nothing: it gets the script a new Brewfile gets.</summary>
    [TestMethod]
    public async Task A_brewfile_no_script_runs_gets_the_brewfile_script_and_the_command_applies_it()
    {
        var transport = Repo()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(""))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{}"));

        var offer = await Build(transport).OfferMiseAsync();

        offer.Problem.Should().BeNull();
        offer.Additions.Should().Equal(
            new MiseAddition("Brewfile", "brew \"mise\""),
            new MiseAddition(RepoSetup.PackageScriptName + ".sh.tmpl", "a new chezmoi script that installs it"));
        offer.Commands.Should().Equal("chezmoi --source /repo --no-tty apply --force /Users/t/.chezmoiscripts/install-packages.sh");
    }

    /// <summary>zsh's lines don't work in fish, so a shell HermitCrab has no lines for gets where mise is and mise's docs.</summary>
    [TestMethod]
    public async Task In_a_shell_without_known_lines_it_says_where_mise_is_and_points_to_mises_docs()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Ok())
            .Expect(c => c.Executable == "/opt/homebrew/bin/mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Arguments is ["--version"] && c.Executable.EndsWith("mise"), Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("-l -i -c"), Results.Fail("", 1))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("SHELL:-"), Results.Ok("/opt/homebrew/bin/fish"));

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, but a new shell won't find it yet. " +
            "Put /opt/homebrew/bin on PATH and activate mise in fish's profile, as https://mise.jdx.dev/getting-started.html says for your shell.");
    }

    private const string WindowsScript = "/repo\\.chezmoiscripts\\run_onchange_after_install-mise-tools.ps1.tmpl";

    /// <summary>A Windows repo with mise in it: its config, and its install scripts, the Windows one as
    /// <paramref name="script"/>, which chezmoi knows and has never run.</summary>
    private static FakeTransport WindowsRepo(string script) => new FakeTransport()
        .WithFile("/repo\\hermitcrab.yaml", "items: []\n")
        .WithFile("/repo\\dot_config\\mise\\config.toml", "[tools]\n")
        .WithFile("/repo\\.chezmoiscripts\\run_onchange_after_install-mise-tools.sh.tmpl", RepoSetup.MiseScript)
        .WithFile(WindowsScript, script)
        .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"))
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(RepoSetup.MiseScriptName + ".ps1.tmpl\n"))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{}"));

    /// <summary>An earlier HermitCrab's script, exactly, is HermitCrab's: installing mise replaces it with the current one,
    /// left uncommitted, and says so. A Windows checkout's CRLF doesn't make it someone else's.</summary>
    [TestMethod]
    [DataRow(nameof(OlderMiseScripts.LinksOnly), false)]
    [DataRow(nameof(OlderMiseScripts.LinksOnly), true)]
    [DataRow(nameof(OlderMiseScripts.BeforeWingetInstall), false)]
    public async Task On_windows_an_earlier_hermitcrabs_mise_script_is_replaced_with_the_current_one(string older, bool crlf)
    {
        var text = (string)typeof(OlderMiseScripts).GetField(older)!.GetValue(null)!;
        var transport = WindowsRepo(crlf ? text.Replace("\n", "\r\n") : text);

        var offer = await Build(transport, TargetOs.Windows).OfferMiseAsync();
        transport.Files[WindowsScript].Should().NotBe(RepoSetup.Lf(RepoSetup.MiseWindowsScript), "the offer writes nothing");
        var added = await Build(transport, TargetOs.Windows).AddMiseAsync();

        offer.Problem.Should().BeNull();
        offer.InSpec.Should().BeFalse("Settings › mise › i writes the script before it runs it");
        offer.Additions.Should().Equal(new MiseAddition(RepoSetup.MiseScriptName + ".ps1.tmpl",
            "an earlier HermitCrab's script; the current one also finds mise where WinGet puts it without an administrator", Replaces: true));
        transport.Files[WindowsScript].Should().Be(RepoSetup.Lf(RepoSetup.MiseWindowsScript));
        added.Summary.Should().Be($"Replaced {RepoSetup.MiseScriptName}.ps1.tmpl, an earlier HermitCrab's script; the current one also finds mise " +
            "where WinGet puts it without an administrator. It isn't committed: save the repo to keep it.");
        transport.Calls.Should().NotContain(c => c.Executable == "git", "nothing is committed");
        (await Build(transport, TargetOs.Windows).AddMiseAsync()).Summary.Should().Be("mise is in the spec already.");
    }

    /// <summary>A script a person changed is theirs, however little: it's left as it is, and nothing is offered for it.</summary>
    [TestMethod]
    public async Task On_windows_a_mise_script_a_person_changed_is_left_as_it_is()
    {
        var changed = OlderMiseScripts.LinksOnly.Replace("mise install\n", "mise install --yes\n", StringComparison.Ordinal);
        var transport = WindowsRepo(changed);

        var offer = await Build(transport, TargetOs.Windows).OfferMiseAsync();
        var added = await Build(transport, TargetOs.Windows).AddMiseAsync();

        offer.InSpec.Should().BeTrue();
        added.Summary.Should().Be("mise is in the spec already.");
        transport.Files[WindowsScript].Should().Be(changed);
        RepoSetup.IsEarlierMiseWindowsScript(RepoSetup.MiseWindowsScript).Should().BeFalse("the current script is no earlier one");
    }

    /// <summary>Windows where WinGet put mise in its package's folder and that folder on the registry's PATH. The apply's
    /// script, with only chezmoi's PATH, couldn't find it (an earlier script, or one a person changed); a new shell's PATH
    /// finds it at <c>C:\Tools\mise</c>. <paramref name="retry"/> answers the script's apply that has that PATH; mise's
    /// config, applied first in a run of its own, is written each time.</summary>
    private static FakeTransport MiseInPackageFolder(CliResult retry) => WindowsRepo(OlderMiseScripts.LinksOnly + "# mine\n")
        .Expect(c => MiseScriptApply(c) && c.Environment is { } env
            && env.TryGetValue("PATH", out var path) && path == "C:\\Windows;C:\\Tools\\mise", retry)
        .Expect(MiseScriptApply, Results.Fail("", 1))
        .Expect(c => c.Interactive && c.Arguments.Contains("apply"), Results.Ok())
        .Expect(c => c.Executable == "C:\\Tools\\mise\\mise.exe" && c.Arguments is ["--version"], Results.Ok("2026.12.0 windows-x64\n"))
        .Expect(c => c.Arguments is ["--version"], Results.NotStarted())
        .Expect(c => c.Executable == "powershell" && c.Arguments.Any(a => a.Contains("GetEnvironmentVariable('Path','Machine')")), Results.Ok("C:\\Windows;C:\\Tools\\mise\n"))
        .Expect(c => c.Executable == "powershell.exe", Results.Ok("C:\\Windows;C:\\Tools\\mise"));

    [TestMethod]
    public async Task On_windows_a_failed_apply_with_mise_now_on_a_new_shells_path_runs_once_more_with_that_path()
    {
        var transport = MiseInPackageFolder(Results.Ok());
        var said = new List<string>();

        var outcome = await MiseInstall.InstallAsync(Context(transport, TargetOs.Windows), said.Add);

        var applies = transport.Calls.Where(c => c.Interactive).ToList();
        applies.Should().HaveCount(4, "mise's config, then its script, twice");
        applies.Select(MiseScriptApply).Should().Equal(false, true, false, true);
        applies.Take(2).Should().OnlyContain(c => c.Environment == null, "the first apply has chezmoi's own PATH");
        applies.Skip(2).Should().OnlyContain(c => c.Environment!["PATH"] == "C:\\Windows;C:\\Tools\\mise");
        said.Should().HaveCount(4, "each apply is shown before it runs").And.Contain(c => c.EndsWith("apply --force /Users/t\\.chezmoiscripts\\install-mise-tools.ps1"));
        said[1].Should().EndWith("install-mise-tools.ps1", "shown in the order it runs: the config, then the script");
        said.Skip(2).Should().Equal(said.Take(2));
        outcome.Ok.Should().BeTrue();
        outcome.Summary.Should().StartWith("mise 2026.12.0 is installed at C:\\Tools\\mise\\mise.exe")
            .And.EndWith(" chezmoi apply ran twice: the first time, its script couldn't find mise on the PATH it started with.");
    }

    /// <summary>Once only: a second failure, with mise found, is mise's tools failing, and says that rather than that mise
    /// wasn't installed.</summary>
    [TestMethod]
    public async Task On_windows_the_apply_runs_once_more_at_most_and_mise_there_with_its_tools_failing_says_so()
    {
        var transport = MiseInPackageFolder(Results.Fail("", 1));

        var outcome = await MiseInstall.InstallAsync(Context(transport, TargetOs.Windows));

        transport.Calls.Count(MiseScriptApply).Should().Be(2);
        outcome.Ok.Should().BeFalse();
        outcome.Mise.Found.Should().BeTrue();
        outcome.Summary.Should().Be("mise 2026.12.0 is installed at C:\\Tools\\mise\\mise.exe, but installing the tools in its config failed: " +
            "chezmoi apply failed (exit code 1); what it said is above. Settings › mise › i runs it again.");
    }

    /// <summary>mise found where the apply's script could already see it: its tools failed, and running it again wouldn't help.</summary>
    [TestMethod]
    public async Task On_windows_mise_found_off_the_new_shells_path_isnt_applied_again()
    {
        var transport = WindowsRepo(RepoSetup.MiseWindowsScript)
            .Expect(MiseScriptApply, Results.Fail("", 1))
            .Expect(c => c.Interactive && c.Arguments.Contains("apply"), Results.Ok())
            .Expect(c => c.Executable == "/Users/t\\AppData\\Local\\Microsoft\\WinGet\\Links\\mise.exe" && c.Arguments is ["--version"], Results.Ok("2026.12.0 windows-x64\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted())
            .Expect(c => c.Executable == "powershell", Results.Ok("C:\\Windows\n"));

        var outcome = await MiseInstall.InstallAsync(Context(transport, TargetOs.Windows));

        transport.Calls.Count(MiseScriptApply).Should().Be(1);
        outcome.Summary.Should().StartWith("mise 2026.12.0 is installed at /Users/t\\AppData\\Local\\Microsoft\\WinGet\\Links\\mise.exe, but installing the tools in its config failed:");
    }

    [TestMethod]
    public async Task On_a_mac_mise_there_after_a_failed_apply_says_its_there_and_that_the_apply_failed()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Fail("", 1))
            .Expect(c => c.Executable == "/opt/homebrew/bin/mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().Be("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, but chezmoi apply failed (exit code 1); what it said is above. Settings › mise › i runs it again.");
        transport.Calls.Count(c => c.Interactive).Should().Be(1, "only Windows reads PATH again");
    }

    [TestMethod]
    public async Task With_nothing_to_run_and_mise_there_it_doesnt_say_mise_wasnt_installed()
    {
        var transport = Repo()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(""))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{}"))
            .Expect(c => c.Executable == "/opt/homebrew/bin/mise" && c.Arguments is ["--version"], Results.Ok("2026.12.0\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Summary.Should().StartWith("mise 2026.12.0 is installed at /opt/homebrew/bin/mise, but nothing was run. ").And.NotContain("wasn't installed");
    }

    [TestMethod]
    public async Task A_failed_apply_says_so_and_still_probes()
    {
        var transport = Installable(Repo().WithFile(Brewfile, "brew \"mise\"\n"), Results.Fail("", 1))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var outcome = await MiseInstall.InstallAsync(Context(transport));

        outcome.Ok.Should().BeFalse();
        outcome.Mise.Found.Should().BeFalse();
        outcome.Summary.Should().Be("mise wasn't installed: chezmoi apply failed (exit code 1); what it said is above. It's in the spec, so Settings › mise › i tries again.");
    }
}
