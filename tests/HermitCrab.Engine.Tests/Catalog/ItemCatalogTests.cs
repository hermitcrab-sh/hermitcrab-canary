using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Catalog;

[TestClass]
public sealed class ItemCatalogTests
{
    private const string Brewfile = """
        tap "homebrew/bundle"
        brew "git"
        brew("ripgrep")
        cask "homebrew/cask/ghostty"   # the terminal
        # brew "commented-out"
        if OS.mac?
          mas "Bob's Tool", id: 123456789
        end
        vscode 'ms-dotnettools.csharp'
        brew "git"
        """;

    private static MachineSpec Spec(string yaml) => SpecLoader.Parse(yaml).Spec ?? throw new AssertFailedException("spec didn't parse");

    [TestMethod]
    public void Brewfile_lists_packages_with_their_lines_and_skips_taps_comments_and_repeats()
    {
        var source = BrewfileParser.Parse(Brewfile);

        source.Entries.Select(e => (e.Id, e.Subtype, e.Location!.Value.Line)).Should().Equal(
            ("git", "brew", 2),
            ("ripgrep", "brew", 3),
            ("homebrew/cask/ghostty", "cask", 4),
            ("Bob's Tool", "mas", 7),
            ("ms-dotnettools.csharp", "vscode", 9));
        source.Entries.Single(e => e.Subtype == "mas").Session.Should().Be(SessionRequirement.Local);
    }

    [TestMethod]
    public void Chezmoi_managed_paths_are_normalized_and_deduplicated()
    {
        var source = ChezmoiManagedParser.Parse(".zshrc\n.config/ghostty/config\r\n\n./.zshrc\n");

        source.Entries.Select(e => e.Id).Should().Equal(".zshrc", ".config/ghostty/config");
    }

    [TestMethod]
    public void A_spec_note_lands_on_the_native_entry_and_unlisted_native_entries_still_appear()
    {
        var spec = Spec("""
            items:
              - id: ghostty
                kind: package
                backend: brew
                note: The terminal.
              - id: zshrc
                kind: dotfile
                path: ~/.zshrc
                note: Shell setup.
              - id: 1password-signin
                kind: manual
            """);
        var sources = new[] { BrewfileParser.Parse(Brewfile), ChezmoiManagedParser.Parse(".zshrc\n.gitconfig\n") };

        var result = ItemCatalog.Build(spec, sources);

        result.Diagnostics.Should().BeEmpty();
        result.Items.Select(i => (i.Id, i.Kind, i.InSpec)).Should().Equal(
            ("ghostty", ItemKind.Package, true),
            ("zshrc", ItemKind.Dotfile, true),
            ("1password-signin", ItemKind.Manual, true),
            ("git", ItemKind.Package, false),
            ("ripgrep", ItemKind.Package, false),
            ("Bob's Tool", ItemKind.Package, false),
            ("ms-dotnettools.csharp", ItemKind.Package, false),
            (".gitconfig", ItemKind.Dotfile, false));

        var ghostty = result.Items[0];
        ghostty.Item.Note.Should().Be("The terminal.");
        ghostty.Native!.Id.Should().Be("homebrew/cask/ghostty", "the short spec name matches the Brewfile's full name");
        result.Items[1].Native!.Id.Should().Be(".zshrc");
        result.Items[2].Native.Should().BeNull();

        var gitconfig = result.Items[^1];
        gitconfig.Item.Path.Should().Be("~/.gitconfig");
        result.Items.Single(i => i.Id == "Bob's Tool").Item.Session.Should().Be(SessionRequirement.Local);
        result.Items.Single(i => i.Id == "git").Item.Backend.Should().Be(PackageBackend.Brew);
    }

    [TestMethod]
    public void A_spec_package_missing_from_a_read_native_file_is_a_warning_but_one_never_read_is_not()
    {
        var spec = Spec("""
            items:
              - id: wezterm
                kind: package
                backend: brew
              - id: Microsoft.PowerToys
                kind: package
                backend: winget
              - id: vimrc
                kind: dotfile
                path: ~/.vimrc
            """);

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Diagnostics.Select(d => d.ToString()).Should().Equal(
            "2:5: warning: Item `wezterm` is in hermitcrab.yaml but not in Brewfile, so nothing installs it.");
        result.Items.Where(i => i.InSpec).Select(i => i.Id).Should().Equal("wezterm", "Microsoft.PowerToys", "vimrc");
        result.Items.Where(i => i.InSpec).Should().OnlyContain(i => i.Native == null);
    }

    [TestMethod]
    public void Package_names_match_case_insensitively_but_different_taps_do_not_match()
    {
        var spec = Spec("""
            items:
              - id: GIT
                kind: package
                backend: brew
              - id: other/tap/ghostty
                kind: package
                backend: brew
            """);

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Items[0].Native!.Id.Should().Be("git");
        result.Items[1].Native.Should().BeNull("other/tap/ghostty is not homebrew/cask/ghostty");
    }

    [TestMethod]
    public void A_winget_spec_item_never_claims_a_brew_entry()
    {
        var spec = Spec("items:\n  - id: git\n    kind: package\n    backend: winget\n");

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Items[0].Native.Should().BeNull();
        result.Items.Count(i => i.Id == "git").Should().Be(2, "the Brewfile's git is its own item");
    }

    [TestMethod]
    public void A_profiles_packages_are_for_that_profile_and_a_spec_note_on_one_keeps_it_there()
    {
        var shared = BrewfileParser.Parse("brew \"git\"\n", "Brewfile");
        var standard = BrewfileParser.Parse("brew \"jq\"\ncask \"slack\"\n", "Brewfile.standard").ForProfile("standard");

        var items = ItemCatalog.Build(Spec("items:\n  - id: jq\n    kind: package\n    backend: brew\n    note: JSON.\n"), [shared, standard]).Items;

        items.Select(i => (i.Id, string.Join(",", i.Item.Profiles), i.Native!.File)).Should().Equal(
            ("jq", "standard", "Brewfile.standard"),
            ("git", "", null),
            ("slack", "standard", "Brewfile.standard"));
        items[0].Item.Note.Should().Be("JSON.");
    }

    /// <summary>cubic on #13: two profiles' files may list the same package; an item for one is checked against its own.</summary>
    [TestMethod]
    public void A_profile_item_claims_its_own_profiles_entry_not_another_profiles()
    {
        var standard = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.standard").ForProfile("standard");
        var minimal = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.minimal-dev").ForProfile("minimal-dev");

        var items = ItemCatalog.Build(Spec("items:\n  - id: jq\n    kind: package\n    backend: brew\n    profiles: [minimal-dev]\n"), [standard, minimal]).Items;

        items.Single(i => i.InSpec).Native!.File.Should().Be("Brewfile.minimal-dev");
    }

    /// <summary>Baz on #13: an item for several profiles is checked against this machine's profile's file when it lists it.</summary>
    [TestMethod]
    public void A_multi_profile_item_is_checked_against_this_machines_profiles_file()
    {
        var minimal = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.minimal-dev").ForProfile("minimal-dev");
        var standard = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.standard").ForProfile("standard");

        var result = ItemCatalog.Build(Spec("items:\n  - id: jq\n    kind: package\n    backend: brew\n    profiles: [standard, minimal-dev]\n"),
            [minimal, standard], "standard");

        result.Items.Should().ContainSingle("the item stands for jq in both files").Which.Native!.File.Should().Be("Brewfile.standard");
        result.Diagnostics.Should().BeEmpty();
    }

    /// <summary>Baz on #13: a package in several files is one item, so the fleet file gets one result for its id.</summary>
    [TestMethod]
    public void A_package_in_several_files_is_one_item()
    {
        var shared = BrewfileParser.Parse("brew \"git\"\nbrew \"jq\"\n", "Brewfile");
        var standard = BrewfileParser.Parse("brew \"jq\"\nbrew \"gh\"\n", "Brewfile.standard").ForProfile("standard");
        var minimal = BrewfileParser.Parse("brew \"gh\"\n", "Brewfile.minimal-dev").ForProfile("minimal-dev");

        var items = ItemCatalog.Build(Spec("items: []"), [shared, standard, minimal], "minimal-dev").Items;

        items.Select(i => (i.Id, string.Join(",", i.Item.Profiles), i.Native!.File)).Should().Equal(
            ("git", "", null),
            ("jq", "", null),
            ("gh", "standard,minimal-dev", "Brewfile.minimal-dev"));
    }

    [TestMethod]
    public void A_spec_limit_another_profiles_file_contradicts_is_one_item_and_a_warning()
    {
        var standard = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.standard").ForProfile("standard");
        var minimal = BrewfileParser.Parse("brew \"jq\"\n", "Brewfile.minimal-dev").ForProfile("minimal-dev");

        var result = ItemCatalog.Build(Spec("items:\n  - id: jq\n    kind: package\n    backend: brew\n    profiles: [minimal-dev]\n"), [standard, minimal]);

        result.Items.Should().ContainSingle().Which.Native!.File.Should().Be("Brewfile.minimal-dev");
        result.Diagnostics.Single().Message.Should().Be(
            "Item `jq` is for the minimal-dev profile in hermitcrab.yaml, but Brewfile.standard lists it too; it's checked only where hermitcrab.yaml says.");
    }

    /// <summary>mise's config can limit a tool to some OSes; elsewhere it's "can't check here", not missing.</summary>
    [TestMethod]
    public void A_native_entrys_os_limit_carries_to_its_item_unless_the_spec_sets_one()
    {
        var mise = MiseConfigParser.Parse("""
            [tools]
            ripgrep = { version = "15", os = ["linux"] }
            fd = { version = "10", os = ["linux"] }
            bat = { version = "0.25", os = ["windows"] }
            """);

        var items = ItemCatalog.Build(Spec("""
            items:
              - id: ripgrep
                kind: package
                backend: mise
                note: Faster grep.
              - id: fd
                kind: package
                backend: mise
                os: [macos]
            """), [mise]).Items;

        items.Single(i => i.Id == "ripgrep").Item.Os.Should().Equal([TargetOs.Linux], "a spec item without os takes the config's");
        items.Single(i => i.Id == "fd").Item.Os.Should().Equal([TargetOs.MacOS], "the spec's own os wins");
        items.Single(i => i.Id == "bat").Item.Os.Should().Equal([TargetOs.Windows], "only the config lists it");
        items.Should().OnlyContain(i => i.Item.Backend == PackageBackend.Mise);
    }
}
