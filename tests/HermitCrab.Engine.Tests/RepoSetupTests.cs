using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>From nothing to a spec repo: cloning one, or drafting one from what's on the machine.</summary>
[TestClass]
public sealed class RepoSetupTests
{
    private const string Source = "/Users/tester/.local/share/chezmoi";
    private const string Dump = "tap \"homebrew/core\"\nbrew \"git\"\ncask \"ghostty\"\n";

    private static FakeTransport Machine()
    {
        var transport = new FakeTransport()
            .WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok(Dump));
        transport.Target = transport.Target with { HomeDirectory = "/Users/tester" };
        return transport;
    }

    private static Task<SetupResult> Draft(FakeTransport transport) =>
        RepoSetup.CreateFromMachineAsync(transport, transport.Target, Source);

    [TestMethod]
    public async Task Clone_runs_chezmoi_init_on_the_source_and_never_applies()
    {
        var transport = Machine();

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "  octocat ");

        result.Ok.Should().BeTrue();
        transport.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().Equal("--source", Source, "--no-tty", "init", "--", "octocat");
    }

    /// <summary>The <c>--</c> matters: without it, what's typed here could be taken as one of chezmoi's own flags.</summary>
    [TestMethod]
    public async Task A_repo_that_looks_like_a_flag_stays_an_argument()
    {
        var transport = Machine();

        await RepoSetup.CloneAsync(transport, transport.Target, Source, "--apply");

        transport.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().ContainInOrder("--", "--apply");
    }

    [TestMethod]
    public async Task A_clone_that_fails_says_why_in_chezmois_words()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("init"), Results.Fail("fatal: repository not found\nmore"));

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "nobody");

        result.Problem.Should().Be("fatal: repository not found");
    }

    [TestMethod]
    public async Task An_empty_repo_name_runs_nothing()
    {
        var transport = Machine();

        (await RepoSetup.CloneAsync(transport, transport.Target, Source, "   ")).Ok.Should().BeFalse();

        transport.Calls.Should().BeEmpty();
    }

    /// <summary>A private repo clones over HTTPS with gh's sign-in, given to chezmoi's git for that one command: no
    /// prompt, and nothing written to ~/.gitconfig.</summary>
    [TestMethod]
    [DataRow("octocat")]
    [DataRow("octocat/dotfiles")]
    [DataRow("https://github.com/octocat/dotfiles.git")]
    public async Task A_github_clone_uses_ghs_sign_in_through_the_environment(string repo)
    {
        var transport = Machine().Expect("gh", ["api", "user"], Results.Ok("""{"login":"octocat","id":1}"""));

        (await RepoSetup.CloneAsync(transport, transport.Target, Source, repo)).Ok.Should().BeTrue();

        var init = transport.Calls.Single(c => c.Arguments.Contains("init"));
        init.Environment!["GIT_CONFIG_COUNT"].Should().Be("2");
        init.Environment!["GIT_CONFIG_VALUE_1"].Should().Be("!gh auth git-credential");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("setup-git") || c.Arguments.Contains("--global"));
    }

    [TestMethod]
    public async Task A_clone_without_a_github_sign_in_leaves_gits_helpers_alone()
    {
        var transport = Machine().Expect("gh", ["api", "user"], Results.Fail("not logged in"));

        await RepoSetup.CloneAsync(transport, transport.Target, Source, "octocat");

        transport.Calls.Single(c => c.Arguments.Contains("init")).Environment.Should().BeNull();
    }

    [TestMethod]
    [DataRow("git@github.com:octocat/dotfiles.git")]
    [DataRow("https://gitlab.com/octocat/dotfiles.git")]
    [DataRow("/Users/tester/dotfiles")]
    public async Task A_clone_from_elsewhere_doesnt_ask_gh(string repo)
    {
        var transport = Machine();

        await RepoSetup.CloneAsync(transport, transport.Target, Source, repo);

        transport.Calls.Should().NotContain(c => c.Executable.EndsWith("gh", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task The_draft_holds_the_packages_a_fix_needs_and_chezmoi_ignores_its_files()
    {
        var transport = Machine();

        var result = await Draft(transport);

        result.Ok.Should().BeTrue();
        result.Summary.Should().Be("Drafted from this machine, as the standard profile: 2 package(s).");
        transport.Files[$"{Source}/Brewfile.standard"].Should().Be(Dump);
        BrewfileParser.Parse(transport.Files[$"{Source}/Brewfile.standard"]).Entries.Should().HaveCount(2);
        transport.Files.Should().NotContainKey($"{Source}/Brewfile", "a profile added later starts with only what's shared");
        transport.Files[$"{Source}/.chezmoiignore"].Should().Be("hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nBrewfile.*\nconfiguration.*.dsc.yaml\nfleet/**\nfonts/**\n");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"].Should().Contain("brew bundle", "what the fixer looks for");
        SpecLoader.Parse(transport.Files[$"{Source}/hermitcrab.yaml"]).Diagnostics.Should().BeEmpty();
    }

    /// <summary>The draft writes each file LF, whatever line endings its text came with. Its scripts are raw string
    /// literals, CRLF in a build from a Windows checkout, and a Mac or Linux can't run <c>#!/bin/sh</c> and a carriage
    /// return: the CRLF scan here goes through the same writer.</summary>
    [TestMethod]
    public async Task A_draft_is_written_lf_even_from_crlf_text()
    {
        var transport = new FakeTransport().WithChezmoiProfiles();

        await RepoSetup.WriteDraftAsync(transport, transport.Target, Source,
            new MachineScan("brew \"git\"\r\ncask \"ghostty\"\r\n", "properties:\r\n  configurationVersion: 0.2.0\r\n", [], 2, MiseTools: 1));

        var drafted = transport.Files.Where(f => f.Key.StartsWith(Source, StringComparison.Ordinal)).ToList();
        drafted.Should().HaveCountGreaterThan(5).And.OnlyContain(f => !f.Value.Contains('\r'));
        transport.Files[$"{Source}/Brewfile.standard"].Should().Be("brew \"git\"\ncask \"ghostty\"\n");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"].Should().Be(RepoSetup.BrewScript).And.StartWith("{{ if ne .chezmoi.os \"windows\" -}}\n#!/bin/sh\n");
    }

    [TestMethod]
    public async Task A_scan_doesnt_update_homebrew()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Single(c => c.Arguments.Contains("bundle")).Environment!["HOMEBREW_NO_AUTO_UPDATE"].Should().Be("1");
    }

    /// <summary>Found trying preview.20 in tmux over SSH: the dump asks <c>brew services</c>, which won't run under tmux
    /// when the clipboard doesn't work, and the draft stopped there. Outside tmux it answers [] and the draft goes on.</summary>
    [TestMethod]
    public async Task A_scan_runs_homebrew_as_if_outside_tmux()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Single(c => c.Arguments.Contains("bundle")).RemovedEnvironment.Should().BeEquivalentTo("TMUX", "HOMEBREW_TMUX");
    }

    /// <summary>What that Mac printed: the dump keeps only the stdout of the brew it runs, so that brew's own Error line
    /// comes first, and the dump's own ends "Here's the output:" with nothing after it.</summary>
    [TestMethod]
    public async Task A_homebrew_that_fails_running_another_brew_gives_that_brews_reason()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Fail("""
                Usage: brew services [subcommand]
                Error: Invalid usage: `brew services` cannot run under tmux!
                Error: Failure while executing; `/opt/homebrew/bin/brew services list --json` exited with 1. Here's the output:

                """));

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, "/repo");

        result.Problem.Should().Be("Homebrew couldn't list what's installed: Invalid usage: `brew services` cannot run under tmux!");
    }

    /// <summary>A dotfile can hold secrets, so the draft names it and never copies it.</summary>
    [TestMethod]
    public async Task Dotfiles_found_are_named_for_the_user_to_add_and_their_contents_stay_out()
    {
        var transport = Machine().WithFile("/Users/tester/.zshrc", "export TOKEN=hunter2\n");

        var result = await Draft(transport);

        result.Summary.Should().EndWith("Found 1 dotfile(s) you can add.");
        transport.Files[$"{Source}/hermitcrab.yaml"].Should().Contain("#   chezmoi add ~/.zshrc");
        transport.Files.Where(f => f.Key.StartsWith(Source, StringComparison.Ordinal)).Should().NotContain(f => f.Value.Contains("hunter2"));
    }

    [TestMethod]
    public async Task A_file_already_there_is_left_alone()
    {
        var transport = Machine().WithFile($"{Source}/Brewfile.standard", "brew \"mine\"\n");

        await Draft(transport);

        transport.Files[$"{Source}/Brewfile.standard"].Should().Be("brew \"mine\"\n");
    }

    [TestMethod]
    public async Task It_never_applies_or_commits()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("commit") || c.Executable == "git");
    }

    /// <summary>Found on a real run: a plain dump also asks cargo and friends, and a broken one fails the lot.</summary>
    [TestMethod]
    public async Task A_scan_asks_homebrew_only_for_what_hermitcrab_reads()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Single(c => c.Arguments.Contains("bundle")).Arguments.Should().Equal("bundle", "dump", "--file=-", "--formula", "--cask", "--tap", "--mas");
    }

    /// <summary>Also from a real run: a failed scan read as "no packages", and said so.</summary>
    [TestMethod]
    public async Task A_homebrew_that_fails_stops_the_draft_with_its_own_error_and_creates_nothing()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Fail("==> Downloading\nWarning: stale\nError: Failure while executing\nmore\n"));

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, "/repo");

        result.Problem.Should().Be("Homebrew couldn't list what's installed: Failure while executing");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("init"));
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task With_no_package_manager_the_spec_is_still_written()
    {
        var transport = new FakeTransport()
            .WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.NotStarted());

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, "/repo");

        result.Ok.Should().BeTrue();
        transport.Files.Should().ContainKey("/repo/hermitcrab.yaml").And.NotContainKey("/repo/Brewfile").And.NotContainKey("/repo/Brewfile.standard");
    }

    private const string WingetExport = """
        { "Sources": [ { "SourceDetails": { "Name": "winget" }, "Packages": [
          { "PackageIdentifier": "Git.Git" }, { "PackageIdentifier": "jqlang.jq" } ] } ] }
        """;

    [TestMethod]
    public void A_winget_export_becomes_a_configuration_the_catalog_can_read()
    {
        var yaml = RepoSetup.WingetConfiguration(RepoSetup.ParseWingetExport(WingetExport));

        var parsed = WingetConfigurationParser.Parse(yaml);

        parsed.Diagnostics.Should().BeEmpty();
        parsed.ToNativeSource("configuration.dsc.yaml").Entries.Select(e => e.Id).Should().Equal("Git.Git", "jqlang.jq");
    }

    [TestMethod]
    public async Task On_windows_it_asks_winget_and_writes_the_configuration_and_its_script()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\t", TempDirectory = @"C:\t" };
        transport.WithChezmoiProfiles(configFile: @"C:\Users\t\.config\chezmoi\chezmoi.toml")
            .Expect(c => c.Executable == "winget", c =>
            {
                transport.WithFile(c.Arguments[2], WingetExport);
                return Results.Ok();
            });

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, @"C:\src");

        result.Summary.Should().Be("Drafted from this machine, as the standard profile: 2 package(s).");
        transport.Files[@"C:\src\configuration.standard.dsc.yaml"].Should().Contain("id: Git.Git");
        transport.Files.Should().NotContainKey(@"C:\src\configuration.dsc.yaml", "a profile added later starts with only what's shared");
        transport.Files.Keys.Should().Contain(k => k.EndsWith("run_onchange_before_install-packages.ps1.tmpl", StringComparison.Ordinal));
        transport.Files.Keys.Should().NotContain(k => k.Contains("hermitcrab-export"), "the export is a temporary file");
    }

    [TestMethod]
    public void The_recorded_export_drafts_what_was_chosen_and_leaves_out_parts_of_windows()
    {
        var (chosen, parts) = RepoSetup.WithoutWindowsParts(RepoSetup.ParseWingetExport(Fixture.Read("winget/export.json")));

        chosen.Select(p => p.Id).Should().Equal(
            "Git.Git", "GitHub.cli", "Microsoft.PowerShell", "Tailscale.Tailscale", "Microsoft.DotNet.SDK.10",
            "Microsoft.DotNet.Native.Runtime", "Microsoft.WindowsTerminal");
        parts.Should().Equal(
            "Microsoft.Edge", "Microsoft.EdgeWebView2Runtime", "Microsoft.AppInstaller", "Microsoft.UI.Xaml.2.8",
            "Microsoft.VCLibs.Desktop.14", "Microsoft.VCLibs.14", "Microsoft.WindowsAppRuntime.1.8", "Microsoft.WindowsAppRuntime.2");
    }

    [TestMethod]
    [DataRow("Microsoft.VCLibs.140.00.UWPDesktop", true, "a family, whatever its version")]
    [DataRow("microsoft.windowsappruntime.1.6", true, "ids are case-insensitive")]
    [DataRow("Microsoft.UI.Xaml.2.7", true, "")]
    [DataRow("Microsoft.EDGE", true, "")]
    [DataRow("Microsoft.Edge.Beta", false, "Edge's other channels are installed on purpose")]
    [DataRow("Microsoft.VCRedist.2015+.x64", false, "a Visual C++ redistributable is installed on purpose")]
    [DataRow("Microsoft.DotNet.Runtime.8", false, "")]
    [DataRow("Microsoft.DotNet.SDK.10", false, "")]
    [DataRow("Microsoft.PowerShell", false, "")]
    [DataRow("Microsoft.WindowsTerminal", false, "")]
    [DataRow("Microsoft.VCLibsExtra", false, "a family is the id and a dot")]
    public void Only_the_listed_parts_of_windows_are_left_out(string id, bool left, string because) =>
        RepoSetup.IsPartOfWindows(id).Should().Be(left, because);

    [TestMethod]
    public async Task A_windows_draft_leaves_out_parts_of_windows_and_says_so()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\t", TempDirectory = @"C:\t" };
        transport.WithChezmoiProfiles(configFile: @"C:\Users\t\.config\chezmoi\chezmoi.toml")
            .Expect(c => c.Executable == "winget", c =>
            {
                transport.WithFile(c.Arguments[2], Fixture.Read("winget/export.json"));
                return Results.Ok();
            });

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, @"C:\src");

        result.Summary.Should().Be("Drafted from this machine, as the standard profile: 7 package(s). Parts of Windows itself were left out.");
        var configuration = transport.Files[@"C:\src\configuration.standard.dsc.yaml"];
        configuration.Should().Contain("id: Microsoft.WindowsTerminal").And.Contain("id: Microsoft.DotNet.SDK.10");
        configuration.Should().NotContain("Microsoft.Edge").And.NotContain("VCLibs").And.NotContain("WindowsAppRuntime")
            .And.NotContain("UI.Xaml").And.NotContain("AppInstaller");
    }

    private const string Prompt = "Which profile is this machine";

    [TestMethod]
    public async Task A_draft_asks_once_which_profile_and_saves_this_machine_as_the_one_named()
    {
        var transport = Machine();

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, Source, profile: " minimal-dev ");

        result.Summary.Should().Be("Drafted from this machine, as the minimal-dev profile: 2 package(s).");
        var prompt = Profiles.ParsePrompt(transport.Files[$"{Source}/.chezmoi.toml.tmpl"], ".chezmoi.toml.tmpl")!;
        prompt.Choices.Should().Equal("minimal-dev");
        transport.Calls.Where(c => c.Arguments.Contains("init")).Select(c => string.Join(" ", c.Arguments)).Should().Equal(
            $"--source {Source} --no-tty init",
            $"--source {Source} --no-tty init --promptChoice {Prompt}=minimal-dev");
        transport.Files[$"{Source}/Brewfile.minimal-dev"].Should().Be(Dump, "the packages are this machine's, so they go in its profile's file");
        transport.Files.Should().NotContainKey($"{Source}/Brewfile");
    }

    [TestMethod]
    public async Task The_install_script_runs_the_shared_brewfile_and_the_machines_profiles()
    {
        var transport = Machine();

        await Draft(transport);

        var script = transport.Files[$"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"];
        script.Should().Contain("brew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile\" --no-upgrade")
            .And.Contain("brew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile.{{ .profile }}\" --no-upgrade")
            .And.Contain("{{ include (printf \"Brewfile.%s\" .profile) | sha256sum }}", "a change to the profile's file runs it again");
    }

    [TestMethod]
    public async Task A_profile_that_cant_name_a_file_stops_the_draft_before_anything_runs()
    {
        var transport = Machine();

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, Source, profile: "my laptop");

        result.Problem.Should().Be("my laptop can't be a profile: use letters, digits, dots, dashes and underscores.");
        transport.Calls.Should().BeEmpty();
    }

    /// <summary>Recorded with chezmoi 2.73.3: with no terminal it clones, then fails at the question with EOF.</summary>
    [TestMethod]
    public async Task A_clone_whose_repo_asks_for_a_profile_stops_there_and_offers_the_repos_profiles()
    {
        var transport = new FakeTransport();
        transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            transport.WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]));
            return Results.Fail($"{Prompt} (standard/minimal-dev)? chezmoi: template: chezmoi.toml:4:16: executing \"chezmoi.toml\" at <promptChoiceOnce . \"profile\" \"{Prompt}\" (list \"standard\" \"minimal-dev\")>: error calling promptChoiceOnce: EOF");
        });

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "octocat");

        result.Ok.Should().BeTrue();
        result.NeedsProfile.Should().BeTrue();
        result.ProfileChoices.Should().Equal("standard", "minimal-dev");
    }

    [TestMethod]
    public async Task A_clone_that_fails_at_another_question_says_so_in_chezmois_words()
    {
        var transport = new FakeTransport();
        transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            transport.WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard"]));
            return Results.Fail("chezmoi: template: chezmoi.toml:2:9: error calling promptStringOnce: EOF");
        });

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "octocat");

        result.NeedsProfile.Should().BeFalse();
        result.Problem.Should().Be("chezmoi: template: chezmoi.toml:2:9: error calling promptStringOnce: EOF");
    }

    /// <summary>chezmoi keys --promptChoice by the question's text, not the data key: `profile=…` is ignored (checked
    /// against chezmoi 2.73.3, which then fails with EOF).</summary>
    [TestMethod]
    public async Task Choosing_answers_the_repos_own_question_by_its_text()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", """{{ $p := promptChoiceOnce . "profile" "Work or home" (list "work" "home") }}""")
            .WithChezmoiProfiles();

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "home");

        result.Summary.Should().Be("This machine is the home profile. Nothing has been applied yet.");
        transport.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().Equal("--source", Source, "--no-tty", "init", "--promptChoice", "Work or home=home");
    }

    /// <summary>chezmoi takes any answer (2.73.3 saved `bogus` without a word), so HermitCrab checks it.</summary>
    [TestMethod]
    public async Task Only_a_profile_the_repo_offers_is_saved()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard"]))
            .Expect(c => c.Arguments.Contains("init"), Results.Ok());

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "bogus");

        result.Problem.Should().Be("bogus isn't one of the repo's profiles: standard.");
        transport.Calls.Should().BeEmpty();
    }

    /// <summary>The init fails at a template error (a value chezmoi can't render), or because a template needs
    /// 1Password: the first puts the template back, the second keeps the new name for choosing again afterwards.</summary>
    [TestMethod]
    [DataRow("chezmoi: template: chezmoi.toml:7: map has no entry for key \"email\"", false)]
    [DataRow("chezmoi: template: chezmoi.toml:9: error calling onepasswordRead: op://private/item/field", true)]
    public async Task A_new_profile_that_chezmoi_cant_save_is_taken_out_again_unless_1password_is_missing(string stderr, bool kept)
    {
        var template = Profiles.Template(["standard"]);
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", template)
            .Expect(c => c.Arguments.Contains("init"), Results.Fail(stderr));

        var result = await RepoSetup.AddProfileAsync(transport, transport.Target, Source, "work-laptop");

        result.Ok.Should().BeFalse();
        result.NeedsOnePassword.Should().Be(kept);
        Profiles.ParsePrompt(transport.Files[$"{Source}/.chezmoi.toml.tmpl"], ".chezmoi.toml.tmpl")!.Choices
            .Should().Equal(kept ? ["standard", "work-laptop"] : ["standard"]);
        if (!kept)
        {
            transport.Files[$"{Source}/.chezmoi.toml.tmpl"].Should().Be(template);
        }
    }

    /// <summary>Cancelled, or the transport failing, while chezmoi saves it: the new name is taken out again all the same.</summary>
    [TestMethod]
    public async Task A_new_profile_is_taken_out_again_when_saving_it_throws()
    {
        var template = Profiles.Template(["standard"]);
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", template)
            .Expect(c => c.Arguments.Contains("init"), _ => throw new OperationCanceledException());

        var add = () => RepoSetup.AddProfileAsync(transport, transport.Target, Source, "work-laptop");

        await add.Should().ThrowAsync<OperationCanceledException>();
        transport.Files[$"{Source}/.chezmoi.toml.tmpl"].Should().Be(template);
    }

    [TestMethod]
    public async Task A_new_profile_the_repo_has_already_is_just_chosen()
    {
        var template = Profiles.Template(["standard", "work"]);
        var transport = new FakeTransport().WithFile($"{Source}/.chezmoi.toml.tmpl", template).WithChezmoiProfiles();

        var result = await RepoSetup.AddProfileAsync(transport, transport.Target, Source, "work");

        result.Summary.Should().Be("This machine is the work profile. Nothing has been applied yet.");
        transport.Files[$"{Source}/.chezmoi.toml.tmpl"].Should().Be(template);
    }

    [TestMethod]
    public async Task A_question_chezmoi_cant_be_given_an_answer_for_is_refused()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", """{{ promptChoiceOnce . "profile" "Work, or home" (list "work" "home") }}""");

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "work");

        result.Problem.Should().StartWith("The question in .chezmoi.toml.tmpl has a comma or = in it");
        transport.Calls.Should().BeEmpty();
    }

    /// <summary>cubic on #13: an earlier choice question's EOF names that call, not the profile's, and offering
    /// profiles then would leave init failing at the unanswered one.</summary>
    [TestMethod]
    public async Task A_clone_stopped_at_another_choice_says_so_rather_than_offering_profiles()
    {
        var transport = new FakeTransport();
        transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            transport.WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard"]));
            return Results.Fail("Which shell (zsh/fish)? chezmoi: template: chezmoi.toml:2:9: executing \"chezmoi.toml\" at <promptChoiceOnce . \"shell\" \"Which shell\" (list \"zsh\" \"fish\")>: error calling promptChoiceOnce: EOF");
        });

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "octocat");

        result.NeedsProfile.Should().BeFalse();
        result.Problem.Should().Contain("<promptChoiceOnce . \"shell\"");
    }

    /// <summary>cubic on #13: --promptChoice splits on commas, so "a,b" would be read as a second pair.</summary>
    [TestMethod]
    public async Task A_listed_profile_chezmoi_cant_be_given_is_refused()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", """{{ promptChoiceOnce . "profile" "Profile" (list "a,b" "c") }}""")
            .Expect(c => c.Arguments.Contains("init"), Results.Ok());

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "a,b");

        result.Problem.Should().Be("a,b can't be a profile: use letters, digits, dots, dashes and underscores. Rename it in .chezmoi.toml.tmpl.");
        transport.Calls.Should().BeEmpty();
    }

    /// <summary>cubic on #13: chezmoi records a script that exits 0 as done, so a failed shared install followed by a
    /// working profile one must still fail, or the run_onchange_ script never runs again.</summary>
    [TestMethod]
    public void Either_install_failing_fails_the_script()
    {
        RepoSetup.BrewScript.Should().Contain("/Brewfile\" --no-upgrade || status=1")
            .And.Contain("/Brewfile.{{ .profile }}\" --no-upgrade || status=1")
            .And.Contain("exit $status");
        RepoSetup.WingetScript.Split("if ($LASTEXITCODE -ne 0) { $failed = $true }").Should().HaveCount(3, "checked after both");
        RepoSetup.WingetScript.Should().Contain("if ($failed) { exit 1 }");
    }

    private const string ConfigFile = "/Users/tester/.config/chezmoi/chezmoi.toml";

    /// <summary>Baz on #13, checked against chezmoi 2.73.3: with a profile already saved, init --promptChoice exits 0
    /// and keeps the old one. The answer is read back, and asked again with --prompt.</summary>
    [TestMethod]
    public async Task A_profile_chezmoi_kept_is_asked_again_and_read_back()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]))
            .WithChezmoiProfiles(saved: "standard");

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "minimal-dev");

        result.Summary.Should().Be("This machine is the minimal-dev profile. Nothing has been applied yet.");
        transport.Calls.Where(c => c.Arguments.Contains("init")).Select(c => string.Join(" ", c.Arguments.Skip(4))).Should().Equal(
            $"--promptChoice {Prompt}=minimal-dev",
            $"--prompt --promptChoice {Prompt}=minimal-dev");
    }

    [TestMethod]
    public async Task A_profile_chezmoi_wont_change_is_reported_not_claimed()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]))
            .Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect(c => c.Arguments.Contains("data"), Results.Ok("""{"profile":"standard"}"""));

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "minimal-dev");

        result.Problem.Should().Be("chezmoi kept this machine's profile as standard, not minimal-dev. Run chezmoi init --prompt in a terminal to change it.");
    }

    /// <summary>Baz on #13: init writes chezmoi's config from the new template, so a config of the user's own is moved
    /// aside first, and the summary says where. An earlier backup is never overwritten.</summary>
    [TestMethod]
    public async Task A_draft_sets_an_existing_chezmoi_config_aside_and_says_where()
    {
        var transport = Machine()
            .WithFile(ConfigFile, "[diff]\n    pager = \"less\"\n")
            .WithFile($"{ConfigFile}.before-hermitcrab", "an older backup\n");

        var result = await Draft(transport);

        result.Summary.Should().EndWith($" Your chezmoi config is now the repo's template; the one you had is at {ConfigFile}.before-hermitcrab-2.");
        transport.Files[$"{ConfigFile}.before-hermitcrab-2"].Should().Be("[diff]\n    pager = \"less\"\n");
        transport.Files[$"{ConfigFile}.before-hermitcrab"].Should().Be("an older backup\n");
        transport.Files.Should().NotContainKey(ConfigFile, "moved, so init writes the template's in its place");
    }

    [TestMethod]
    public async Task A_draft_with_no_chezmoi_config_yet_has_nothing_to_set_aside()
    {
        var transport = Machine();

        var result = await Draft(transport);

        result.Summary.Should().NotContain("chezmoi config");
        transport.Files.Keys.Should().NotContain(k => k.Contains("before-hermitcrab"));
    }

    /// <summary>Baz on #13: a token pasted into the URL stays out of what HermitCrab shows.</summary>
    [TestMethod]
    public async Task A_repo_urls_credentials_are_left_out_of_what_is_shown()
    {
        var transport = Machine();

        var cloned = await RepoSetup.CloneAsync(transport, transport.Target, Source, "https://me:ghp_secret@github.com/me/dots.git");
        var failed = await RepoSetup.CloneAsync(new FakeTransport().Expect(c => c.Arguments.Contains("init"), Results.Fail("")),
            transport.Target, Source, "https://me:ghp_secret@github.com/me/dots.git");

        cloned.Summary.Should().Be("Cloned https://github.com/me/dots.git. Nothing has been applied yet.");
        failed.Problem.Should().NotContain("ghp_secret").And.NotContain("me:");
        transport.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().EndWith("https://me:ghp_secret@github.com/me/dots.git", "chezmoi still gets the URL as typed");
        RepoSetup.Shown("octocat").Should().Be("octocat");
    }

    /// <summary>Baz on #13: only choices HermitCrab can save are offered, so nothing else in the template reaches the screen.</summary>
    [TestMethod]
    public async Task Only_choices_that_are_profile_names_are_offered()
    {
        var transport = new FakeTransport();
        transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            transport.WithFile($"{Source}/.chezmoi.toml.tmpl", "{{ promptChoiceOnce . \"profile\" \"P\" (list \"standard\" \"evil\\u001b[2J\" \"a b\") }}");
            return Results.Fail("at <promptChoiceOnce . \"profile\" \"P\" (list …)>: error calling promptChoiceOnce: EOF");
        });

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "octocat");

        result.ProfileChoices.Should().Equal("standard");
    }

    private const string MiseConfig = "[env]\nGITHUB_TOKEN = \"ghp_secret\"\n[tools]\nnode = \"22\"\ngo = \"1.25\"\n";

    /// <summary>mise's config is a dotfile, so it's named for the user to add, never copied; its scripts are written.</summary>
    [TestMethod]
    public async Task With_mise_the_draft_names_its_config_and_writes_the_scripts_that_install_it()
    {
        var transport = Machine()
            .Expect(c => c.Arguments is ["--version"] && c.Executable.EndsWith("mise", StringComparison.Ordinal), Results.Ok("2026.10.4 macos-arm64 (2026-10-07)\n"))
            .WithFile("/Users/tester/.config/mise/config.toml", MiseConfig);

        var result = await Draft(transport);

        result.Summary.Should().EndWith("Found 1 dotfile(s) you can add. mise's config, one of them, lists 2 tool(s).");
        var spec = transport.Files[$"{Source}/hermitcrab.yaml"];
        spec.Should().Contain("# mise's config lists 2 tool(s).").And.Contain("#   chezmoi add ~/.config/mise/config.toml");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl"].Should().Contain("mise install", "what the fixer looks for");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl"].Should().Contain("mise install");
        transport.Files.Where(f => f.Key.StartsWith(Source, StringComparison.Ordinal)).Should().NotContain(f => f.Value.Contains("ghp_secret"));
    }

    [TestMethod]
    public async Task Without_mise_its_config_writes_no_scripts()
    {
        var transport = Machine().WithFile("/Users/tester/.config/mise/config.toml", MiseConfig);

        await Draft(transport);

        transport.Files.Keys.Should().NotContain(k => k.Contains("mise-tools"), "mise --version didn't answer");
    }

    /// <summary>Riley: --prompt asks every *Once question again, and with no terminal one left unanswered fails with EOF,
    /// so switching answers the template's other questions with what this machine has.</summary>
    [TestMethod]
    public async Task Switching_answers_the_templates_other_questions_with_this_machines_values()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", """
                {{- $email := promptStringOnce . "email" "Email address" -}}
                {{- $p := promptChoiceOnce . "profile" "Which profile" (list "standard" "minimal-dev") -}}
                """);
        var profile = "standard";
        transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (!c.Arguments.Contains("--prompt"))
            {
                return Results.Ok();   // promptChoiceOnce keeps the saved profile
            }

            if (!c.Arguments.Contains("Email address=me@example.com"))
            {
                return Results.Fail("chezmoi: template: chezmoi.toml:1:12: executing \"chezmoi.toml\" at <promptStringOnce . \"email\" \"Email address\">: error calling promptStringOnce: EOF");
            }

            profile = c.Arguments[c.Arguments.ToList().IndexOf("--promptChoice") + 1].Split('=')[1];
            return Results.Ok();
        });
        transport.Expect(c => c.Arguments.Contains("data"), _ => Results.Ok($$"""{"email":"me@example.com","profile":"{{profile}}"}"""));

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "minimal-dev");

        result.Summary.Should().Be("This machine is the minimal-dev profile. Nothing has been applied yet.");
        transport.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should().Equal("--source", Source, "--no-tty", "init",
            "--prompt", "--promptChoice", "Which profile=minimal-dev", "--promptString", "Email address=me@example.com");
    }

    [TestMethod]
    public async Task Switching_is_refused_before_anything_changes_when_another_question_cant_be_answered()
    {
        var transport = new FakeTransport()
            .WithFile($"{Source}/.chezmoi.toml.tmpl", """
                {{- $email := promptStringOnce . "email" "Email address" -}}
                {{- $p := promptChoiceOnce . "profile" "Which profile" (list "standard" "minimal-dev") -}}
                """)
            .WithChezmoiProfiles(saved: "standard");

        var result = await RepoSetup.ChooseProfileAsync(transport, transport.Target, Source, "minimal-dev");

        result.Problem.Should().Contain("can't answer \"Email address\"").And.Contain("chezmoi init --prompt in a terminal");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("--prompt"), "nothing is asked again");
    }
}
