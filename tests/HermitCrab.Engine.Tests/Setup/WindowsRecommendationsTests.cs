using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Library;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class WindowsRecommendationsTests
{
    private static readonly IReadOnlyDictionary<string, Tweak> Catalog =
        TweakCatalog.LibraryFor(TargetOs.Windows).ToDictionary(t => t.Id, StringComparer.Ordinal);

    private static FakeTransport Windows() => new()
    {
        Target = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" },
    };

    private static SpecItem Setting(Tweak tweak) =>
        new(tweak.Id, ItemKind.Setting) { Tweak = tweak.Id, TweakVersion = tweak.Version, Check = tweak.Check, Os = [TargetOs.Windows] };

    [TestMethod]
    public void Inventory_covers_the_pinned_features_and_every_recommended_component_resolves_once()
    {
        using var json = JsonDocument.Parse(PublishedLibraryTests.BuiltInBytes());
        json.RootElement.GetProperty("sources").GetProperty("Raphire/Win11Debloat").GetString().Should().Be(WindowsRecommendations.Revision);
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "windows-settings.md"))
            .Where(l => l.StartsWith("| ", StringComparison.Ordinal)).Skip(2).Select(l => l.Split('|', StringSplitOptions.TrimEntries)).ToArray();
        rows.Select(r => r[1]).Should().HaveCount(113).And.OnlyHaveUniqueItems();
        rows.Count(r => r[3] != "-").Should().Be(86);
        rows.Where(r => r[2] == "Yes").Select(r => r[1]).Should().BeEquivalentTo(
            "DisableTelemetry", "DisableSuggestions", "DisableEdgeAds", "DisableLockscreenTips", "DisableBing",
            "DisableStoreSearchSuggestions", "DisableCopilot", "DisableRecall", "DisableAISvcAutoStart", "DisableWidgets",
            "HideChat", "ShowKnownFileExt", "Hide3dObjects", "DisableModernStandbyNetworking");

        static IEnumerable<string> Ids(string[] row) => row[3].Split(' ').Select(id => "windows-" + id);
        var mapped = rows.Where(r => r[3] != "-").SelectMany(Ids).ToHashSet(StringComparer.Ordinal);
        mapped.Except(Catalog.Keys).Should().BeEmpty();
        Catalog.Values.Where(t => t.MachineSlot != null && t.Category != "Administrator").Select(t => t.Id).Except(mapped).Should().BeEmpty();
        WindowsRecommendations.TweakIds.Should().HaveCount(65).And.BeEquivalentTo(rows.Where(r => r[2] == "Yes").SelectMany(Ids));
        var selected = WindowsRecommendations.TweakIds.Select(id => Catalog[id]).ToList();
        selected.Select(t => t.Slot).Should().OnlyHaveUniqueItems();
        selected.Should().OnlyContain(t => !t.Id.Contains('@') && t.Os == "windows");
        WindowsRecommendations.Notes.Should().Contain(n => n.Contains("restore point", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Recall_pin_and_click_to_do_leave_snapshot_capture_unchanged_in_the_preset_and_entire_catalog()
    {
        WindowsRecommendations.TweakIds.Should().Contain("windows-recall-pin-hidden")
            .And.Contain("windows-click-to-do-off").And.Contain("windows-click-to-do-device-off");
        var pin = Catalog["windows-recall-pin-hidden"];
        pin.Undo!.Registry.Should().ContainSingle().Which.Name.Should().Be("RecallPin");
        pin.Set.Should().Contain("-Name 'RecallPin' -Value 0");
        pin.Description.Should().Contain("does not stop snapshot collection");
        WindowsRecommendations.Notes.Should().Contain(n => n.Contains("Snapshot policies are skipped", StringComparison.Ordinal));

        foreach (var tweak in LibraryLoader.BuiltIn.Settings.Concat(MachineSetting.Library))
        {
            (tweak.Check + tweak.Set).Should().NotMatchRegex(
                @"(?i)DisableAIDataAnalysis|AllowRecallEnablement|TurnOffSavingSnapshots|SubmitSamplesConsent|PreventDeviceEncryption",
                tweak.Id);
        }
    }

    [TestMethod]
    public void Distinct_registry_targets_have_one_owner_and_script_choices_never_elevate()
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tweak in Catalog.Values.Where(t => t.HasScript))
        {
            tweak.Set.Should().NotMatchRegex(@"(?i)HKLM|HKEY_LOCAL_MACHINE|HKEY_USERS|runas|reg\.exe|Remove-Item\s|Invoke-");
            foreach (var value in tweak.Undo!.Registry!)
            {
                var target = value.Path + "\\" + value.Name;
                owners.TryAdd(target, tweak.Slot);
                owners[target].Should().Be(tweak.Slot, target);
                value.Path.Should().StartWith(@"HKCU:\");
                tweak.Check.Should().Contain(value.Name, tweak.Id);
            }
        }
    }

    [TestMethod]
    public void Legacy_and_current_Bing_flags_are_separate_and_3d_objects_is_a_user_override()
    {
        WindowsRecommendations.TweakIds.Should().Contain("windows-bing-search-off").And.Contain("windows-search-suggestions-off")
            .And.Contain("windows-cortana-off").And.Contain("windows-cortana-consent-off").And.Contain("windows-3d-objects-hidden");
        Catalog["windows-bing-search-off"].Set.Should().Contain("-Name 'BingSearchEnabled' -Value 0");
        Catalog["windows-search-suggestions-off"].Check.Should().Contain(@"HKEY_CURRENT_USER\SOFTWARE\Policies\Microsoft\Windows\Explorer', 'DisableSearchBoxSuggestions', $null), 1");
        Catalog["windows-3d-objects-hidden"].Set.Should().Contain(@"Explorer\HideMyComputerIcons' -Name '{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}' -Value 1");
        WindowsRecommendations.TweakIds.Should().NotContain("windows-standby-fix-off");
        Catalog["windows-standby-ac-disconnected"].Check.Should().Contain("'ACSettingIndex', $null), 0");
        Catalog["windows-standby-dc-disconnected"].Check.Should().Contain("'DCSettingIndex', $null), 0");
    }

    [TestMethod]
    public void Added_choices_share_their_slots_and_sticky_keys_keeps_the_published_dword_pin()
    {
        foreach (var slot in new[] { "taskbar-search", "open-to", "drive-letters", "start-all-apps", "alt-tab" })
        {
            var choices = Catalog.Values.Where(t => t.Slot == "windows-" + slot).ToList();
            choices.Should().HaveCount(slot == "start-all-apps" ? 3 : 4, slot);
            choices.Select(t => t.Check).Should().OnlyHaveUniqueItems();
        }

        var sticky = Catalog["windows-sticky-keys-on"];
        sticky.Version.Should().Be(2);
        sticky.Set.Should().Contain("-Value '506' -Type String");
        var pinned = LibraryLoader.BuiltIn.Settings.Single(t => t.Id == sticky.Id && t.Version == 1);
        TweakCatalog.ForSetting(Setting(pinned), TargetOs.Windows)!.Set.Should().Contain("-Value 506 -Type DWord");
        Catalog["windows-num-lock-off"].Set.Should().Contain("-band (-bnot 2L)").And.Contain("-Type String");
        Catalog["windows-num-lock-on"].Check.Should().Contain("-band 2L");
    }

    [TestMethod]
    public async Task Grouped_checks_apply_and_undo_include_every_value_and_restore_a_removed_interval()
    {
        var transport = Windows();
        var choice = Catalog["windows-feedback-frequency-never"];
        var snapshot = SettingUndo.SaveScript(choice.Undo!, TargetOs.Windows);
        foreach (var name in new[] { "NumberOfSIUFInPeriod", "PeriodInNanoSeconds" })
        {
            snapshot.Should().Contain(name);
            choice.Check.Should().Contain(name);
            choice.Set.Should().Contain(name);
        }
        choice.Set.Should().Contain("Remove-ItemProperty");
        transport.WithFile(SettingUndo.SavedFile(choice.Undo!, transport.Target),
            """
            [{"path":"HKCU:\\Software\\Microsoft\\Siuf\\Rules","name":"NumberOfSIUFInPeriod","kind":"absent"},
             {"path":"HKCU:\\Software\\Microsoft\\Siuf\\Rules","name":"PeriodInNanoSeconds","kind":"QWord","value":"5000000000"}]
            """);
        var undo = await SettingUndo.PlanAsync(transport, transport.Target, Item(Setting(choice)));
        undo!.Commands.Single().Arguments.Last().Should().Contain("Remove-ItemProperty")
            .And.Contain("-Name 'PeriodInNanoSeconds' -Value 5000000000 -Type QWord");
    }

    [TestMethod]
    public async Task New_policy_actions_only_write_the_compiled_dword_in_the_correct_hive_and_undo_it()
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var choice in MachineSetting.Library.Where(t => t.Category != "Administrator"))
        {
            var target = Windows();
            var registry = new FakeMachineRegistry
            {
                Current = choice.Id switch { "windows-ai-service-manual" => 2, "windows-desktop-spotlight-allowed" => 1, _ => null },
            };
            var previous = registry.Current;
            var spec = Setting(choice);
            choice.Set.Should().BeEmpty();
            MachineSetting.Matches(spec with { Apply = "injected" }, TargetOs.Windows).Should().BeFalse();
            MachineSetting.Matches(spec with { Check = "exit 0" }, TargetOs.Windows).Should().BeFalse();
            var check = Regex.Match(choice.Check, @"GetValue\('(HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER)\\([^']+)', '([^']+)', \$null\)(?:, ([0123])\))?");
            check.Success.Should().BeTrue(choice.Id);
            var forUser = check.Groups[1].Value == "HKEY_CURRENT_USER";
            var hive = forUser ? $@"HKU\{registry.UserSid}" : "HKLM";
            var key = check.Groups[2].Value;
            var name = check.Groups[3].Value;
            var value = check.Groups[4].Value;
            var apply = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
            apply.AllUsers.Should().Be(!forUser);
            if (choice.Id == "windows-desktop-spotlight-allowed")
            {
                choice.Check.Should().Contain("$null -ne");
                apply.Command.Should().Be($@"reg.exe delete {hive}\{key} /v {name} /f /reg:64");
            }
            else
            {
                targets.Add($@"{hive}\{key}\{name}").Should().BeTrue(choice.Id);
                apply.Command.Should().Be($@"reg.exe add {hive}\{key} /v {name} /t REG_DWORD /d {value} /f /reg:64");
            }

            (await apply.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(value.Length == 0 ? null : value[0] - '0');
            var undo = await MachineSetting.PlanAsync(target, target.Target, spec, true, registry);
            (await undo.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(previous);
            target.Files.Should().BeEmpty();
        }
    }

    [TestMethod]
    public async Task Service_requires_an_existing_automatic_installation_and_undo_refuses_forged_values()
    {
        var target = Windows();
        var spec = Setting(Catalog["windows-ai-service-manual"]);
        var registry = new FakeMachineRegistry();
        foreach (var current in new int?[] { null, -1, 0, 1, 4 })
        {
            registry.Current = current;
            (await MachineSetting.PlanAsync(target, target.Target, spec, false, registry)).Execute.Should().BeNull();
        }
        registry.Current = 2;
        var apply = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
        (await apply.Execute!()).Ok.Should().BeTrue();
        foreach (var saved in new[] { "absent", "0", "1", "4", "2 /v Other" })
        {
            target.WithFile(target.Files.Keys.Single(), saved);
            (await MachineSetting.PlanAsync(target, target.Target, spec, true, registry)).Execute.Should().BeNull();
        }
        registry.Writes.Should().Be(1);
    }

    [TestMethod]
    public async Task Generated_commands_parse_as_PowerShell_without_running_them()
    {
        const string parse = """
            $ErrorActionPreference = 'Stop'
            foreach ($script in ([Console]::In.ReadToEnd() | ConvertFrom-Json)) {
                $errors = $null
                $null = [System.Management.Automation.Language.Parser]::ParseInput($script, [ref]$null, [ref]$errors)
                if ($errors) { throw "$errors in $script" }
            }
            """;
        var scripts = Catalog.Values.SelectMany(t => new[] { t.Check, t.Set }).Concat(RepoActions.WindowsChoicesScripts()).ToArray();
        var result = await CliRunner.RunAsync("pwsh", null, ["-NoProfile", "-NonInteractive", "-Command", parse],
            timeout: TimeSpan.FromSeconds(30), stdin: JsonSerializer.Serialize(scripts));
        if (result.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("PowerShell is needed for the parser test.");
        }
        result.Ok.Should().BeTrue(result.Stderr);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
    public async Task Offline_generation_is_reproducible_and_each_Windows_catalog_advances_only_the_serial()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
            var generator = Path.Combine(folder.CreateSubdirectory("tools").FullName, "update-tweaks.py");
            File.Copy(Path.Combine(fixtures, "update-tweaks.py"), generator);
            var library = folder.CreateSubdirectory(Path.Combine("src", "HermitCrab.Engine", "Library"));
            var setup = folder.CreateSubdirectory(Path.Combine("src", "HermitCrab.Engine", "Setup"));
            foreach (var source in new[] { "windows-settings.json", "windows-apps.json" })
            {
                File.Copy(Path.Combine(fixtures, source), Path.Combine(setup.FullName, source));
            }

            var json = Path.Combine(library.FullName, "library.json");
            var published = Path.Combine(library.FullName, "published.lock");
            var bytes = PublishedLibraryTests.BuiltInBytes();
            var original = File.ReadAllBytes(Path.Combine(fixtures, "published.lock"));
            File.WriteAllBytes(json, bytes);
            File.WriteAllBytes(published, original);

            async Task<JsonNode> Generate()
            {
                var result = await CliRunner.RunAsync("python3", folder.FullName, ["-I", generator, "--local-only"], timeout: TimeSpan.FromSeconds(30));
                result.Ok.Should().BeTrue(result.Stderr);
                File.ReadAllBytes(published).SequenceEqual(original).Should().BeTrue(result.Stdout);
                return JsonNode.Parse(File.ReadAllBytes(json))!;
            }

            var first = await Generate();
            File.ReadAllBytes(json).SequenceEqual(bytes).Should().BeTrue();
            var serial = first["serial"]!.GetValue<long>();
            var settingsPath = Path.Combine(setup.FullName, "windows-settings.json");
            var settings = JsonNode.Parse(File.ReadAllBytes(settingsPath))!;
            settings["notes"]!.AsArray().Add("Review your choices.");
            File.WriteAllText(settingsPath, settings.ToJsonString());
            var second = await Generate();
            second["serial"]!.GetValue<long>().Should().Be(serial + 1);
            JsonNode.DeepEquals(second["windowsSettings"], settings).Should().BeTrue();

            var appsPath = Path.Combine(setup.FullName, "windows-apps.json");
            var apps = JsonNode.Parse(File.ReadAllBytes(appsPath))!;
            apps[0]!["title"] = "Revised app name";
            File.WriteAllText(appsPath, apps.ToJsonString());
            var third = await Generate();
            third["serial"]!.GetValue<long>().Should().Be(serial + 2);
            JsonNode.DeepEquals(third["windowsApps"], apps).Should().BeTrue();
            foreach (var section in new[] { "settings", "recipes" })
            {
                JsonNode.DeepEquals(third[section], first[section]).Should().BeTrue(section);
            }

            JsonNode.DeepEquals(await Generate(), third).Should().BeTrue();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Picker_batches_only_checks_and_returns_nothing_if_a_batch_fails()
    {
        var transport = Windows();
        var actions = new RepoActions(new Workspace(Context(transport), [], []));
        var batch = 0;
        transport.Expect("pwsh", [], _ => Results.Ok(++batch == 1 ? "first" : "later"));
        var current = await actions.CurrentChoicesAsync(default);
        current.Should().BeEquivalentTo("first", "later");
        transport.Calls.Count.Should().BeGreaterThan(1);
        var scripts = transport.Calls.Select(c => c.Arguments.Last()).ToArray();
        scripts.Should().OnlyContain(s => s.Length <= 24000);
        var all = string.Join('\n', scripts);
        all.Should().NotContain("exit ").And.NotContain("Set-ItemProperty").And.NotContain("Remove-ItemProperty");
        foreach (var choice in Catalog.Values)
        {
            all.Should().Contain(choice.Check["exit ".Length..]).And.Contain($"'{choice.Id}'");
        }

        batch = 0;
        var failed = Windows().Expect("pwsh", [], _ => ++batch == 1 ? Results.Ok("first") : Results.Fail("failed"));
        (await new RepoActions(new Workspace(Context(failed), [], [])).CurrentChoicesAsync(default)).Should().BeNull();
    }
}
