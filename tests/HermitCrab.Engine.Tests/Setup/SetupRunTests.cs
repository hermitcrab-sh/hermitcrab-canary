using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary><c>hermitcrab setup</c>'s steps, with a scripted terminal: what it asks, what it does without asking, and its
/// exit code.</summary>
[TestClass]
public sealed class SetupRunTests
{
    /// <summary>A terminal that answers from a script, and fails a test that asks what <c>--yes</c> shouldn't.</summary>
    private sealed class Host(bool answer = true, bool mayAsk = true, bool terminal = true, Func<string, bool>? respond = null) : ISetupHost
    {
        public List<string> Said { get; } = [];

        /// <summary>What was said to be shown exactly as it is, never wrapped (<see cref="ISetupHost.SayWhole"/>); it's in
        /// <see cref="Said"/> too.</summary>
        public List<string> Whole { get; } = [];

        /// <summary>What was said through <see cref="Say"/>, which a terminal may wrap.</summary>
        public List<string> Wrappable { get; } = [];

        public List<string> Asked { get; } = [];

        public void Say(string text)
        {
            Said.Add(text);
            Wrappable.Add(text);
        }

        public void SayWhole(string text)
        {
            Said.Add(text);
            Whole.Add(text);
        }

        public bool Confirm(string question)
        {
            mayAsk.Should().BeTrue($"nothing should be asked, but it asked: {question}");
            Asked.Add(question);
            return respond?.Invoke(question) ?? answer;
        }

        public string? Choose(string question, IReadOnlyList<string> choices) => null;

        public string? Path { get; set; } = "/usr/bin:/bin";

        public bool HasTerminal => terminal;

        /// <summary>What this machine keeps as asked already.</summary>
        public HashSet<string> Remembered { get; } = [];

        /// <summary>Ctrl+C is held, so it stops only the command with the terminal.</summary>
        public bool Holding { get; private set; }

        public bool WasAsked(string question) => Remembered.Contains(question);

        public void RememberAsked(string question) => Remembered.Add(question);

        public IDisposable? HoldInterrupts()
        {
            Holding = true;
            return new Release(() => Holding = false);
        }

        private sealed class Release(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }

    private sealed class Answering(Func<CatalogItem, ItemState> answer) : IBackend
    {
        public string Name => "scripted";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, answer(i), ""))]);
    }

    private const string CapsScript = ".chezmoiscripts/run_onchange_caps.sh";

    /// <summary>caps is missing until chezmoi applies, then <paramref name="capsAfter"/>; signin is a manual step.</summary>
    private static (FakeTransport Transport, Workspace Workspace) Machine(ItemState capsAfter = ItemState.Ok, string status = "")
    {
        var applied = false;
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(status))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(CapsScript + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("apply"), _ => { applied = true; return Results.Ok(); })
            .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"));
        var items = new[]
        {
            Item(new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = CapsScript }),
            Item(new SpecItem("signin", ItemKind.Manual)),
        };
        var checker = new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : applied ? capsAfter : ItemState.Missing)]);
        return (transport, new Workspace(Context(transport), items, [], checker: checker));
    }

    private static (FakeTransport Transport, Workspace Workspace) Dropbox(bool installed, SessionKind session = SessionKind.Desktop,
        bool optional = false, bool pendingScript = false, bool installFails = false)
    {
        var package = Item(DropboxExample() with { Stage = null, SetupWait = !optional });
        const string script = RepoSetup.PackageScriptName + ".ps1.tmpl";
        var transport = new FakeTransport()
            .WithFile(Repo + @"\.chezmoiscripts\run_onchange_before_install-packages.ps1.tmpl", "winget configure")
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(pendingScript ? " R after.ps1\n" : ""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(script + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": { "C:/Users/tester/.chezmoiscripts/install-packages.ps1": {} }, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
            .Expect(c => c.Arguments.Contains("apply"), _ =>
            {
                if (installFails)
                {
                    return Results.Fail("Install failed");
                }

                installed = true;
                return Results.Ok();
            });
        transport.Target = transport.Target with { Os = TargetOs.Windows, Session = session, HomeDirectory = @"C:\Users\tester" };
        var checker = new Checker([new Answering(_ => installed ? ItemState.Ok : ItemState.Missing)]);
        return (transport, new Workspace(Context(transport), [package], [], checker: checker));
    }

    private static SpecItem DropboxExample() =>
        BuildCatalog(Fixture.Read("cloud-windows.yaml")).Single(i => i.Id == "Dropbox.Dropbox").Item;

    [TestMethod]
    public async Task Dropbox_example_checks_only_the_personal_folder_and_reports_invalid_json()
    {
        var script = DropboxExample().SetupCheck!;
        var target = new FakeTransport().Target with { Os = TargetOs.Windows };
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var request = ShellCommand.For(target, script) with
            {
                WorkingDirectory = temp.FullName,
                Environment = new Dictionary<string, string>
                {
                    ["LOCALAPPDATA"] = temp.FullName,
                    ["APPDATA"] = temp.CreateSubdirectory("roaming").FullName,
                },
                Timeout = SettingBackend.CheckTimeout,
            };
            var local = new LocalTransport();
            var missing = await local.RunAsync(request);
            if (missing.Failure == CliFailure.NotStarted)
            {
                Assert.Inconclusive("The Dropbox example needs pwsh.");
            }

            missing.ExitCode.Should().Be(1);
            missing.Stdout.Should().Contain(@"D:\Dropbox");
            var file = Path.Combine(temp.CreateSubdirectory("Dropbox").FullName, "info.json");
            await File.WriteAllTextAsync(file, """{"personal":{"path":"C:\\Dropbox"},"business":{"path":"D:\\Dropbox"}}""");
            var wrong = await local.RunAsync(request);
            wrong.ExitCode.Should().Be(1);
            wrong.Stdout.Should().Contain("Preferences");

            await File.WriteAllTextAsync(file, """{"personal":{"path":"d:\\dropbox\\"}}""");
            (await local.RunAsync(request)).ExitCode.Should().Be(0);

            await File.WriteAllTextAsync(file, "{");
            (await local.RunAsync(request)).ExitCode.Should().Be(2);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Setup_installs_then_opens_once_and_rechecks_until_the_folder_matches()
    {
        var (transport, workspace) = Dropbox(installed: false);
        var app = workspace.Items.Single().Item;
        var steps = new List<string>();
        var checks = 0;
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, _ =>
        {
            steps.Add("check");
            return ++checks switch
            {
                1 => Results.Fail("Sign in."),
                2 => Results.Fail("Wrong folder."),
                _ => Results.Ok(),
            };
        }).Expect(c => c.Arguments.LastOrDefault() == app.SetupLaunch, _ =>
        {
            steps.Add("launch");
            return Results.Ok();
        });
        var host = new Host();
        var run = new SetupRun(transport, host);

        (await run.MachineAsync(workspace, new SetupOptions())).Should().Be(SetupRun.Done);

        steps.Should().Equal("check", "launch", "check", "check", "check");
        var calls = transport.Calls.ToList();
        var applies = calls.Where(c => c.Arguments.Contains("apply")).ToList();
        applies.Should().HaveCount(2);
        applies[0].Arguments.Should().Equal("--source", Repo, "apply", @"C:\Users\tester\.chezmoiscripts\install-packages.ps1");
        applies[1].Arguments.Should().Equal("--source", Repo, "apply");
        calls.Should().ContainSingle(c => c.Arguments.Contains("delete"));
        calls.Take(calls.IndexOf(applies[1])).Count(c => c.Arguments.Contains(app.SetupCheck!)).Should().Be(3);
        host.Said.Should().Contain(s => s.Contains("Wrong folder."));
        run.Outcome!.After.Single().State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    [DataRow(true, true, SessionKind.Desktop)]
    [DataRow(false, false, SessionKind.Desktop)]
    [DataRow(false, true, SessionKind.Ssh)]
    [DataRow(false, true, SessionKind.Headless)]
    public async Task Unattended_setup_reports_the_pending_step_without_launching(bool yes, bool terminal, SessionKind session)
    {
        var (transport, workspace) = Dropbox(installed: true, session);
        var app = workspace.Items.Single().Item;
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, Results.Fail("Choose the folder."));
        var host = new Host(mayAsk: false, terminal: terminal);
        var run = new SetupRun(transport, host);

        (await run.MachineAsync(workspace, new SetupOptions(Yes: yes))).Should().Be(SetupRun.Left);

        run.Outcome!.PausedFor!.Id.Should().Be(app.Id);
        run.Outcome.Manual.Should().ContainSingle();
        host.Said.Should().Contain(s => s.Contains("Setup paused for Dropbox.Dropbox") && s.Contains("Choose the folder."));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains(app.SetupLaunch!));
    }

    [TestMethod]
    public async Task Waiting_stops_after_install_and_resumes_the_remaining_scripts_without_reinstalling()
    {
        var (transport, workspace) = Dropbox(installed: false, pendingScript: true);
        var app = workspace.Items.Single().Item;
        var ready = false;
        transport.Expect(c => c.Arguments.Contains(app.SetupCheck!), _ => ready ? Results.Ok() : Results.Fail("Sign in."));
        var run = new SetupRun(transport, new Host(mayAsk: false, terminal: false));
        var options = new SetupOptions(Yes: true);

        (await run.MachineAsync(workspace, options)).Should().Be(SetupRun.Left);

        run.Outcome!.PausedFor!.State.Should().Be(ItemState.Manual);
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply")).Which.Arguments.Should()
            .Equal("--source", Repo, "--no-tty", "apply", @"C:\Users\tester\.chezmoiscripts\install-packages.ps1");

        ready = true;
        (await run.MachineAsync(workspace, options)).Should().Be(SetupRun.Done);

        var applies = transport.Calls.Where(c => c.Arguments.Contains("apply")).ToList();
        applies.Should().HaveCount(2);
        applies.Last().Arguments.Should().Equal("--source", Repo, "--no-tty", "apply");
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("delete"));
    }

    [TestMethod]
    public async Task Declining_the_recheck_pauses_before_any_remaining_script()
    {
        var (transport, workspace) = Dropbox(installed: true, pendingScript: true);
        var app = workspace.Items.Single().Item;
        transport.Expect(c => c.Arguments.Contains(app.SetupCheck!), Results.Fail("Wrong folder."));
        var host = new Host(respond: question => question.StartsWith("Run chezmoi apply", StringComparison.Ordinal));
        var run = new SetupRun(transport, host);

        (await run.MachineAsync(workspace, new SetupOptions())).Should().Be(SetupRun.Left);

        host.Asked.Should().Contain(q => q.Contains("pause setup"));
        run.Outcome!.PausedFor!.Id.Should().Be(app.Id);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("delete"));
    }

    [TestMethod]
    public async Task A_failed_required_install_does_not_launch_or_apply_the_rest()
    {
        var (transport, workspace) = Dropbox(installed: false, installFails: true);
        var run = new SetupRun(transport, new Host());

        (await run.MachineAsync(workspace, new SetupOptions())).Should().Be(SetupRun.Left);

        run.Outcome!.Apply.Ok.Should().BeFalse();
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply"));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains(workspace.Items.Single().Item.SetupLaunch!));
    }

    [TestMethod]
    public async Task Optional_setup_still_runs_after_one_full_apply_and_can_be_deferred()
    {
        var (transport, workspace) = Dropbox(installed: false, optional: true);
        var app = workspace.Items.Single().Item;
        transport.Expect(c => c.Arguments.Contains(app.SetupCheck!), Results.Fail("Sign in."));
        var run = new SetupRun(transport, new Host(mayAsk: false));

        (await run.MachineAsync(workspace, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);

        run.Outcome!.Manual.Should().ContainSingle();
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply")).Which.Arguments.Should()
            .Equal("--source", Repo, "apply");
    }

    [TestMethod]
    public async Task An_installed_package_can_be_deferred_then_resumed_without_reinstalling()
    {
        var (transport, workspace) = Dropbox(installed: true);
        var app = workspace.Items.Single().Item;
        var configured = false;
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, _ => configured ? Results.Ok() : Results.Fail("Sign in."))
            .Expect(c => c.Arguments.LastOrDefault() == app.SetupLaunch, _ => { configured = true; return Results.Ok(); });
        var deferred = new SetupRun(transport, new Host(answer: false));
        (await deferred.MachineAsync(workspace, new SetupOptions())).Should().Be(SetupRun.Left);
        deferred.Outcome!.Summary.Should().Contain("Setup paused");
        deferred.Outcome.Manual.Should().ContainSingle();
        configured.Should().BeFalse();

        var resumed = new SetupRun(transport, new Host());
        await resumed.MachineAsync(workspace, new SetupOptions());
        resumed.Outcome!.After.Single().State.Should().Be(ItemState.Ok);
        await new SetupRun(transport, new Host(mayAsk: false)).MachineAsync(workspace, new SetupOptions());
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains(app.SetupLaunch!));
    }

    [TestMethod]
    public async Task Failed_launch_allows_setup_by_hand_and_only_repeats_the_setup_check()
    {
        var (transport, workspace) = Dropbox(installed: true);
        var app = workspace.Items.Single().Item;
        var checks = 0;
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, _ =>
            ++checks == 1 ? Results.Fail("Sign in.") : Results.Ok());
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupLaunch, Results.Fail("No executable."));
        var packageChecks = 0;
        var checker = new Checker([new Answering(_ => ++packageChecks == 1 ? ItemState.Ok : ItemState.Missing)]);
        var host = new Host();

        var run = new SetupRun(transport, host);
        await run.MachineAsync(new Workspace(workspace.Context, workspace.Items, [], checker: checker), new SetupOptions());

        host.Said.Should().Contain(s => s.Contains("Open it by hand."));
        packageChecks.Should().Be(1);
        run.Outcome!.After.Single().State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task A_broken_setup_check_is_not_a_sign_in_request()
    {
        var (transport, workspace) = Dropbox(installed: true);
        var app = workspace.Items.Single().Item;
        transport.Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, Results.Fail("Unreadable", 2));

        var results = new List<ItemResult>();
        await foreach (var result in workspace.CheckAsync())
        {
            results.Add(result);
        }

        results.Single().State.Should().Be(ItemState.CheckFailed);
        results.Single().Summary.Should().Contain("Unreadable");
        var run = new SetupRun(transport, new Host(mayAsk: false));
        (await run.MachineAsync(workspace, new SetupOptions(Yes: true))).Should().Be(SetupRun.Left);
        run.Outcome!.PausedFor!.State.Should().Be(ItemState.CheckFailed);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains(app.SetupLaunch!));
    }

    [TestMethod]
    public async Task A_ready_account_still_requests_content_and_can_retry_without_reapplying()
    {
        var items = BuildCatalog("""
            items:
              - id: cloud
                kind: setting
                check: connected
                sync-root: ~/My Cloud
                sync-first: [first.json, Settings]
            """);
        var reads = new List<string>();
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("connected"), Results.Ok())
            .Expect(c => c.Environment?.ContainsKey("HERMITCRAB_SYNC_PATH") == true, c =>
            {
                c.Environment!["HERMITCRAB_SYNC_ROOT"].Should().Be("/Users/tester/My Cloud");
                reads.Add(c.Environment!["HERMITCRAB_SYNC_PATH"]);
                return reads.Count == 2 ? Results.Fail("unavailable") : Results.Ok();
            });
        var host = new Host();
        var run = new SetupRun(transport, host);

        var code = await run.MachineAsync(new Workspace(Context(transport), items, []), new SetupOptions());

        code.Should().Be(SetupRun.Done);
        host.Asked.Should().ContainSingle().Which.Should().Contain("Retry now?");
        reads.Should().Equal("first.json", "Settings", "Settings");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Set_up_with_only_a_manual_step_left_exits_0()
    {
        var (transport, workspace) = Machine();

        var code = await new SetupRun(transport, new Host(mayAsk: false)).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        transport.Calls.Should().Contain(c => c.Interactive && c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Anything_else_left_exits_1_and_is_named()
    {
        var (transport, workspace) = Machine(capsAfter: ItemState.CheckFailed);
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: caps is check failed", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Without_yes_it_asks_once_before_applying_and_a_no_applies_nothing()
    {
        var (transport, workspace) = Machine();
        var host = new Host(answer: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Run chezmoi apply for all of it?");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        code.Should().Be(SetupRun.Left);
    }

    [TestMethod]
    public async Task Prerequisites_all_here_say_nothing_and_ask_nothing()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"));
        var host = new Host(mayAsk: false);

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();
        host.Said.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Missing_prerequisites_are_shown_with_their_commands_then_asked_about_once()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
        var host = new Host(answer: false);

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: false);

        host.Said.Should().Contain($"             {Prerequisites.HomebrewInstaller}").And.Contain("             brew install chezmoi");
        host.Asked.Should().Equal("Install Homebrew and chezmoi now? Your Mac will ask for your password once.");
        transport.Calls.Should().NotContain(c => c.Interactive || c.OnOutputLine != null, "the answer was no: no installer ran");
        ready.Should().BeFalse("chezmoi isn't here");
        host.Said.Should().Contain("HermitCrab needs chezmoi before it can set this machine up.");
    }

    [TestMethod]
    public async Task What_was_installed_goes_on_the_path_commands_start_with()
    {
        var installed = false;
        var transport = new FakeTransport()
            .Expect(c => c.Interactive || c.OnOutputLine != null, _ => { installed = true; return Results.Ok(); })
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect(c => c.Executable.StartsWith("/opt/homebrew/bin/", StringComparison.Ordinal), _ => installed ? Results.Ok("/opt/homebrew\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
        var host = new Host(mayAsk: false);

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: true);

        ready.Should().BeTrue();
        host.Path.Should().Be("/opt/homebrew/bin:/opt/homebrew/sbin:/usr/bin:/bin");
    }

    [TestMethod]
    public async Task An_empty_source_and_no_repo_named_is_no_repo_rather_than_set_up()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/Users/tester/.local/share/chezmoi\n"))
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"));
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).RunAsync(new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.NoRepo);
        host.Said.Should().Contain(s => s.StartsWith("There's no spec repo at /Users/tester/.local/share/chezmoi", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>chezmoi add copies the profile into the repo as it stands, token and all: --yes alone never does that.</summary>
    [TestMethod]
    public async Task Yes_never_starts_managing_a_shell_profile_and_says_what_to_add()
    {
        var (transport, workspace) = Machine();
        transport.WithFile("/Users/tester/.zshrc", "export TOKEN=secret\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
        var mise = Item(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise });
        workspace = new Workspace(workspace.Context, [.. workspace.Items, mise], [], checker: new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : ItemState.Ok)]));
        var host = new Host(mayAsk: false);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("add"));
        host.Said.Should().Contain("  shell: chezmoi doesn't manage ~/.zshrc, so it was left alone. Add to ~/.zshrc by hand:");
        host.Whole.Should().Contain(MiseLine, "the line to add follows it");
    }

    private const string MiseLine = "command -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\"";

    /// <summary>Longer than a narrow terminal, a profile line a person copies must stay one line: wrapped, it would paste
    /// as two commands.</summary>
    [TestMethod]
    public async Task A_shell_profile_line_is_said_whole_wherever_it_is_shown()
    {
        var (transport, workspace) = Machine();
        transport.WithFile("/Users/tester/.zshrc", "export PATH\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
        var mise = Item(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise });
        workspace = new Workspace(workspace.Context, [.. workspace.Items, mise], [], checker: new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : ItemState.Ok)]));
        var host = new Host(mayAsk: false);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        MiseLine.Length.Should().BeGreaterThan(40, "it's longer than a 40-column terminal");
        host.Whole.Should().Equal(["  " + MiseLine, MiseLine, MiseLine], "in the plan, in what happened to it, and in the summary at the end");
        host.Wrappable.Should().NotContain(s => s.Contains("mise activate", StringComparison.Ordinal), "nothing that may wrap carries it");
    }

    // ~/.zshrc was edited since chezmoi wrote it; ~/.gitconfig was here before chezmoi managed it.
    private const string Changed = "MM .zshrc\n M .gitconfig\n";

    /// <summary>The unattended path never replaces a file changed here: it names them and stops.</summary>
    [TestMethod]
    public async Task With_yes_files_changed_here_stop_the_setup_and_are_named()
    {
        var (transport, workspace) = Machine(status: Changed);
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        host.Said.Should().Contain("  ~/.zshrc: changed since chezmoi last wrote it.")
            .And.Contain("  ~/.gitconfig: here before chezmoi managed it; chezmoi would replace it without asking.")
            .And.Contain(s => s.StartsWith("Nothing was applied, so they're as they were.", StringComparison.Ordinal) && s.Contains("--overwrite-local-changes"));
    }

    [TestMethod]
    public async Task Without_a_terminal_files_changed_here_stop_the_setup_too()
    {
        var (transport, workspace) = Machine(status: Changed);

        var code = await new SetupRun(transport, new Host(mayAsk: false, terminal: false)).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Overwrite_local_changes_replaces_them_with_force()
    {
        var (transport, workspace) = Machine(status: Changed);

        var code = await new SetupRun(transport, new Host(mayAsk: false, terminal: false)).MachineAsync(workspace, new SetupOptions(Yes: true, OverwriteLocalChanges: true));

        code.Should().Be(SetupRun.Done);
        transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().ContainInOrder("--no-tty", "apply", "--force");
    }

    /// <summary>caps checks ok from the start, with no required items, and its script is <paramref name="apply"/>;
    /// <paramref name="status"/> is what <c>chezmoi status</c> says.</summary>
    private static (FakeTransport Transport, Workspace Workspace) InPlace(string status, string apply = CapsScript,
        Func<SpecItem, SpecItem>? shape = null, CliResult? dump = null) =>
        InPlace(() => Results.Ok(status), apply, shape, dump);

    /// <inheritdoc cref="InPlace(string,string,Func{SpecItem,SpecItem},CliResult?)"/>
    private static (FakeTransport Transport, Workspace Workspace) InPlace(Func<CliResult> status, string apply = CapsScript,
        Func<SpecItem, SpecItem>? shape = null, CliResult? dump = null)
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("status"), _ => status())
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(apply + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), dump ?? Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok())
            .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"));
        var caps = new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = apply };
        var items = new[] { Item(shape is null ? caps : shape(caps)) };
        var checker = new Checker([new Answering(_ => ItemState.Ok)]);
        return (transport, new Workspace(Context(transport), items, [], checker: checker));
    }

    /// <summary>A setting moved to a newer version checks ok, but chezmoi hasn't run its changed script here (R): setup
    /// says whose script it is, asks as ever, and applies, with nothing required and every check passing. So does a
    /// machine that only pulled the change.</summary>
    [TestMethod]
    public async Task A_spec_items_changed_script_waiting_to_run_is_applied_though_every_check_passes()
    {
        var (transport, workspace) = InPlace(" R .chezmoiscripts/caps.sh\n");
        var host = new Host();

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain("  Its script hasn't run here yet in its current version: caps").And.NotContain("Everything is already as the repo says; there's nothing to apply.");
        host.Asked.Should().ContainSingle().Which.Should().StartWith("Run chezmoi apply for all of it?");
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply"));
    }

    /// <summary>A script chezmoi never ran on this machine, whose value was already right (a second machine), is reported
    /// the same way: setup runs it once, and once chezmoi has run it the next setup has nothing to apply.</summary>
    [TestMethod]
    public async Task A_script_that_never_ran_here_is_applied_once_and_then_there_is_nothing_to_apply()
    {
        FakeTransport? fake = null;
        var (transport, workspace) = InPlace(() => Results.Ok(fake!.Calls.Any(c => c.Arguments.Contains("apply")) ? "" : " R .chezmoiscripts/caps.sh\n"));
        fake = transport;

        var first = new Host(mayAsk: false);
        (await new SetupRun(transport, first).MachineAsync(workspace, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);
        var second = new Host(mayAsk: false);
        (await new SetupRun(transport, second).MachineAsync(workspace, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);

        first.Said.Should().Contain("  Its script hasn't run here yet in its current version: caps");
        second.Said.Should().Contain("Everything is already as the repo says; there's nothing to apply.")
            .And.NotContain(s => s.StartsWith("  Its script", StringComparison.Ordinal));
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply"));
    }

    /// <summary>With --yes it applies without asking, as before.</summary>
    [TestMethod]
    public async Task With_yes_a_waiting_script_is_applied_without_asking()
    {
        var (transport, workspace) = InPlace(" R .chezmoiscripts/caps.sh\n");

        var code = await new SetupRun(transport, new Host(mayAsk: false)).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply"));
    }

    /// <summary>The check for files changed here still comes first: with --yes, a file edited since chezmoi wrote it stops
    /// the setup, waiting script or not.</summary>
    [TestMethod]
    public async Task A_waiting_script_still_stops_at_files_changed_here()
    {
        var (transport, workspace) = InPlace("MM .zshrc\n R .chezmoiscripts/caps.sh\n");
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        host.Said.Should().Contain("  ~/.zshrc: changed since chezmoi last wrote it.");
    }

    /// <summary>Nothing to apply when nothing of the spec's is waiting: no script reported; a plain run_ script, which
    /// chezmoi reports every time it could run; or a script no spec item names, with nothing required (a resumed setup's
    /// rule stays as it was). The ok item isn't counted as anything else either.</summary>
    [TestMethod]
    [DataRow("", CapsScript)]
    [DataRow(" R .chezmoiscripts/caps.sh\n", ".chezmoiscripts/run_caps.sh")]
    [DataRow(" R .chezmoiscripts/other.sh\n", CapsScript)]
    [DataRow(" R .chezmoiscripts/caps.sh\n", ".chezmoiscripts/run_after_caps.sh")]
    public async Task Nothing_is_applied_when_no_script_of_the_spec_is_waiting(string status, string apply)
    {
        var (transport, workspace) = InPlace(status, apply);
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain("Everything is already as the repo says; there's nothing to apply.")
            .And.NotContain(s => s.StartsWith("  Its script", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>A run_once_ script chezmoi never ran here counts, and so does one under its own name (./, backslashes).</summary>
    [TestMethod]
    [DataRow(".chezmoiscripts/run_once_caps.sh")]
    [DataRow("./.chezmoiscripts/run_onchange_after_caps.sh.tmpl")]
    [DataRow(".chezmoiscripts\\run_onchange_caps.sh")]
    public async Task A_run_once_or_onchange_script_counts_whatever_its_name(string apply)
    {
        var (_, workspace) = InPlace(" R .chezmoiscripts/caps.sh\n", apply);

        var plan = await MachineSetup.PlanAsync(workspace);

        plan.WaitingScripts.Select(i => i.Id).Should().Equal("caps");
    }

    /// <summary>A waiting script of an item that isn't this machine's, one for another profile or another OS, isn't named
    /// or applied: there's nothing to apply.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_waiting_script_of_an_item_for_another_profile_or_os_isnt_applied(bool otherOs)
    {
        var (transport, workspace) = InPlace(" R .chezmoiscripts/caps.sh\n",
            shape: caps => otherOs ? caps with { Os = [TargetOs.Windows] } : caps with { Profiles = ["work"] });
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain("Everything is already as the repo says; there's nothing to apply.")
            .And.NotContain(s => s.StartsWith("  Its script", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>A retired setting's script can't succeed, so f never runs it, and its waiting script doesn't count either;
    /// another setting's does.</summary>
    [TestMethod]
    public void A_retired_settings_waiting_script_isnt_counted()
    {
        var transport = new FakeTransport { Target = WindowsTarget };
        var retired = Item(new SpecItem("home", ItemKind.Setting) { Check = "true", Tweak = "windows-hide-settings-home-on", Apply = ".chezmoiscripts/run_onchange_home.ps1" });
        var other = Item(new SpecItem("other", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_other.ps1" });

        var waiting = MachineSetup.Waiting([retired, other], [".chezmoiscripts/home.ps1", ".chezmoiscripts/other.ps1"], Context(transport));

        waiting.Select(i => i.Id).Should().Equal("other");
    }

    /// <summary>When chezmoi status gives no answer and every check passes, setup can't say there's nothing to apply,
    /// since a spec item's script may be waiting: it says what chezmoi said, applies nothing and is left.</summary>
    [TestMethod]
    public async Task When_chezmoi_status_fails_setup_says_so_and_is_left()
    {
        var (transport, workspace) = InPlace(() => Results.Fail("chezmoi: timeout obtaining persistent state lock"));
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain("Couldn't ask chezmoi which scripts are waiting to run here (chezmoi: timeout obtaining persistent state lock), "
            + "so nothing was applied: a setting's script may not have run in its current version.")
            .And.NotContain("Everything is already as the repo says; there's nothing to apply.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>When chezmoi status fails, a pending first-run setup still runs and finishes, but setup doesn't then end as
    /// done: it says it couldn't ask chezmoi which scripts are waiting, is left, and doesn't go on to Windows cleanup
    /// (whose list here would say so if it ran).</summary>
    [TestMethod]
    public async Task When_chezmoi_status_fails_a_finished_first_run_setup_still_leaves_setup_unfinished()
    {
        var app = DropboxExample() with { Stage = null, SetupWait = true };
        var caps = new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_caps.ps1" };
        var configured = false;
        var transport = new FakeTransport { Target = WindowsTarget }
            .WithFile(Repo + @"\windows-cleanup.txt", "mode=automatic-all-accounts\n")
            .Expect(c => c.Arguments.LastOrDefault() == app.SetupCheck, _ => configured ? Results.Ok() : Results.Fail("Sign in."))
            .Expect(c => c.Arguments.LastOrDefault() == app.SetupLaunch, _ => { configured = true; return Results.Ok(); })
            .Expect(c => c.Arguments.Contains("status"), Results.Fail("chezmoi: timeout obtaining persistent state lock"))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var checker = new Checker([new Answering(_ => ItemState.Ok)]);
        var workspace = new Workspace(Context(transport), [Item(app), Item(caps)], [], checker: checker);
        var host = new Host();
        var run = new SetupRun(transport, host);

        var code = await run.MachineAsync(workspace, new SetupOptions());

        configured.Should().BeTrue("the pending first-run setup ran");
        run.Outcome!.Ok.Should().BeTrue("and finished");
        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("Couldn't ask chezmoi which scripts are waiting to run here (chezmoi: timeout obtaining persistent state lock)", StringComparison.Ordinal));
        run.CleanupSummary.Should().BeNull("cleanup runs only once setup is done");
        host.Said.Should().NotContain(s => s.StartsWith("Windows cleanup", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>A machine with no script that could be waiting (here, only a plain run_ one) keeps setup as it was when
    /// chezmoi status fails: nothing to apply.</summary>
    [TestMethod]
    public async Task When_chezmoi_status_fails_with_no_script_that_could_wait_there_is_still_nothing_to_apply()
    {
        var (transport, workspace) = InPlace(() => Results.Fail("chezmoi: timeout obtaining persistent state lock"), ".chezmoiscripts/run_caps.sh");
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain("Everything is already as the repo says; there's nothing to apply.")
            .And.NotContain(s => s.StartsWith("Couldn't ask chezmoi which scripts", StringComparison.Ordinal));
    }

    /// <summary>When only chezmoi's state dump fails, the scripts status already reported still count: setup names the
    /// waiting one, and stops where it always has, at not knowing which files were changed here.</summary>
    [TestMethod]
    public async Task When_only_the_state_dump_fails_a_waiting_script_still_counts()
    {
        var (transport, workspace) = InPlace(" R .chezmoiscripts/caps.sh\n", dump: Results.Fail("chezmoi: bad state"));
        var host = new Host(mayAsk: false);

        (await MachineSetup.PlanAsync(workspace)).WaitingScripts.Select(i => i.Id).Should().Equal("caps");
        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain("  Its script hasn't run here yet in its current version: caps")
            .And.Contain(s => s.StartsWith("Couldn't ask chezmoi which files were changed here (chezmoi: bad state)", StringComparison.Ordinal))
            .And.NotContain("Everything is already as the repo says; there's nothing to apply.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>In a terminal, chezmoi asks about ~/.zshrc itself, but would replace ~/.gitconfig unasked, so HermitCrab
    /// asks about that one first; a no applies nothing.</summary>
    [TestMethod]
    public async Task In_a_terminal_a_file_chezmoi_wouldnt_ask_about_is_asked_about_first()
    {
        var (transport, workspace) = Machine(status: Changed);
        var host = new Host(answer: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Replace ~/.gitconfig with the repo's version?");
        host.Said.Should().Contain("  ~/.zshrc: changed since chezmoi last wrote it; chezmoi asks what to do with it.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        code.Should().Be(SetupRun.Left);
    }

    [TestMethod]
    public async Task In_a_terminal_a_file_chezmoi_asks_about_goes_to_a_plain_apply()
    {
        var (transport, workspace) = Machine(status: "MM .zshrc\n");
        var host = new Host(answer: true);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Run chezmoi apply for all of it?");
        transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().Equal("--source", "/repo", "apply");
    }

    /// <summary>What the install put on the PATH is in effect for detecting again and for the rest of the run.</summary>
    [TestMethod]
    public async Task On_windows_setup_finds_chezmoi_through_the_refreshed_path_and_keeps_it()
    {
        const string Links = @"C:\Users\tester\AppData\Local\Microsoft\WinGet\Links";
        var installed = false;
        var host = new Host(mayAsk: false) { Path = @"C:\Windows" };
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "Fake."),
        }
            .Expect(c => c.Interactive || c.OnOutputLine != null, _ => { installed = true; return Results.Ok(); })
            .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.56.0.windows.1\n"))
            .Expect("chezmoi", ["--version"], _ => installed && host.Path!.Contains(Links) ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
            .Expect("powershell", [], Results.Ok($@"C:\Windows;{Links}" + "\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: true);

        ready.Should().BeTrue();
        host.Said.Should().NotContain(s => s.StartsWith("Failed:", StringComparison.Ordinal));
        host.Path.Should().Be($@"C:\Windows;{Links}");
    }

    // Where WinGet puts chezmoi when Windows doesn't let it make a link in Links: its package's own folder, which goes on
    // the user's PATH in the registry, so a window opened before the install doesn't have it.
    private const string ChezmoiPackage = @"C:\Users\tester\AppData\Local\Microsoft\WinGet\Packages\twpayne.chezmoi_Microsoft.Winget.Source_8wekyb3d8bbwe";

    /// <summary>Windows with WinGet and git, and chezmoi only through <see cref="ChezmoiPackage"/> on the host's PATH,
    /// when <paramref name="installed"/>. The registry's PATH is <paramref name="registryPath"/>.</summary>
    private static FakeTransport WindowsWithChezmoiInPackages(Host host, bool installed, string registryPath) => new FakeTransport { Target = WindowsTarget }
        .Expect("winget", ["configure", "list"], Results.Ok())
        .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
        .Expect("git", ["--version"], Results.Ok("git version 2.56.0.windows.1\n"))
        .Expect("chezmoi", ["--version"], _ => installed && host.Path!.Contains(ChezmoiPackage, StringComparison.Ordinal)
            ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
        .Expect("powershell", [], Results.Ok(registryPath + "\n"))
        .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

    /// <summary>HermitCrab started again in the window it installed chezmoi from: the PATH read again finds it, so it isn't
    /// offered again, and what's started from here (the TUI) gets that PATH.</summary>
    [TestMethod]
    public async Task On_windows_chezmoi_on_the_path_read_again_isnt_offered()
    {
        var host = new Host(mayAsk: false) { Path = @"C:\Windows" };
        var transport = WindowsWithChezmoiInPackages(host, installed: true, registryPath: $@"C:\Windows;{ChezmoiPackage}");

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();

        host.Said.Should().BeEmpty("nothing was missing after all");
        host.Path.Should().Be($@"C:\Windows;{ChezmoiPackage}");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("install"));
    }

    [TestMethod]
    public async Task On_windows_chezmoi_missing_from_the_path_read_again_too_is_offered()
    {
        var host = new Host(answer: false) { Path = @"C:\Windows" };
        var transport = WindowsWithChezmoiInPackages(host, installed: false, registryPath: @"C:\Windows;C:\Tools");

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeFalse();

        host.Asked.Should().Equal("Install chezmoi now?");
        transport.Calls.Count(c => c.Executable == "powershell").Should().Be(1);
    }

    /// <summary>The ordinary start, with everything here, starts no PowerShell.</summary>
    [TestMethod]
    public async Task On_windows_with_nothing_missing_the_path_isnt_read()
    {
        var host = new Host(mayAsk: false) { Path = $@"C:\Windows;{ChezmoiPackage}" };
        var transport = WindowsWithChezmoiInPackages(host, installed: true, registryPath: $@"C:\Windows;{ChezmoiPackage}");

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();

        transport.Calls.Should().NotContain(c => c.Executable == "powershell");
        host.Path.Should().Be($@"C:\Windows;{ChezmoiPackage}");
    }

    /// <summary>The window HermitCrab was started from by typing its name keeps the PATH it had, which only a new window
    /// changes; when the new PATH isn't needed, nothing's said.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task On_windows_an_install_found_only_on_the_new_path_says_to_open_a_new_window(bool newFolder)
    {
        var installed = false;
        var host = new Host(answer: true) { Path = newFolder ? @"C:\Windows" : $@"C:\Windows;{ChezmoiPackage}" };
        var transport = new FakeTransport { Target = WindowsTarget }
            .Expect(c => c.Interactive || c.OnOutputLine != null, _ => { installed = true; return Results.Ok(); })
            .Expect("winget", ["configure", "list"], Results.Ok())
            .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.56.0.windows.1\n"))
            .Expect("chezmoi", ["--version"], _ => installed && host.Path!.Contains(ChezmoiPackage, StringComparison.Ordinal)
                ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
            .Expect("powershell", [], _ => Results.Ok((installed || !newFolder ? $@"C:\Windows;{ChezmoiPackage}" : @"C:\Windows") + "\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();

        const string Note = "chezmoi works here in HermitCrab now. If a PowerShell window opened before this can't find it, open a new one.";
        if (newFolder)
        {
            host.Said.Should().Contain(Note);
        }
        else
        {
            host.Said.Should().NotContain(Note);
        }
    }

    private const string ChezmoiSource = "/Users/tester/.local/share/chezmoi";

    /// <summary>A Mac with Homebrew, git and chezmoi but no spec repo and no gh. <c>brew install gh</c> puts gh there;
    /// gh's sign-in signs in as octo when <paramref name="signsIn"/>. <paramref name="holding"/> says whether Ctrl+C was
    /// held while it ran. <paramref name="installs"/> false makes brew install gh fail; <paramref name="signedIn"/>
    /// starts it signed in. <paramref name="clone"/> answers chezmoi init.</summary>
    private static FakeTransport NoRepoYet(Host host, bool signsIn = true, bool gh = false, List<bool>? holding = null, bool installs = true,
        bool signedIn = false, CliResult? clone = null, bool onePassword = false, bool clonedLocally = false)
    {
        var installed = gh || signedIn;
        var machine = new FakeTransport();
        return machine
            .Expect("op", ["--version"], onePassword ? Results.Ok("2.32.0") : Results.NotStarted())
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok(ChezmoiSource + "\n"))
            .Expect(c => c.Arguments.Contains("init"), _ =>
            {
                if (clonedLocally)
                {
                    machine.WithFile(ChezmoiSource + "/.git/HEAD", "ref: refs/heads/main");
                }

                return clone ?? Results.Fail("fatal: repository 'https://github.com/octo/private.git/' not found");
            })
            .Expect("xcode-select", ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect(c => c.Executable.EndsWith("chezmoi", StringComparison.Ordinal) && c.Arguments is ["--version"], Results.Ok("chezmoi version v2.73.3\n"))
            .Expect(c => c.Arguments is ["install", "gh"], _ => { installed = installs; return installs ? Results.Ok() : Results.Fail("Error: no bottle", 1); })
            .Expect(c => c.Arguments is ["auth", "login", ..], _ => { holding?.Add(host.Holding); signedIn = signsIn; return signsIn ? Results.Ok() : Results.Fail("", 130); })
            .Expect(c => c.Arguments is ["api", "user"], _ => !installed ? Results.NotStarted()
                : signedIn ? Results.Ok("""{"login":"octo","id":42}""") : Results.Fail("not logged in"))
            .Expect(c => c.Executable.EndsWith("gh", StringComparison.Ordinal) && c.Arguments is ["--version"], _ => installed ? Results.Ok("gh version 2.83.0\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew", Results.Ok("Homebrew 4.6.0\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
    }

    [TestMethod]
    public async Task With_no_repo_yet_it_asks_once_to_keep_the_setup_on_github_then_installs_gh_and_signs_in()
    {
        var host = new Host();
        var holding = new List<bool>();
        var transport = NoRepoYet(host, holding: holding);

        await new SetupRun(transport, host).GitHubAsync(null, yes: false);

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Keep your setup on GitHub? HermitCrab installs the GitHub CLI and signs you in with it, in your browser,");
        host.Remembered.Should().BeEmpty("only a no is kept; signed in, the next start doesn't ask anyway");
        host.Said.Should().Contain("             brew install gh").And.Contain("Signed in to GitHub as octo.");
        var signIn = transport.Calls.Single(c => c.Arguments is ["auth", "login", ..]);
        signIn.ToString().Should().Be("gh auth login --hostname github.com --git-protocol https --web");
        signIn.Interactive.Should().BeTrue();
        signIn.OnOutputLine.Should().BeNull("the one-time code is the person's to read: nothing collects it for the screen or the log");
        signIn.Environment!["GIT_CONFIG_VALUE_1"].Should().Be("!gh auth git-credential", "so gh doesn't offer to write ~/.gitconfig");
        holding.Should().Equal(true);
        host.Holding.Should().BeFalse();
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("setup-git") || c.Arguments.Contains("token") || c.Arguments.Contains("--global"));
    }

    [TestMethod]
    public async Task A_no_installs_nothing_says_how_to_sign_in_later_and_isnt_asked_again()
    {
        var host = new Host(answer: false);
        var transport = NoRepoYet(host);
        var run = new SetupRun(transport, host);

        await run.GitHubAsync(null, yes: false);
        await run.GitHubAsync(null, yes: false);

        host.Asked.Should().ContainSingle();
        host.Said.Should().Contain("Not signed in to GitHub. HermitCrab offers the sign-in again if a clone needs it, and when you save your repo.");
        host.Remembered.Should().Equal(SetupRun.AskedGitHub);
        transport.Calls.Should().NotContain(c => c.Interactive || c.OnOutputLine != null);
    }

    /// <summary>A second machine whose sign-in was cancelled, or whose code expired, would otherwise never be offered it
    /// again before it has a repo, and couldn't clone a private one.</summary>
    [TestMethod]
    public async Task A_cancelled_sign_in_is_offered_again_at_the_next_start()
    {
        var host = new Host();
        var transport = NoRepoYet(host, signsIn: false, gh: true);
        var run = new SetupRun(transport, host);

        await run.GitHubAsync(null, yes: false);
        await run.GitHubAsync(null, yes: false);

        host.Asked.Should().HaveCount(2).And.OnlyContain(q => q.StartsWith("Keep your setup on GitHub?", StringComparison.Ordinal));
        transport.Calls.Count(c => c.Arguments is ["auth", "login", ..]).Should().Be(2);
        host.Remembered.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_failed_gh_install_is_offered_again_at_the_next_start()
    {
        var host = new Host();
        var transport = NoRepoYet(host, installs: false);
        var run = new SetupRun(transport, host);

        await run.GitHubAsync(null, yes: false);

        host.Said.Should().Contain("The GitHub CLI didn't install, so you're not signed in to GitHub. HermitCrab offers it again at the next start.");
        host.Remembered.Should().BeEmpty();
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("auth") && c.Arguments.Contains("login"));
    }

    private static int Clones(FakeTransport transport) => transport.Calls.Count(c => c.Arguments.Contains("init"));

    /// <summary>GitHub answers a private repo as it does one that doesn't exist, so a failed clone while signed out may be
    /// either: in a terminal, setup offers the sign-in and clones again.</summary>
    [TestMethod]
    public async Task A_failed_github_clone_while_signed_out_offers_the_sign_in_and_tries_again()
    {
        var host = new Host(respond: q => !q.StartsWith("Keep your setup on GitHub?", StringComparison.Ordinal));
        var transport = NoRepoYet(host);

        var code = await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: "octo/private"));

        code.Should().Be(SetupRun.NoRepo, "the fake's clone always fails");
        host.Asked.Should().Contain("If it's private, HermitCrab can sign you in to GitHub and try again. Sign in now?");
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("auth") && c.Arguments.Contains("login"));
        Clones(transport).Should().Be(2);
        transport.Calls.Last(c => c.Arguments.Contains("init")).Environment!["GIT_CONFIG_VALUE_1"].Should().Be("!gh auth git-credential",
            "the second clone has the sign-in");
    }

    [TestMethod]
    public async Task With_yes_a_failed_github_clone_says_what_to_do_and_asks_nothing()
    {
        var host = new Host(mayAsk: false);
        var transport = NoRepoYet(host, gh: true);

        (await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: "octo/private", Yes: true))).Should().Be(SetupRun.NoRepo);

        host.Said.Should().Contain(s => s.StartsWith("If it's private, sign in to GitHub first", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Interactive);
        Clones(transport).Should().Be(1);
    }

    [TestMethod]
    [DataRow("git@github.com:octo/private.git", false)]
    [DataRow("octo/private", true)]
    public async Task A_failed_clone_signed_in_or_not_from_github_over_https_offers_nothing(string repo, bool signedIn)
    {
        var host = new Host(mayAsk: false);
        var transport = NoRepoYet(host, gh: true, signedIn: signedIn);

        (await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: repo, Yes: true))).Should().Be(SetupRun.NoRepo);

        host.Said.Should().NotContain(s => s.Contains("If it's private"));
        Clones(transport).Should().Be(1);
    }

    [TestMethod]
    public async Task A_cancelled_sign_in_leaves_setup_going_without_github()
    {
        var host = new Host();
        var transport = NoRepoYet(host, signsIn: false, gh: true);

        var account = await new SetupRun(transport, host).SignInToGitHubAsync(firstRun: true);

        account.Login.Should().BeNull();
        host.Asked.Should().ContainSingle().Which.Should().Contain("signs you in with the GitHub CLI");
        host.Said.Last().Should().Be("Not signed in to GitHub, so setup carries on without it. HermitCrab offers it again at the next start.");
        host.Holding.Should().BeFalse();
    }

    /// <summary>From the save step the person asked to sign in, so a gh that's here goes straight to its sign-in.</summary>
    [TestMethod]
    public async Task Signing_in_from_the_save_step_asks_only_before_installing()
    {
        var host = new Host(mayAsk: false);
        var transport = NoRepoYet(host, gh: true);

        (await new SetupRun(transport, host).SignInToGitHubAsync(firstRun: false)).Login.Should().Be("octo");

        host.Said.Should().NotContain(s => s.Contains("save step"));
    }

    [TestMethod]
    [DataRow(true, true, false, false, false)]
    [DataRow(false, false, false, false, false)]
    [DataRow(false, true, true, false, false)]
    [DataRow(false, true, false, true, false)]
    [DataRow(false, true, false, false, true)]
    public async Task It_isnt_asked_with_yes_without_a_terminal_when_asked_before_with_a_repo_or_signed_in(
        bool yes, bool terminal, bool asked, bool repo, bool signedIn)
    {
        var host = new Host(mayAsk: false, terminal: terminal);
        if (asked)
        {
            host.Remembered.Add(SetupRun.AskedGitHub);
        }

        var transport = NoRepoYet(host, gh: signedIn);
        if (repo)
        {
            transport.WithFile($"{ChezmoiSource}/.git/HEAD", "ref: refs/heads/main\n");
        }

        if (signedIn)
        {
            await transport.RunAsync(GitHub.SignIn("gh"));
        }

        await new SetupRun(transport, host).GitHubAsync(null, yes);

        host.Said.Should().BeEmpty();
        host.Remembered.Should().HaveCount(asked ? 1 : 0);
        transport.Calls.Should().NotContain(c => c.Arguments.SequenceEqual(new[] { "install", "gh" }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task An_explicit_check_accepts_working_access_without_login_or_installation(bool optedIn)
    {
        var host = new Host(mayAsk: false);
        var transport = NoRepoYet(host, signedIn: true, onePassword: true)
            .Expect("/bin/sh", ["-c"], Results.Fail("app missing"))
            .Expect("op", ["vault", "list"], Results.Ok("private vault name"));

        await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: "octo/private", OnePassword: optedIn));

        var calls = transport.Calls.ToList();
        var source = calls.FindIndex(c => c.Arguments.Contains("source-path"));
        source.Should().BeGreaterThanOrEqualTo(0);
        if (optedIn)
        {
            var check = calls.Single(c => c.Arguments is ["vault", "list"]);
            calls.IndexOf(check).Should().BeLessThan(source);
            check.Interactive.Should().BeFalse();
            check.OnOutputLine.Should().BeNull();
            host.Said.Should().NotContain(s => s.Contains("private vault name"));
        }
        else
        {
            calls.Should().NotContain(c => c.Executable == "op");
        }
    }

    [TestMethod]
    [DataRow(".chezmoi.toml.tmpl", "{{onepasswordRead .url}}", true)]
    [DataRow("dot_config/app.tmpl", "{{ (onepassword \"id\").title }}", true)]
    [DataRow(".chezmoitemplates/shared", "{{- $key := onepasswordItemFields \"item\" -}}", true)]
    [DataRow("home/.chezmoitemplates/shared", "{{ onepasswordRead .url }}", true)]
    [DataRow("home/.chezmoiscripts/bootstrap", "op read \"$ref\"", true)]
    [DataRow("run_once_login", "op read \"$ref\"", true)]
    [DataRow("tools/bootstrap.ps1", "$env:X = 'op://v/item/field'", true)]
    [DataRow("dot_gitconfig.tmpl", "# Set up 1Password first", false)]
    [DataRow("README.md", "op read op://v/item/field", false)]
    [DataRow("Brewfile", "cask \"1password\"", false)]
    [DataRow("hermitcrab.yaml", "note: Get secrets from op://v/item/field", false)]
    public async Task Onepassword_detection_uses_git_on_source_files_without_rendering_them(string path, string content, bool expected)
    {
        var local = new LocalTransport();
        var found = await local.WithTempDirectoryAsync(async source =>
        {
            var file = Path.Combine(source, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await local.WriteFileAsync(file, content);
            return await OnePassword.UsedAsync(local, source);
        });

        found.Should().Be(expected);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public async Task Only_an_interactive_setup_of_a_matching_repo_checks_access(bool matches, bool yes)
    {
        var host = new Host(mayAsk: false);
        var transport = new FakeTransport()
            .WithFile("/repo/hermitcrab.yaml", "items: [")
            .Expect("git", ["-C", "/repo", "grep"], matches ? Results.Ok() : Results.Fail(""))
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["--version"], Results.Ok("2.32.0"))
            .Expect("op", ["vault", "list"], Results.Ok("private vault"));

        await new SetupRun(transport, host).MachineAsync("/repo", new SetupOptions(Yes: yes));

        transport.Calls.Count(c => c.Arguments.Contains("vault")).Should().Be(matches && !yes ? 1 : 0);
        host.Said.Should().NotContain(s => s.Contains("private vault"));
    }

    [TestMethod]
    public async Task A_cloned_repo_that_needs_onepassword_resumes_init_locally_only_once()
    {
        var host = new Host(mayAsk: false);
        var transport = NoRepoYet(host, signedIn: true, onePassword: true,
                clone: Results.Fail("chezmoi: error calling onepasswordRead: op://private/item/field"), clonedLocally: true)
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["vault", "list"], Results.Ok());
        var source = ChezmoiSource;
        var result = await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: "octo/private"));

        result.Should().Be(SetupRun.Left);
        var calls = transport.Calls.Where(c => c.Arguments.Contains("init")).ToList();
        calls.Should().HaveCount(2);
        calls.Last().Arguments.Should().Equal("--source", source, "--no-tty", "init");
        transport.Calls.Count(c => c.Arguments.Contains("vault")).Should().Be(1);
        host.Said.Should().NotContain(s => s.Contains("op://"));
    }

    [TestMethod]
    public async Task Declining_a_retry_stops_before_the_repo_and_keeps_diagnostics_private()
    {
        var host = new Host(respond: q => q.StartsWith("Ready to check", StringComparison.Ordinal));
        var transport = NoRepoYet(host, onePassword: true)
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["vault", "list"], Results.Fail("private diagnostics"));

        var code = await new SetupRun(transport, host).RunAsync(new SetupOptions(Repo: "octo/private", OnePassword: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("source-path") || c.Arguments.Contains("init"));
        host.Said.Should().NotContain(s => s.Contains("private diagnostics"));
        host.Asked.Last().Should().EndWith("Try again?");
    }

    /// <summary>With no account, op vault list asks on the terminal whether to add one (op 2.42, stdin closed), and what's
    /// typed never reaches it: op account list says so first, without asking, and the vault check isn't run.</summary>
    [TestMethod]
    [DataRow("[]", false)]
    [DataRow("", false)]
    [DataRow("""[{"url":"my.1password.com"}]""", true)]
    public async Task With_no_account_the_access_check_never_runs_op_where_it_would_ask(string accounts, bool checksVaults)
    {
        var host = new Host(respond: _ => false);
        var transport = new FakeTransport()
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["--version"], Results.Ok("2.42.0"))
            .Expect("op", ["account", "list", "--format", "json"], Results.Ok(accounts))
            .Expect("op", ["vault", "list"], Results.Fail("no access"));

        (await new SetupRun(transport, host).SetUpOnePasswordAsync()).Should().BeFalse();

        transport.Calls.Count(c => c.Arguments is ["account", "list", ..]).Should().Be(1);
        transport.Calls.Count(c => c.Arguments is ["vault", "list"]).Should().Be(checksVaults ? 1 : 0);
        transport.Calls.Should().OnlyContain(c => c.Executable != "op" || !c.Interactive);
        host.Said.Should().Contain(s => s.Contains("Integrate with 1Password CLI"));
    }

    /// <summary>A service account or Connect server signs op in from the environment, with no account listed: the vault
    /// check decides, not the empty account list.</summary>
    [TestMethod]
    [DataRow("OP_SERVICE_ACCOUNT_TOKEN")]
    [DataRow("OP_CONNECT_TOKEN")]
    public async Task A_token_in_the_environment_leaves_access_to_the_vault_check(string variable)
    {
        var transport = new FakeTransport()
            .Expect("op", ["account", "list", "--format", "json"], Results.Ok("[]"))
            .Expect("op", ["vault", "list"], Results.Ok());

        (await OnePassword.HasAccessAsync(transport, environment: name => name == variable ? "a-token" : null)).Should().BeTrue();

        transport.Calls.Count(c => c.Arguments is ["vault", "list"]).Should().Be(1);
        transport.Calls.Count(c => c.Arguments is ["account", "list", ..]).Should().Be(0);
    }

    [TestMethod]
    public async Task Only_confirmed_missing_casks_install_then_a_timed_out_check_can_be_retried()
    {
        var installed = new List<string>();
        var checks = 0;
        var host = new Host(respond: q => checks < 2);
        var transport = new FakeTransport()
            .Expect("/bin/sh", ["-c"], _ => installed.Contains("1password") ? Results.Ok() : Results.Fail(""))
            .Expect("op", ["--version"], _ => installed.Contains("1password-cli") ? Results.Ok("2.32.0") : Results.NotStarted())
            .Expect("brew", ["--version"], Results.Ok("Homebrew"))
            .Expect("brew", ["install", "--cask"], c => { installed.Add(c.Arguments.Last()); return Results.Ok(); })
            .Expect("/usr/bin/open", ["-a", "1Password"], Results.Ok())
            .Expect("op", ["vault", "list"], _ => ++checks == 1 ? Results.TimedOut() : Results.Ok());

        (await new SetupRun(transport, host).SetUpOnePasswordAsync()).Should().BeTrue();

        host.Asked.First().Should().Be("Install 1Password and 1Password CLI now?");
        installed.Should().Equal("1password", "1password-cli");
        transport.Calls.Should().ContainSingle(c => c.Executable == "/usr/bin/open");
        checks.Should().Be(2);
    }

    [TestMethod]
    [DataRow("msix", false, true, "")]
    [DataRow("msix", true, true, @"explorer.exe shell:AppsFolder\Agilebits.1Password_amwd9z03whsfe!Agilebits.OnePassword")]
    [DataRow("classic", true, true, @"C:\Program Files\1Password\app\8\1Password.exe")]
    [DataRow("missing", false, false, "")]
    [DataRow("missing", true, false, "")]
    [DataRow("helper-only", true, false, "")]
    public async Task Windows_onepassword_recognizes_the_registered_app_and_launches_only_the_desktop_entry(
        string installation, bool launch, bool found, string expected)
    {
        // Run the real PowerShell with simulated Windows registrations and an inert launcher.
        var request = Prerequisites.OnePasswordApp(WindowsTarget, launch);
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $env:ProgramFiles = 'C:\Program Files'
            $env:LOCALAPPDATA = 'C:\Users\tester\AppData\Local'
            function Test-Path($LiteralPath, $PathType) {
                return '{{installation}}' -eq 'classic' -and $LiteralPath -eq 'C:\Program Files\1Password\app\8\1Password.exe'
            }
            function Get-AppxPackage($Name) {
                if ('{{installation}}' -in 'msix','helper-only' -and $Name -eq 'Agilebits.1Password') {
                    [pscustomobject]@{ PackageFamilyName = 'Agilebits.1Password_amwd9z03whsfe'; PackageFullName = 'installed'; Status = 'Ok' }
                }
            }
            function Get-AppxPackageManifest($Package) {
                if ($Package -ne 'installed') { throw 'Unexpected package' }
                $apps = @([pscustomobject]@{ Executable = '1Password-BrowserSupport.exe'; Id = 'Helper' })
                if ('{{installation}}' -eq 'msix') {
                    $apps += [pscustomobject]@{ Executable = '1Password.exe'; Id = 'Agilebits.OnePassword' }
                }
                @{ Package = @{ Applications = @{ Application = $apps } } }
            }
            function Start-Process($FilePath, $ArgumentList) { "$FilePath $ArgumentList" }
            {{request.Arguments[^1]}}
            """;
        var result = await new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command", script));
        if (result.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows 1Password check needs PowerShell.");
        }

        result.Ok.Should().Be(found, "PowerShell reported {0}", result.Stderr);
        result.Stdout.Trim().Should().Be(expected);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Windows_offers_only_the_missing_cli_and_checks_again_after_install(bool accept)
    {
        var installed = false;
        var host = new Host(respond: q => accept && !q.Contains("Try again"));
        var transport = new FakeTransport { Target = WindowsTarget }
            .Expect(c => c.Executable == "powershell" && c.Arguments.Last().Contains("1Password.exe"), Results.Ok())
            .Expect("powershell", [], Results.Ok(@"C:\Windows"))
            .Expect("winget", ["--version"], Results.Ok("1.30"))
            .Expect("winget", ["install", "--id", "AgileBits.1Password.CLI", "-e"], _ => { installed = true; return Results.Ok(); })
            .Expect("op", ["--version"], _ => installed ? Results.Ok("2.32.0") : Results.NotStarted())
            .Expect("op", ["vault", "list"], Results.Ok());

        (await new SetupRun(transport, host).SetUpOnePasswordAsync()).Should().Be(accept);

        host.Asked.First().Should().Be("Install 1Password CLI now?");
        installed.Should().Be(accept);
        transport.Calls.Count(c => c.Arguments.Contains("vault")).Should().Be(accept ? 1 : 0);
    }

    [TestMethod]
    public async Task Onepassword_never_runs_unattended()
    {
        var host = new Host(mayAsk: false);
        var transport = new FakeTransport();
        var run = new SetupRun(transport, host);
        (await run.RunAsync(new SetupOptions(Yes: true, OnePassword: true))).Should().Be(SetupRun.Left);
        (await new SetupRun(transport, new Host(mayAsk: false, terminal: false)).SetUpOnePasswordAsync()).Should().BeFalse();
        transport.Target = transport.Target with { Session = SessionKind.Ssh };
        (await run.SetUpOnePasswordAsync()).Should().BeFalse();
        transport.Calls.Should().BeEmpty();
    }

    private static readonly Engine.Transport.TargetInfo WindowsTarget = new(Engine.Transport.TargetOs.Windows, "Windows 11", "x64", "winbox", "tester",
        @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "Fake.");

    // Windows with WinGet, git and chezmoi; winget configure is off, and --enable leaves it as it was.
    private static FakeTransport WingetConfigureOff() => new FakeTransport { Target = WindowsTarget }
        .Expect("winget", ["configure", "list"], Results.Fail("Extended features are not enabled.", Prerequisites.WingetPackageIsStub))
        .Expect("winget", ["configure", "--enable"], Results.Fail("Operation aborted", unchecked((int)0x80004004)))
        .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"))
        .Expect("powershell", [], Results.Ok(@"C:\Windows" + "\n"));

    [TestMethod]
    public async Task On_windows_turning_on_winget_configure_is_offered_with_the_prerequisites_once()
    {
        var host = new Host(answer: false);
        var transport = WingetConfigureOff();
        var run = new SetupRun(transport, host);

        (await run.PrerequisitesAsync(yes: false)).Should().BeTrue("setup goes on without it");
        (await run.PrerequisitesAsync(yes: false)).Should().BeTrue();

        host.Asked.Should().Equal("Turn on WinGet configure now? Turning on WinGet configure can take several minutes.");
        host.Remembered.Should().Equal(SetupRun.AskedWingetConfigure);
        transport.Calls.Count(c => c.Arguments.Contains("configure")).Should().Be(1, "the second start doesn't look again");
    }

    [TestMethod]
    public async Task Winget_configure_that_wont_turn_on_doesnt_stop_setup_and_isnt_offered_again()
    {
        var host = new Host();
        var transport = WingetConfigureOff();

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();

        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("--enable"));
        host.Said.Should().Contain(s => s.Contains("ended with: Operation aborted, and it still isn't on."));
        host.Remembered.Should().Equal(SetupRun.AskedWingetConfigure);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task With_yes_or_without_a_terminal_winget_configure_isnt_looked_at(bool yes, bool terminal)
    {
        var host = new Host(mayAsk: false, terminal: terminal);
        var transport = WingetConfigureOff();

        (await new SetupRun(transport, host).PrerequisitesAsync(yes)).Should().BeTrue();

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("configure"));
        host.Said.Should().BeEmpty();
    }

    [TestMethod]
    public void The_question_says_what_is_installed_and_what_is_turned_on()
    {
        var git = new Prerequisite("git", PrerequisiteState.Missing, "", [new InstallCommand("x", ["x"], [])]);
        var configure = new Prerequisite(Prerequisites.WingetConfigure, PrerequisiteState.Missing, "", [new InstallCommand("y", ["y"], [])]) { Feature = true };

        SetupRun.Question(new PrerequisitePlan([git, configure]), WindowsTarget).Should().Be(
            "Install git and turn on WinGet configure now? Turning on WinGet configure can take several minutes.");
        SetupRun.Question(new PrerequisitePlan([git]), WindowsTarget).Should().Be("Install git now?");
    }

    private sealed class Judging(Func<CatalogItem, ItemResult> judge) : IBackend
    {
        public string Name => "judging";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(judge)]);
    }

    private static readonly OtherInstall HomebrewPython = new("Homebrew", "python@3.13 3.13.9", "brew uninstall python@3.13");

    /// <summary>Windows, not elevated, with Python's install manager not there, which waits on an administrator (#16's
    /// NeedsPerson), and the items given. <paramref name="others"/> are other installs of Python the check found.</summary>
    private static (FakeTransport Transport, Workspace Workspace) WaitingOnAnAdministrator(IReadOnlyList<OtherInstall> others, params CatalogItem[] items)
    {
        const string Script = ".chezmoiscripts/run_onchange_after_install-python-manager.ps1.tmpl";
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Ssh, "Logged in over SSH.") { IsElevated = false },
        }
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(Script + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": { "C:/Users/tester/.chezmoiscripts/install-python-manager.ps1": {} }, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var python = Item(new SpecItem("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14", Os = [Engine.Transport.TargetOs.Windows] });
        var checker = new Checker([new Judging(i => i.Id == "python"
            ? new ItemResult(i, ItemState.Missing, "Not installed: pymanager isn't there.")
            {
                NeedsPerson = PersonNeeded.Administrator,
                Toolchain = new ToolchainFindings(ItemState.Missing, others),
            }
            : new ItemResult(i, i.Kind == ItemKind.Manual ? ItemState.Manual : ItemState.Missing, $"{i.Id} isn't there."))]);
        return (transport, new Workspace(Context(transport), [python, .. items], [], checker: checker));
    }

    /// <summary>The plan setup shows before it asks names the item, with what an administrator runs (#16's refusal).</summary>
    [TestMethod]
    public async Task The_plan_names_the_python_item_that_waits_on_an_administrator()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([]);
        var host = new Host(mayAsk: false, terminal: false);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        host.Said.Should().Contain(s => s.StartsWith("  python: Can't fix: ", StringComparison.Ordinal) && s.Contains("As an administrator, run in PowerShell:"));
    }

    /// <summary>John's rule, 2026-12-01: what waits on a person doesn't fail setup, and the summary names it with what
    /// that person runs.</summary>
    [TestMethod]
    public async Task Left_with_only_a_manual_step_and_what_waits_on_an_administrator_exits_0_and_names_it_with_the_commands()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([], Item(new SpecItem("signin", ItemKind.Manual)));
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain(s => s.StartsWith("  needs an administrator: python. Can't fix: ", StringComparison.Ordinal)
            && s.Contains("As an administrator, run in PowerShell:") && s.Contains("Then, as you: chezmoi"));
        host.Said.Should().NotContain(s => s.StartsWith("  left:", StringComparison.Ordinal));
    }

    /// <summary>A built-in administrator setting not in place is drifted, waiting on an administrator, as Python's
    /// installer is: setup names it and doesn't fail, and never sets it, even on the Windows desktop. Only its own yes in
    /// HermitCrab does.</summary>
    [TestMethod]
    public async Task An_administrator_setting_not_in_place_waits_on_a_person_and_setup_never_sets_it()
    {
        var choice = TweakCatalog.LibraryFor(Engine.Transport.TargetOs.Windows).Single(t => t.Id == "windows-widgets-blocked");
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows 11 Pro", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "On the desktop."),
        }
            .Expect(c => c.Arguments.LastOrDefault() == choice.Check, Results.Fail(""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var widgets = Item(new SpecItem("widgets", ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check });
        var workspace = new Workspace(Context(transport), [widgets], [], checker: new Checker([new SettingBackend()]));
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain($"  needs an administrator: widgets. Can't fix: {MachineSetting.OnlyItsOwnYes}");
        host.Said.Should().NotContain(s => s.StartsWith("  left:", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Executable.Contains("reg", StringComparison.OrdinalIgnoreCase)
            || c.Arguments.Any(a => a.Contains("reg.exe", StringComparison.OrdinalIgnoreCase)), "nothing is elevated: no script sets it, and reg.exe runs only after its own yes");
    }

    [TestMethod]
    public async Task An_ordinary_missing_item_beside_it_still_exits_1()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([], Item(new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_caps.sh" }));
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: caps is missing.", StringComparison.Ordinal));
    }

    /// <summary>The administrator's commands don't take Homebrew's Python away: removing it is a person's other job, which
    /// setup counts as left, so it still fails setup.</summary>
    [TestMethod]
    public async Task Waiting_on_an_administrator_but_also_drifted_by_another_install_still_exits_1()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([HomebrewPython]);
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: python is missing.", StringComparison.Ordinal));
    }

    /// <summary>Found on the final Windows VM run: the MSI the apply ran added C:\Program Files\PyManager\ to the machine
    /// PATH, and setup's own check, still on the PATH from before the apply, called Python ok where a later status, in a
    /// new shell, saw drift. The check after the apply sees the PATH a new shell would.</summary>
    [TestMethod]
    public async Task The_check_after_the_apply_sees_the_path_the_apply_left()
    {
        const string PyManager = @"C:\Program Files\PyManager\";
        var applied = false;
        var host = new Host(mayAsk: false, terminal: false) { Path = @"C:\Windows" };
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "Fake."),
        }
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("apply"), _ => { applied = true; return Results.Ok(); })
            .Expect("powershell", [], _ => Results.Ok((applied ? $@"C:\Windows;{PyManager}" : @"C:\Windows") + "\n"));
        var python = Item(new SpecItem("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14" });
        var checker = new Checker([new Judging(i => host.Path!.Contains(PyManager)
            ? new ItemResult(i, ItemState.Drifted, "Also installed by the install manager's shim on PATH.")
            : new ItemResult(i, applied ? ItemState.Ok : ItemState.Missing, "Installed."))]);
        var workspace = new Workspace(Context(transport), [python], [], checker: checker);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        host.Path.Should().Be($@"C:\Windows;{PyManager}");
        code.Should().Be(SetupRun.Left, "checked as a new shell sees it, python is drifted");
        workspace.Context.Fleet.LastResult("python")!.Value.State.Should().Be(ItemState.Drifted, "the fleet file records what the fresh check saw");
    }
}
