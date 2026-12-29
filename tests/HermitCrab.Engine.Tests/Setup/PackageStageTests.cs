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

[TestClass]
public sealed class PackageStageTests
{
    private sealed class Installed(HashSet<string> ids) : IBackend
    {
        public string Name => "packages";
        public bool Handles(CatalogItem item) => item.Kind == ItemKind.Package;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, ids.Contains(i.Id) ? ItemState.Ok : ItemState.Missing, i.Id))]);
    }

    [TestMethod]
    [DataRow(TargetOs.Windows)]
    [DataRow(TargetOs.MacOS)]
    public async Task Shared_package_files_are_split_and_later_stages_wait_across_resume(TargetOs os)
    {
        var windows = os == TargetOs.Windows;
        var backend = windows ? "winget" : "brew";
        var yaml = $$"""
            items:
              - {id: editor, kind: package, backend: {{backend}}, stage: 30}
              - {id: cloud, kind: package, backend: {{backend}}, stage: 20, setup-wait: true, setup-check: ready, sync-root: ~/Cloud, sync-first: [settings.json]}
              - {id: git, kind: package, backend: {{backend}}, stage: 10}
              - {id: other, kind: package, backend: {{backend}}, stage: 5, profiles: elsewhere}
            """;
        var config = windows ? RepoSetup.WingetConfiguration([("cloud", "winget"), ("editor", "winget"), ("git", "winget")])
            : "cask \"cloud\"\ncask \"editor\"\nbrew \"git\"\n";
        var path = windows ? Repo + @"\configuration.dsc.yaml" : Repo + "/Brewfile";
        var source = windows ? WingetConfigurationParser.Parse(config).ToNativeSource() : BrewfileParser.Parse(config);
        var installed = new HashSet<string>();
        var calls = new List<string>();
        var ready = false;
        var transport = new FakeTransport().WithFile(path, config);
        transport.Target = transport.Target with { Os = os };
        transport.Expect(c => c.Arguments.Contains("status") || c.Arguments.Contains("managed"), Results.Ok())
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            .Expect(c => c.Arguments.Contains("ready"), _ => ready ? Results.Ok() : Results.Fail("Sign in"))
            .Expect(c => c.Environment?.ContainsKey("HERMITCRAB_SYNC_PATH") == true, c =>
            {
                calls.Add(c.Environment!["HERMITCRAB_SYNC_PATH"]);
                return Results.Ok();
            })
            .Expect(c => c.Arguments.Contains("apply"), c =>
            {
                if (c.Environment is null)
                {
                    calls.Add("all");
                }
                else
                {
                    var file = transport.Files[c.Environment["HERMITCRAB_STAGE_FILE"]];
                    var id = windows ? WingetConfigurationParser.Parse(file).Packages.Single().PackageId
                        : BrewfileParser.Parse(file).Entries.Single().Id;
                    calls.Add(id);
                    installed.Add(id);
                }

                return Results.Ok();
            });
        var workspace = new Workspace(Context(transport), BuildCatalog(yaml, source), [], checker: new Checker([new Installed(installed)]));

        var first = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);
        first.PausedFor!.Id.Should().Be("cloud");
        calls.Should().Equal("git", "cloud");
        transport.Files.Keys.Should().NotContain(p => p.StartsWith("temp-"));
        transport.Files[path].Should().Be(config);

        ready = true;
        var second = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);
        second.Ok.Should().BeTrue();
        calls.Should().Equal("git", "cloud", "settings.json", "editor", "all");
        transport.Files.Keys.Should().NotContain(p => p.StartsWith("temp-"));
    }

    [TestMethod]
    public async Task A_package_missing_after_full_apply_is_reported_in_the_final_counts()
    {
        var item = Item(new SpecItem("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 10 });
        var workspace = new Workspace(Context(new FakeTransport()), [item], []);
        var missing = new ItemResult(item, ItemState.Missing, "Missing after apply.");
        var outcome = await MachineSetup.FinishAsync(workspace, new(true, "Applied.", ""), [missing],
            null, default, afterFullApply: true);

        outcome.PausedFor.Should().BeNull();
        outcome.Left.Should().Equal(missing);
        outcome.Ok.Should().BeFalse();
    }

    [TestMethod]
    public async Task Temporary_directory_cleanup_does_not_override_the_stage_result()
    {
        var result = await new LocalTransport().WithTempDirectoryAsync(path =>
        {
            Directory.Delete(path);
            return Task.FromResult("installed");
        });
        result.Should().Be("installed");
    }

    [TestMethod]
    public async Task Real_chezmoi_runs_the_stage_script_with_only_the_requested_entries()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var local = new LocalTransport();
        var target = await local.DescribeAsync();
        var probe = await ToolLocator.RunAsync(local, ToolLocator.Chezmoi(target), exe => CommandRequest.Of(exe, "--version"), default);
        if (probe.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The stage integration check needs chezmoi.");
        }

        var fake = new FakeTransport().WithFile(Repo + "/Brewfile", "brew \"git\"\ncask \"dropbox\"\n");
        IReadOnlyDictionary<string, string>? files = null;
        fake.Expect(c => c.Arguments.Contains("apply"), _ => { files = fake.Files; return Results.Ok(); });
        var item = Item(new SpecItem("dropbox", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 20 });
        var outcome = await PackageStage.InstallAsync(Context(fake), [new ItemResult(item, ItemState.Missing, "")], false, default);
        outcome.Ok.Should().BeTrue();
        var apply = fake.Calls.Single();
        var directory = apply.Arguments[apply.Arguments.ToList().IndexOf("--destination") + 1];

        // Replay the generated source with an inert recorder so no real package manager is invoked.
        await local.WithTempDirectoryAsync(async temp =>
        {
            foreach (var (path, contents) in files!.Where(f => f.Key.StartsWith(directory + "/", StringComparison.Ordinal)))
            {
                var text = contents;
                if (path.EndsWith("run_install.sh", StringComparison.Ordinal))
                {
                    text.Should().Contain("exec brew bundle");
                    text = text.Replace("exec brew bundle", "printf '%s' \"$HERMITCRAB_STAGE_FILE\" > \"$HERMITCRAB_STAGE_FILE.seen\"\nexit 0\n# brew bundle");
                }

                await local.WriteFileAsync(path.Replace(directory, temp), text);
            }

            var file = apply.Environment!["HERMITCRAB_STAGE_FILE"].Replace(directory, temp);
            var run = await ToolLocator.RunAsync(local, ToolLocator.Chezmoi(target), exe => apply with
            {
                Executable = exe,
                Arguments = [.. apply.Arguments.Select(a => a.Replace(directory, temp))],
                Environment = new Dictionary<string, string> { ["HERMITCRAB_STAGE_FILE"] = file },
                Interactive = false,
            }, default);
            run.Ok.Should().BeTrue("chezmoi should run the isolated script: {0}", run.Stderr);
            (await local.ReadFileAsync(file + ".seen")).Should().Be(file);
            (await local.ReadFileAsync(file)).Should().Be("cask \"dropbox\"\n");
            return true;
        });
    }

    [TestMethod]
    public async Task Windows_checks_and_launch_commands_parse_without_running_any_launcher()
    {
        var scripts = BuildCatalog(Fixture.Read("cloud-windows.yaml")).Where(i => i.Item.SetupWait)
            .Concat(BuildCatalog(Fixture.Read("tailscale-own-check.yaml")).Where(i => i.Id == "Tailscale.Tailscale"))
            .SelectMany(i => new[] { i.Item.SetupCheck!, i.Item.SetupLaunch! });
        var script = string.Join('\n', scripts.Select(s =>
            $"[void][scriptblock]::Create('{s.Replace("'", "''")}')"));
        var run = await new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference = 'Stop'\n" + script));
        if (run.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows examples need PowerShell.");
        }

        run.Ok.Should().BeTrue("the scripts must parse: {0}", run.Stderr);
    }

    [TestMethod]
    public void Stages_preserve_both_declarations_when_a_formula_and_cask_share_a_name()
    {
        const string docker = "brew \"docker\"\ncask \"docker\"\n";
        const string git = "brew \"git\"\n";
        var source = docker + git;

        BrewfileParser.Parse(source).Entries.Select(e => e.Id).Should().Equal("docker", "git");
        PackageStage.Brew(source, ["git"]).Should().Be(git);
        PackageStage.Brew(source, ["docker"]).Should().Be(docker);
    }

    [TestMethod]
    public void Stages_keep_native_package_options_and_reject_unsafe_splits()
    {
        var brew = PackageStage.Brew("tap \"a/b\"\ncask_args appdir: \"~/Applications\"\ncask \"box-drive\", args: { appdir: '/Applications' }\nbrew \"git\"", ["box-drive"]);
        brew.Should().Contain("cask_args appdir: \"~/Applications\"").And.Contain("args: { appdir:").And.Contain("tap").And.NotContain("git");
        Action conditional = () => PackageStage.Brew("if OS.mac?\ncask \"box-drive\"\nend", ["box-drive"]);
        conditional.Should().Throw<InvalidDataException>();

        var config = Fixture.Read("winget/configuration.dsc.yaml");
        var selected = PackageStage.Winget(config, ["Microsoft.PowerShell"]);
        WingetConfigurationParser.Parse(selected).Packages.Single().Version.Should().Be("7.4.0.0");
        var dependent = config.Replace("id: powershell", "id: powershell\n      dependsOn: [git]");
        Action split = () => PackageStage.Winget(dependent, ["Microsoft.PowerShell"]);
        split.Should().Throw<InvalidDataException>();
    }

    [TestMethod]
    [DataRow("stage: 0, kind: package, backend: brew")]
    [DataRow("stage: -1, kind: package, backend: winget")]
    [DataRow("stage: later, kind: package, backend: brew")]
    [DataRow("stage: 10, kind: package, backend: mise")]
    [DataRow("stage: 10, kind: manual")]
    [DataRow("stage: 10, kind: setting, check: probe, apply: path")]
    public void Invalid_stages_are_diagnosed(string fields) =>
        SpecLoader.Parse($"items: [{{id: app, {fields}}}]").Ok.Should().BeFalse();

    [TestMethod]
    [DataRow("windows")]
    [DataRow("macos")]
    public void Cloud_examples_have_five_checkpoints_between_essentials_and_editor(string platform)
    {
        var items = BuildCatalog(Fixture.Read($"cloud-{platform}.yaml")).Select(i => i.Item).ToList();
        var checks = items.Where(i => i.SetupWait).ToList();
        var cloud = SetupStages.With([]).Single(s => s.Purpose == "Install cloud sync").Number;
        checks.Select(i => i.Stage).Should().Equal(Enumerable.Repeat(cloud, 5), "they're the stage the add screen suggests for cloud sync");
        items.First().Stage.Should().BeLessThan(cloud!.Value);
        items.Last().Stage.Should().BeGreaterThan(cloud.Value);
        checks.Should().OnlyContain(i => i.SetupCheck != null && i.SetupLaunch != null);
        checks.Last().Kind.Should().Be(ItemKind.Setting);
    }

    [TestMethod]
    public async Task Built_in_services_can_pause_setup_without_a_package_or_installer()
    {
        var item = BuildCatalog(Fixture.Read("cloud-macos.yaml")).Single(i => i.Id == "icloud-macos");
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains(item.Item.Check!), Results.Fail("Enable iCloud Drive."));
        var workspace = new Workspace(Context(transport), [item], []);
        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Fix.IsEmpty.Should().BeTrue();
        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);
        outcome.PausedFor!.Id.Should().Be(item.Id);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));

        var enabled = new FakeTransport().Expect(c => c.Arguments.Contains(item.Item.Check!), Results.Ok());
        var rechecked = await Checker.CheckSetupAsync(outcome.PausedFor!, Context(enabled), default);
        rechecked.State.Should().Be(ItemState.Ok);
        rechecked.Summary.Should().Be("Set up.");
    }

    [TestMethod]
    [DataRow("Dropbox (Personal)")]
    [DataRow("Dropbox (Example Team)")]
    public async Task Mac_dropbox_accepts_named_accounts_only_when_the_subfolder_exists(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var check = BuildCatalog(Fixture.Read("cloud-macos.yaml")).Single(i => i.Id == "dropbox").Item.SetupCheck!;
        var local = new LocalTransport();
        await local.WithTempDirectoryAsync(async home =>
        {
            var storage = Directory.CreateDirectory(Path.Combine(home, "Library", "CloudStorage"));
            storage.CreateSubdirectory("Dropbox Backup/Projects");
            var account = storage.CreateSubdirectory(name);
            var request = CommandRequest.Of("/bin/sh", "-c", check) with
            {
                Environment = new Dictionary<string, string> { ["HOME"] = home },
            };
            (await local.RunAsync(request)).ExitCode.Should().Be(1);
            account.CreateSubdirectory("Projects");
            (await local.RunAsync(request)).ExitCode.Should().Be(0);
            return true;
        });
    }

    [TestMethod]
    [DataRow("tailscale-app", "Running", 0, "")]
    [DataRow("tailscale-app", "Stopped", 0, "")]
    [DataRow("tailscale-app", "NeedsMachineAuth", 1, "approve this Mac")]
    [DataRow("tailscale-app", "NeedsLogin", 1, "then sign in")]
    [DataRow("tailscale-app", null, 1, "then sign in")]
    [DataRow("Tailscale.Tailscale", "Running", 0, "")]
    [DataRow("Tailscale.Tailscale", "Stopped", 0, "")]
    [DataRow("Tailscale.Tailscale", "NeedsMachineAuth", 1, "approve this PC")]
    [DataRow("Tailscale.Tailscale", "NeedsLogin", 1, "Log in")]
    [DataRow("Tailscale.Tailscale", null, 1, "Log in")]
    public async Task Tailscale_example_is_ready_once_signed_in_and_otherwise_says_what_to_do(string id, string? state, int exit, string says)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var check = BuildCatalog(Fixture.Read("tailscale-own-check.yaml")).Single(i => i.Id == id).Item.SetupCheck!;
        var local = new LocalTransport();
        await local.WithTempDirectoryAsync(async bin =>
        {
            // A stand-in tailscale, first on PATH: the real one is never run. No state is one that can't reach its app.
            var cli = Path.Combine(bin, "tailscale");
            await local.WriteFileAsync(cli, state is null ? "#!/bin/sh\nexit 1\n"
                : $"#!/bin/sh\n[ \"$*\" = \"status --json\" ] && printf '{{\\n  \"BackendState\": \"{state}\",\\n  \"AuthURL\": \"\"\\n}}\\n'\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var request = id == "tailscale-app" ? CommandRequest.Of("/bin/sh", "-c", check)
                : CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command", check);
            var run = await local.RunAsync(request with
            {
                Environment = new Dictionary<string, string> { ["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}" },
            });
            if (run.Failure == CliFailure.NotStarted)
            {
                Assert.Inconclusive("The Windows example needs PowerShell.");
            }

            run.ExitCode.Should().Be(exit, run.Stderr);
            if (says.Length == 0)
            {
                run.Stdout.Should().BeEmpty();
            }
            else
            {
                run.Stdout.Should().Contain(says);
            }
            return true;
        });
    }

    [TestMethod]
    public async Task Mac_checks_require_the_expected_subfolder_in_the_correct_account()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var checks = BuildCatalog(Fixture.Read("cloud-macos.yaml")).Where(i => i.Item.SetupWait);
            string[] roots = ["CloudStorage/Dropbox", "CloudStorage/OneDrive-Personal", "CloudStorage/GoogleDrive-you@example.com/My Drive",
                "CloudStorage/Box-Box", "Mobile Documents/com~apple~CloudDocs"];
            foreach (var (item, root) in checks.Zip(roots))
            {
                var folder = temp.CreateSubdirectory("Library/" + root);
                var request = CommandRequest.Of("/bin/sh", "-c", item.Item.SetupCheck!) with
                {
                    Environment = new Dictionary<string, string> { ["HOME"] = temp.FullName },
                };
                var local = new LocalTransport();
                (await local.RunAsync(request)).ExitCode.Should().Be(1);
                folder.CreateSubdirectory("Projects");
                (await local.RunAsync(request)).ExitCode.Should().Be(0);
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
