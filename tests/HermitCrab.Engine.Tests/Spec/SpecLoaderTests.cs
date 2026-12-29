using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class SpecLoaderTests
{
    // The sketch from docs/HermitCrab — Spec.md, plus a dotfile (which the sketch has no example of).
    private const string SpecSketch = """
        items:
          - id: caps-to-escape
            kind: setting
            os: [macos]
            note: Caps Lock is Escape; I never use Caps Lock and live in Vim keys.
            check: hidutil property --get UserKeyMapping
            apply: scripts/macos/caps-to-escape.sh

          - id: ghostty
            kind: package
            os: [macos]
            backend: brew        # read from the Brewfile; no duplicate list here

          - id: 1password-signin
            kind: manual
            note: Sign in to 1Password before running chezmoi apply (secrets come from op://).

          - id: screenshots-folder
            kind: wish
            note: Screenshots go to ~/Screenshots, not the Desktop. Not automated yet.

          - id: zshrc
            kind: dotfile
            path: ~/.zshrc
            session: local
        """;

    private static SpecLoadResult Parse(string yaml) => SpecLoader.Parse(yaml);

    private static IEnumerable<string> Errors(SpecLoadResult result) =>
        result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString());

    [TestMethod]
    [DataRow("kind: package, backend: winget, setup-launch: start")]
    [DataRow("kind: package, backend: winget, setup-check: ' '")]
    [DataRow("kind: package, backend: winget, setup-check: probe, setup-launch: ''")]
    [DataRow("kind: package, backend: winget, setup-wait: true")]
    [DataRow("kind: package, backend: winget, setup-check: probe, setup-wait: yes")]
    [DataRow("kind: manual, setup-wait: true")]
    [DataRow("kind: manual, setup-check: probe")]
    public void Setup_commands_belong_to_packages_and_need_a_check(string fields)
    {
        Errors(Parse($"items: [{{id: app, {fields}}}]")).Should().Contain(e => e.Contains("setup-"));
    }

    [TestMethod]
    public void Setup_keys_distinguish_folder_items_from_packages_and_settings()
    {
        var result = Parse("""
            items:
              - id: documents
                kind: folder
                folder: documents
                path: C:/Data/Documents
                stage: 10
              - id: cloud
                kind: setting
                check: signed-in
                setup-wait: true
                setup-check: ready
            """);

        Errors(result).Should().Equal(
            "6:5: error: Item `documents`: `stage` only applies to package and setting items, not folder.",
            "11:5: error: Item `cloud`: `setup-check` only applies to package items, not setting.");
    }

    [TestMethod]
    public void Parses_the_sketch_from_the_spec_doc()
    {
        var result = Parse(SpecSketch);

        result.Diagnostics.Should().BeEmpty();
        var items = result.Spec!.Items;
        items.Select(i => (i.Id, i.Kind)).Should().Equal(
            ("caps-to-escape", ItemKind.Setting),
            ("ghostty", ItemKind.Package),
            ("1password-signin", ItemKind.Manual),
            ("screenshots-folder", ItemKind.Wish),
            ("zshrc", ItemKind.Dotfile));

        var caps = items[0];
        caps.Os.Should().Equal(TargetOs.MacOS);
        caps.Check.Should().Be("hidutil property --get UserKeyMapping");
        caps.Apply.Should().Be("scripts/macos/caps-to-escape.sh");
        caps.Note.Should().StartWith("Caps Lock is Escape;");
        caps.Location.Should().Be(new SourceLocation(2, 5));

        items[1].Backend.Should().Be(PackageBackend.Brew);
        items[2].Os.Should().BeEmpty("no os list means every OS");
        items[2].AppliesTo(TargetOs.Windows).Should().BeTrue();
        items[1].AppliesTo(TargetOs.Windows).Should().BeFalse();
        items[4].Path.Should().Be("~/.zshrc");
        items[4].Session.Should().Be(SessionRequirement.Local);
    }

    [TestMethod]
    public void An_empty_file_or_empty_items_is_an_empty_spec()
    {
        Parse("").Spec!.Items.Should().BeEmpty();
        Parse("items:\n").Spec!.Items.Should().BeEmpty();
        Parse("# nothing yet\nitems: []\n").Spec!.Items.Should().BeEmpty();
    }

    [TestMethod]
    public void A_bare_os_name_reads_as_a_one_item_list()
    {
        var spec = Parse("items:\n  - id: a\n    kind: manual\n    os: windows\n").Spec!;

        spec.Items[0].Os.Should().Equal(TargetOs.Windows);
    }

    [TestMethod]
    public void A_misspelled_key_is_reported_at_its_line_not_dropped()
    {
        var result = Parse("""
            items:
              - id: a
                kind: manual
                ntoe: typo
            """);

        result.Spec.Should().BeNull();
        Errors(result).Should().Equal("4:5: error: Item `a`: unknown key `ntoe`.");
    }

    [TestMethod]
    public void A_key_from_another_kind_names_the_kind_it_belongs_to()
    {
        var result = Parse("""
            items:
              - id: screenshots
                kind: wish
                check: defaults read com.apple.screencapture location
            """);

        Errors(result).Should().Equal(
            "4:5: error: Item `screenshots`: `check` only applies to setting items, not wish.");
    }

    [TestMethod]
    public void A_setting_can_say_what_its_check_should_find()
    {
        var setting = Parse("""
            items:
              - id: caps-to-escape
                kind: setting
                check: hidutil property --get UserKeyMapping
                apply: .chezmoiscripts/run_onchange_caps-to-escape.sh
                expected: "{ Src: 0x700000039 → Dst: 0x700000029 }"
            """).Spec!.Items.Single();

        setting.Expected.Should().Be("{ Src: 0x700000039 → Dst: 0x700000029 }");

        Errors(Parse("items:\n  - id: m\n    kind: manual\n    expected: yes\n")).Should().Equal(
            "4:5: error: Item `m`: `expected` only applies to setting items, not manual.");
    }

    [TestMethod]
    public void Every_problem_is_reported_in_one_pass()
    {
        var result = Parse("""
            items:
              - id: a
                kind: gadget
              - kind: manual
              - id: b
                kind: setting
                os: [macos, beos]
              - id: c
                kind: package
              - id: d
                kind: dotfile
                session: remote
            """);

        result.Spec.Should().BeNull();
        Errors(result).Should().Equal(
            "3:11: error: Item `a`: `kind` is `gadget`; expected one of: package, dotfile, setting, manual, wish, toolchain, folder, font.",
            "4:5: error: Item has no `id`.",
            "7:17: error: Item `b`: `os` is `beos`; expected one of: macos, windows, linux.",
            "5:5: error: Item `b`: a setting needs a `check` command, or it can't be checked at all.",
            "8:5: error: Item `c`: a package needs a `backend` (brew, winget or mise) saying which file lists it.",
            "12:14: error: Item `d`: `session` is `remote`; expected one of: any, local.",
            "10:5: error: Item `d`: a dotfile needs the `path` chezmoi manages, such as ~/.zshrc.");
    }

    [TestMethod]
    public void A_duplicate_id_points_back_at_the_first_one()
    {
        var result = Parse("""
            items:
              - id: ghostty
                kind: package
                backend: brew
              - id: ghostty
                kind: package
                backend: winget
            """);

        Errors(result).Should().Equal("5:9: error: Item `ghostty`: duplicate id; it is already used on line 2.");
    }

    [TestMethod]
    public void A_setting_without_apply_loads_with_a_warning()
    {
        var result = Parse("""
            items:
              - id: dock-autohide
                kind: setting
                check: defaults read com.apple.dock autohide
            """);

        result.Ok.Should().BeTrue();
        result.Diagnostics.Should().ContainSingle()
            .Which.ToString().Should().Be(
                "2:5: warning: Item `dock-autohide`: no `apply` script, so HermitCrab can check this setting but not fix it.");
    }

    [TestMethod]
    public void Structural_mistakes_are_diagnostics_not_exceptions()
    {
        Errors(Parse("- just a list\n")).Should().Equal("1:1: error: The spec must be a mapping with an `items` list.");
        Errors(Parse("items: ghostty\n")).Should().Equal("1:8: error: `items` must be a list.");
        Errors(Parse("item:\n  - id: a\n")).Should().Equal("1:1: error: Unknown top-level key `item`; the spec has only `items`.");
        Errors(Parse("items:\n  - ghostty\n")).Should().Equal("2:5: error: Each item must be a mapping with at least `id` and `kind`.");
        Errors(Parse("items:\n  - id: a\n    kind: [manual]\n")).Should().Equal(
            "3:11: error: Item `a`: `kind` must be a single value, not a list or mapping.");
        Errors(Parse("items:\n  - id: a b\n    kind: manual\n")).Should().Equal(
            "2:9: error: Item `a b`: `id` can't contain spaces.");
        Errors(Parse("items: []\n---\nitems: []\n")).Should().Equal(
            "3:1: error: A spec is one YAML document; remove the extra `---` documents.");
    }

    [TestMethod]
    [DataRow("1Password for Safari", "package", "brew", true)]
    [DataRow(" 1Password for Safari", "package", "brew", false)]
    [DataRow("1Password for Safari ", "package", "brew", false)]
    [DataRow("1Password\\tfor Safari", "package", "brew", false)]
    [DataRow("1Password for Safari", "package", "winget", false)]
    [DataRow("1Password for Safari", "package", "mise", false)]
    public void Only_a_homebrew_packages_id_can_have_spaces_since_an_app_store_apps_name_can(string id, string kind, string backend, bool allowed)
    {
        var result = Parse($"items:\n  - id: \"{id}\"\n    kind: {kind}\n    backend: {backend}\n");

        if (allowed)
        {
            result.Spec!.Items.Single().Id.Should().Be(id);
        }
        else
        {
            Errors(result).Should().ContainSingle().Which.Should().EndWith("`id` can't contain spaces.");
        }
    }

    [TestMethod]
    public void Invalid_yaml_reports_where_the_parser_stopped()
    {
        var result = Parse("items:\n  - id: a\n    kind: manual\n   bad indent: x\n");

        result.Spec.Should().BeNull();
        var error = result.Diagnostics.Should().ContainSingle().Which;
        error.Severity.Should().Be(DiagnosticSeverity.Error);
        error.Location!.Value.Line.Should().Be(4);
    }

    [TestMethod]
    public void A_duplicate_key_inside_an_item_is_an_error()
    {
        var result = Parse("items:\n  - id: a\n    kind: manual\n    kind: wish\n");

        result.Spec.Should().BeNull();
        result.Diagnostics.Should().ContainSingle()
            .Which.Location!.Value.Line.Should().Be(4);
    }

    [TestMethod]
    public async Task Loads_through_the_transport_and_reports_a_missing_file()
    {
        var transport = new FakeTransport().WithFile("/repo/hermitcrab.yaml", SpecSketch);

        (await SpecLoader.LoadAsync(transport, "/repo/hermitcrab.yaml")).Spec!.Items.Should().HaveCount(5);

        var missing = await SpecLoader.LoadAsync(transport, "/elsewhere/hermitcrab.yaml");
        missing.Spec.Should().BeNull();
        Errors(missing).Should().Equal("error: No spec file at /elsewhere/hermitcrab.yaml.");
    }

    [TestMethod]
    public void Profiles_are_a_list_or_one_bare_name_and_none_means_every_profile()
    {
        var items = Parse("""
            items:
              - id: docker-signin
                kind: manual
                profiles: [standard, minimal-dev]
              - id: big-screen
                kind: wish
                profiles: standard
              - id: everywhere
                kind: manual
            """).Spec!.Items;

        items[0].Profiles.Should().Equal("standard", "minimal-dev");
        items[1].Profiles.Should().Equal("standard");
        items[2].Profiles.Should().BeEmpty();
        items[2].AppliesToProfile(null).Should().BeTrue("an item for every profile applies to a machine with none too");
        items[1].AppliesToProfile("minimal-dev").Should().BeFalse();
        items[1].AppliesToProfile(null).Should().BeFalse();
        items[0].AppliesToProfile("minimal-dev").Should().BeTrue();
    }

    [TestMethod]
    public void A_profile_that_cant_name_a_file_or_a_mapping_is_an_error()
    {
        Errors(Parse("items:\n  - id: a\n    kind: manual\n    profiles: [\"../x\"]\n"))
            .Should().Equal("4:16: error: Item `a`: `../x` can't be a profile: use letters, digits, dots, dashes and underscores.");
        Errors(Parse("items:\n  - id: a\n    kind: manual\n    profiles: {standard: true}\n"))
            .Should().Equal("4:15: error: Item `a`: `profiles` must be a list such as [standard, minimal-dev].");
    }
}
