using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>A library setting Windows lets only a person change (the Copilot key): HermitCrab checks it, says what to
/// choose and opens Settings. It writes no script, never calls it drift, and never holds setup up for it.</summary>
[TestClass]
public sealed class ByHandSettingTests
{
    private const string Page = "ms-settings:personalization-textinput-copilot-hardwarekey";
    private const string Choose = "In Settings › Bluetooth & devices › Keyboard › Customize Copilot key on keyboard, choose Right control.";

    private static readonly Tweak RightControl = LibraryLoader.BuiltIn.Settings.Single(t => t.Id == "windows-copilot-key-right-control");

    private static readonly string Spec = BackendResults.Combine("/repo", SpecLoader.FileName, Windows().Target);

    private static FakeTransport Windows()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        return transport;
    }

    private static CheckContext Context(FakeTransport transport) => new(transport, transport.Target, "/repo", new FleetState("t"));

    private static RepoActions Actions(FakeTransport transport, LibraryFile? library = null) =>
        new(new Workspace(Context(transport), [], [])) { Library = library };

    private static async Task<CatalogItem> AddedAsync(FakeTransport transport)
    {
        var added = await Actions(transport).AddItemAsync(ItemKind.Setting, RightControl.Id, RightControl.Title, RightControl.Check, RightControl.Set, tweak: RightControl.Id);
        added.Problem.Should().BeNull();
        return Read(transport);
    }

    private static CatalogItem Read(FakeTransport transport)
    {
        var parsed = SpecLoader.Parse(transport.Files[Spec], Spec);
        parsed.Diagnostics.Should().BeEmpty();
        return ItemCatalog.Build(parsed.Spec!, [], os: TargetOs.Windows).Items.Single();
    }

    private static FakeTransport Answering(CliResult check) => Windows().Expect("pwsh", [], check);

    [TestMethod]
    public void The_copilot_key_has_both_choices_in_one_slot_and_compares_the_value_windows_stores()
    {
        var choices = TweakCatalog.For(TargetOs.Windows).Where(t => t.Slot == "windows-copilot-key").ToList();

        choices.Select(t => t.Choice).Should().BeEquivalentTo("Right control", "Context menu");
        foreach (var (choice, value) in choices.Select(t => (t, t.Choice == "Context menu" ? "ContextMenu" : "RightControl")))
        {
            choice.HasScript.Should().BeFalse();
            choice.Check.Should().Contain(@"\Shell\BrandedKey', 'BrandedKeyChoiceType'").And.Contain($"'{value}'");
            choice.ByHand!.Page.Should().Be(Page);
            choice.ByHand.Instructions.Should().EndWith($"choose {choice.Choice}.");
        }
    }

    [TestMethod]
    public async Task Adding_it_writes_the_check_and_the_pin_and_no_script_or_key_an_older_hermitcrab_refuses()
    {
        var transport = Windows();

        var item = await AddedAsync(transport);

        transport.Files.Keys.Should().Equal(Spec);
        transport.Files[Spec].Should().Contain("tweak: \"windows-copilot-key-right-control@1\"").And.NotContain("apply:").And.NotContain("setup-");
        item.ByHand!.Instructions.Should().Be(Choose);
        item.SetupLaunch.Should().Be($"Start-Process '{Page}'");
    }

    [TestMethod]
    public async Task Until_its_chosen_its_manual_and_says_what_to_choose()
    {
        var item = await AddedAsync(Windows());

        var result = (await new SettingBackend().CheckAsync([item], Context(Answering(Results.Fail(""))))).Single();

        (result.State, result.Summary).Should().Be((ItemState.Manual, Choose));
        var plan = await new Fixer().PlanAsync([result], Context(Windows()));
        (plan.IsEmpty, plan.Refused.Count).Should().Be((true, 0), "there's nothing for a fix to do or to refuse");
    }

    [TestMethod]
    public async Task Once_chosen_its_in_place_and_a_check_that_cant_run_is_neither()
    {
        var item = await AddedAsync(Windows());

        (await new SettingBackend().CheckAsync([item], Context(Answering(Results.Ok())))).Single().State.Should().Be(ItemState.Ok);
        (await new SettingBackend().CheckAsync([item], Context(Answering(Results.TimedOut())))).Single().State.Should().Be(ItemState.CheckFailed);
    }

    [TestMethod]
    public async Task Setup_offers_to_open_settings_but_never_waits_for_it()
    {
        var transport = Answering(Results.Fail(""));
        var item = await AddedAsync(Windows());
        var waiting = new ItemResult(item, ItemState.Manual, Choose);
        var host = new Host(q => q.StartsWith("Open ", StringComparison.Ordinal));

        var outcome = await MachineSetup.FinishAsync(new Workspace(Context(transport), [item], []), new(true, "Applied.", ""), [waiting], host, default);

        host.Asked.Should().HaveCount(2);
        host.Said.Should().Contain($"Start-Process '{Page}'");
        transport.Calls.Should().Contain(c => c.Arguments.Any(a => a.Contains(Page)));
        outcome.PausedFor.Should().BeNull();
        outcome.Ok.Should().BeTrue();
        outcome.Manual.Should().ContainSingle();
    }

    [TestMethod]
    public async Task A_set_command_typed_for_it_makes_it_the_persons_own_setting()
    {
        var transport = Windows();

        (await Actions(transport).AddItemAsync(ItemKind.Setting, "mine", null, RightControl.Check, "exit 0", tweak: RightControl.Id)).Problem.Should().BeNull();

        Read(transport).Item.Tweak.Should().BeNull();
        Read(transport).ByHand.Should().BeNull();
    }

    [TestMethod]
    public async Task The_checklist_saves_it_with_no_script_and_can_change_the_choice()
    {
        var transport = Windows();
        var context = TweakCatalog.For(TargetOs.Windows).Single(t => t.Id == "windows-copilot-key-context-menu");

        var saved = await Actions(transport).SaveWindowsSettingsAsync([new WindowsChoice(RightControl.Ref, RightControl.Title)]);
        saved.Problem.Should().BeNull();
        saved.Summary.Should().Contain("Windows lets only you change it").And.NotContain("Use f");
        var item = Read(transport);
        var changed = await new RepoActions(new Workspace(Context(transport), [item], []))
            .SaveWindowsSettingsAsync([new WindowsChoice(context.Ref, context.Title, RightControl.Title)]);

        changed.Problem.Should().BeNull();
        Read(transport).ByHand!.Instructions.Should().EndWith("choose Context menu.");
        transport.Files.Keys.Should().Equal(Spec);
    }

    [TestMethod]
    public async Task A_newer_version_moves_its_check_and_pin()
    {
        var transport = Windows();
        var item = await AddedAsync(transport);
        var second = RightControl with
        {
            Version = 2, Check = RightControl.Check.Replace("'RightControl'", "'RightCtrl'", StringComparison.Ordinal),
            ByHand = RightControl.ByHand! with { Page = "ms-settings:keyboard-page" },
        };
        var actions = Actions(transport, LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, second] });

        var review = await actions.ReviewNewerAsync(item);
        review!.Refusal.Should().BeNull();
        review.Details.Should().Contain("    now: ms-settings:keyboard-page").And.NotContain(d => d.Contains("script") || d.Contains("Undo"));
        (await actions.AcceptNewerAsync(item, second.Ref)).Problem.Should().BeNull();

        var moved = SpecLoader.Parse(transport.Files[Spec], Spec).Spec!.Items.Single();
        (moved.TweakVersion, moved.Check).Should().Be((2, second.Check));
        transport.Files.Keys.Should().Equal(Spec);
    }

    /// <summary>The page is run on people's machines, so a library can name a page and nothing else.</summary>
    [TestMethod]
    [DataRow("ms-settings:x-y", "", "windows", true)]
    [DataRow("ms-settings:x'; calc; '", "", "windows", false)]
    [DataRow("ms-settings:x&calc", "", "windows", false)]
    [DataRow("ms-settings:x\\n", "", "windows", false)]
    [DataRow("https://example.com", "", "windows", false)]
    [DataRow("ms-settings:x-y", "exit 0", "windows", false)]
    [DataRow("ms-settings:x-y", "", "macos", false)]
    public void A_library_entry_can_only_name_a_windows_settings_page(string page, string set, string os, bool valid)
    {
        var json = $$$"""
            {"format": 1, "serial": 1, "recipes": [], "settings": [{"id": "key", "version": 1, "os": "{{{os}}}", "category": "c", "title": "t", "description": "d",
             "tested": null, "check": "exit 0", "set": "{{{set}}}", "byHand": {"slot": "key", "page": "{{{page}}}", "instructions": "Choose it."}}]}
            """;

        var library = LibraryFile.Parse(Encoding.UTF8.GetBytes(json)).Library!;

        library.Settings.Should().HaveCount(valid ? 1 : 0);
        library.Skipped.Should().HaveCount(valid ? 0 : 1);
    }

    [TestMethod]
    public async Task Opening_the_page_starts_it_on_the_desktop_and_not_over_ssh()
    {
        var desktop = Windows().Expect("cmd", [], Results.Ok());
        (await SettingsPage.OpenAsync(desktop, desktop.Target with { Session = SessionKind.Desktop }, Page)).Should().StartWith("Opened Windows Settings.");
        desktop.Calls.Single().Arguments.Should().Equal("/c", "start", "", Page);

        var far = Windows();
        (await SettingsPage.OpenAsync(far, far.Target with { Session = SessionKind.Ssh }, Page)).Should().Contain("on the PC itself");
        far.Calls.Should().BeEmpty();
    }

    private sealed class Host(Func<string, bool> answer) : ISetupHost
    {
        public List<string> Said { get; } = [];
        public List<string> Asked { get; } = [];
        public void Say(string text) => Said.Add(text);

        public bool Confirm(string question)
        {
            Asked.Add(question);
            return answer(question);
        }

        public string? Choose(string question, IReadOnlyList<string> choices) => null;
        public string? Path { get; set; }
        public bool HasTerminal => true;
    }
}
