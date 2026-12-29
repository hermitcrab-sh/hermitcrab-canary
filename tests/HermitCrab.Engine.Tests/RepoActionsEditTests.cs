using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>Editing an item already in the spec repo (<see cref="RepoActions.BeginEditAsync"/>): each field it can
/// change in each file it lives in, both files of a linked pair, a move between the shared file and a profile's, and
/// the refusals. Every test reads the repo back as the app does (<see cref="ItemCatalog.Build"/> over the files), and
/// checks the whole of each file, so a change to anything but the edited item shows.</summary>
[TestClass]
public sealed class RepoActionsEditTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Brewfile = "/repo/Brewfile";
    private const string Winget = "/repo/configuration.dsc.yaml";
    private const string MiseSource = "/repo/dot_config/mise/config.toml";

    private const string AwsCli = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";
    private const string GitGit = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";
    private const string WingetHead = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";

    // ---- The repo as the app reads it ----

    private static FakeTransport Repo(string spec = "items: []\n", string? miseSource = null) => new FakeTransport()
        .WithFile(Spec, spec)
        .Expect(c => c.Arguments.Contains("source-path"), c => miseSource is not null && c.Arguments.Any(a => a.EndsWith("config.toml", StringComparison.Ordinal))
            ? Results.Ok(miseSource + "\n")
            : c.Arguments.Any(a => a.EndsWith(".zshrc", StringComparison.Ordinal)) ? Results.Ok("/repo/dot_zshrc\n") : Results.Fail("not managed"));

    /// <summary>The repo's items as <see cref="Workspace"/> builds them from its files: the spec, every Brewfile and
    /// WinGet configuration, and mise's config as chezmoi would render it.</summary>
    private static (RepoActions Actions, IReadOnlyList<CatalogItem> Items) Load(FakeTransport transport, TargetOs os = TargetOs.MacOS, string? profile = null,
        IReadOnlyList<string>? profiles = null, string? miseConfig = null)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = "/Users/t" };
        var sources = new List<NativeSource>();
        void Read(string brew, string winget, string? forProfile)
        {
            if (transport.Files.TryGetValue(Path(os, brew), out var brewfile))
            {
                var parsed = BrewfileParser.Parse(brewfile, brew);
                sources.Add(forProfile is null ? parsed : parsed.ForProfile(forProfile));
            }

            if (transport.Files.TryGetValue(Path(os, winget), out var yaml))
            {
                var parsed = WingetConfigurationParser.Parse(yaml).ToNativeSource(winget);
                sources.Add(forProfile is null ? parsed : parsed.ForProfile(forProfile));
            }
        }

        Read(Workspace.BrewfileName, Workspace.WingetConfigurationName, null);
        foreach (var name in profiles ?? [])
        {
            Read(Profiles.BrewfileName(name), Profiles.WingetConfigurationName(name), name);
        }

        if (miseConfig is not null)
        {
            sources.Add(MiseConfigParser.Parse(miseConfig));
        }

        var items = ItemCatalog.Build(SpecLoader.Parse(transport.Files[Path(os, SpecLoader.FileName)]).Spec!, sources, profile, os).Items;
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t")) { Profile = profile };
        return (new RepoActions(new Workspace(context, items, []) { RepoProfiles = profiles ?? [] }), items);
    }

    // The repo's files as one OS's paths have them: on Windows "/repo" joins a file with a backslash.
    private static string Path(TargetOs os, string file) => os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

    private static async Task<ItemEditor> Open(FakeTransport transport, string id, TargetOs os = TargetOs.MacOS, string? profile = null,
        IReadOnlyList<string>? profiles = null, string? miseConfig = null)
    {
        var (actions, items) = Load(transport, os, profile, profiles, miseConfig);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == id));
        editor.Refusal.Should().BeNull();
        return editor;
    }

    /// <summary>Plan and save, and check the plan wrote exactly what it said it would.</summary>
    private static async Task<(EditPlan Plan, SetupResult Result)> Save(FakeTransport transport, ItemEditor editor, ItemEdit edit)
    {
        var plan = await editor.PlanAsync(edit);
        plan.Problem.Should().BeNull();
        var result = await editor.SaveAsync(plan);
        result.Problem.Should().BeNull();
        foreach (var write in plan.Writes)
        {
            transport.Files[write.Path].Should().Be(write.After);
        }

        return (plan, result);
    }

    private static SpecItem Item(FakeTransport transport, string id) => SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single(i => i.Id == id);

    // ---- The note, stage and OSes in hermitcrab.yaml ----

    /// <summary>A Brewfile line with no entry gets one, as Add would write it; the Brewfile isn't touched.</summary>
    [TestMethod]
    public async Task A_note_on_a_package_with_no_entry_writes_one_and_the_brewfile_stays()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"jq\" # mine\n");
        var editor = await Open(transport, "jq");

        var (plan, result) = await Save(transport, editor, editor.Current with { Note = "JSON on the command line" });

        transport.Files[Spec].Should().Be("items:\n  - id: \"jq\"\n    kind: package\n    backend: brew\n    note: \"JSON on the command line\"\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"jq\" # mine\n");
        plan.Writes.Select(w => w.File).Should().Equal("hermitcrab.yaml");
        result.Summary.Should().Be("Saved jq: hermitcrab.yaml: note. Nothing was installed or upgraded; it's checked again.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("install") || c.Arguments.Contains("upgrade"), "an edit installs nothing");
    }

    /// <summary>CRLF, comments above and after, a trailing comment on the key, and the next item: only the note's
    /// value changes.</summary>
    [TestMethod]
    public async Task A_changed_note_keeps_the_files_crlf_its_comments_and_every_other_item()
    {
        const string before = "# My machines\r\nitems:\r\n  # tools\r\n  - id: jq\r\n    kind: package\r\n    backend: brew\r\n    note: \"old\" # keep this\r\n  - id: git\r\n    kind: package\r\n    backend: brew\r\n    note: \"Version control\"\r\n";
        var transport = Repo(before).WithFile(Brewfile, "brew \"jq\"\r\nbrew \"git\"\r\n");
        var editor = await Open(transport, "jq");
        editor.Current.Note.Should().Be("old");

        await Save(transport, editor, editor.Current with { Note = "Reads \"JSON\": #1" });

        transport.Files[Spec].Should().Be(before.Replace("note: \"old\" # keep this", "note: \"Reads \\\"JSON\\\": #1\" # keep this"));
        Item(transport, "jq").Note.Should().Be("Reads \"JSON\": #1", "the file is YAML and the note is untrusted text");
        transport.Files[Brewfile].Should().Be("brew \"jq\"\r\nbrew \"git\"\r\n");
    }

    /// <summary>An entry left with nothing but its id, kind and backend goes, as Add wouldn't have written it.</summary>
    [TestMethod]
    public async Task Taking_out_the_only_note_takes_out_the_entry()
    {
        const string before = "items:\n  - id: git\n    kind: package\n    backend: brew\n    stage: 1\n  - id: jq\n    kind: package\n    backend: brew\n    note: \"JSON\"\n";
        var transport = Repo(before).WithFile(Brewfile, "brew \"git\"\nbrew \"jq\"\n");
        var editor = await Open(transport, "jq");

        var (_, result) = await Save(transport, editor, editor.Current with { Note = "" });

        transport.Files[Spec].Should().Be("items:\n  - id: git\n    kind: package\n    backend: brew\n    stage: 1\n");
        result.Summary.Should().Contain("hermitcrab.yaml: note taken out");
    }

    [TestMethod]
    public async Task A_stage_is_set_and_taken_out_again_leaving_the_file_as_it_was()
    {
        const string before = "items:\n  - id: git\n    kind: package\n    backend: brew\n    note: \"VCS\"\n";
        var transport = Repo(before).WithFile(Brewfile, "brew \"git\"\nbrew \"jq\"\n");
        var editor = await Open(transport, "git");
        editor.HasStage.Should().BeTrue();

        await Save(transport, editor, editor.Current with { Stage = 10 });
        Item(transport, "git").Stage.Should().Be(10);
        transport.Files[Spec].Should().Be(before + "    stage: 10\n");

        editor = await Open(transport, "git");
        editor.Current.Stage.Should().Be(10);
        await Save(transport, editor, editor.Current with { Stage = null });
        transport.Files[Spec].Should().Be(before);
    }

    [TestMethod]
    [DataRow("cask \"firefox\"\n", "firefox")]
    [DataRow("mas \"Xcode\", id: 497799835\n", "Xcode")]
    [DataRow("mas \"1Password for Safari\", id: 1569813296\n", "1Password for Safari")]
    public async Task Staging_a_cask_or_app_store_app_makes_it_macos_only_since_linux_would_stop_at_it(string line, string id)
    {
        var transport = Repo().WithFile(Brewfile, line);
        var editor = await Open(transport, id);

        await Save(transport, editor, editor.Current with { Stage = 20 });

        var item = Item(transport, id);
        item.Stage.Should().Be(20);
        item.Os.Should().Equal(TargetOs.MacOS);
        transport.Files[Brewfile].Should().Be(line);
    }

    [TestMethod]
    public async Task A_stage_of_zero_is_refused_and_nothing_is_written()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"jq\"\n");
        var editor = await Open(transport, "jq");

        var plan = await editor.PlanAsync(editor.Current with { Stage = 0 });

        plan.Problem.Should().Be("Stage is a whole number from 1 up, such as 10, or empty for none.");
        (await editor.SaveAsync(plan)).Problem.Should().Be(plan.Problem);
        transport.Files[Spec].Should().Be("items: []\n");
    }

    /// <summary>A formula installs on macOS and Linux: limiting it to one writes <c>os</c>, which keeps Windows in it, as
    /// leaving Windows out would mark it as having no Windows version (<see cref="Counterparts.IsMarked"/>). Both again takes
    /// the list out.</summary>
    [TestMethod]
    public async Task A_formula_limited_to_macos_gets_an_os_list_and_loses_it_again_for_both()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"jq\"\n");
        var editor = await Open(transport, "jq");
        editor.OwnOs.Should().Equal(TargetOs.MacOS, TargetOs.Linux);
        editor.ChoosesOs.Should().BeTrue();

        await Save(transport, editor, editor.Current with { Os = [TargetOs.MacOS] });
        Item(transport, "jq").Os.Should().Equal(TargetOs.MacOS, TargetOs.Windows);

        editor = await Open(transport, "jq");
        editor.Current.Os.Should().Equal(TargetOs.MacOS);
        await Save(transport, editor, editor.Current with { Os = [] });
        transport.Files[Spec].Should().Be("items: []\n", "an entry with nothing left in it goes");
    }

    [TestMethod]
    public async Task A_cask_has_one_os_so_there_is_nothing_to_choose()
    {
        var transport = Repo().WithFile(Brewfile, "cask \"ghostty\"\n");
        var editor = await Open(transport, "ghostty");

        editor.ChoosesOs.Should().BeFalse();
        editor.VersionNote.Should().Be("Homebrew installs its current version: a Brewfile has no versions to pin.");
        editor.Version.Should().Be(EditVersion.None);
    }

    /// <summary>The same text as the item menu's mark writes, so the two ways agree.</summary>
    [TestMethod]
    public async Task Marking_none_for_this_os_writes_what_the_mark_writes_and_unmarking_restores_the_file()
    {
        var transport = Repo().WithFile(Winget, WingetHead + GitGit);
        var editor = await Open(transport, "Git.Git");
        editor.CanMarkNone.Should().BeTrue();
        editor.Current.NoneHere.Should().BeFalse();

        var marks = Repo().WithFile(Winget, WingetHead + GitGit);
        var (markActions, markItems) = Load(marks);
        await markActions.MarkNoCounterpartAsync([Counterparts.Of(markItems.Single(), TargetOs.MacOS)!]);

        await Save(transport, editor, editor.Current with { NoneHere = true });
        transport.Files[Spec].Should().Be(marks.Files[Spec]);

        editor = await Open(transport, "Git.Git");
        editor.Current.NoneHere.Should().BeTrue();
        await Save(transport, editor, editor.Current with { NoneHere = false });
        transport.Files[Spec].Should().Be("items: []\n");
    }

    // ---- Entries written on one line, in braces ----

    private const string WinSpec = "/repo\\hermitcrab.yaml";
    private const string WinWinget = "/repo\\configuration.dsc.yaml";

    // As the docs write it, with a block item after it, as seen on Windows Server 2025.
    private const string OneLine = "items:\n  - { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 10 } # the CLI\n"
        + "  - id: Git.Git\n    kind: package\n    backend: winget\n    stage: 10\n";

    /// <summary>The edit seen failing with the parser's "did not find expected '-' indicator": a note on a one-line
    /// entry goes inside its braces, quoted (commas, a colon, a # and backticks in it), the comment after the brace stays,
    /// and the block item after it is untouched. Then the stage changes in place, and taking the note and the stage out
    /// leaves the entry on one line as it was but for them.</summary>
    [TestMethod]
    public async Task A_one_line_entrys_note_and_stage_are_edited_inside_its_braces()
    {
        var transport = new FakeTransport().WithFile(WinSpec, OneLine).WithFile(WinWinget, WingetHead + AwsCli + GitGit);
        var editor = await Open(transport, "Amazon.AWSCLI", TargetOs.Windows);
        const string note = "Sign in, then: run `aws configure` # once";

        var (plan, _) = await Save(transport, editor, editor.Current with { Note = note });

        transport.Files[WinSpec].Should().Be(OneLine.Replace("stage: 10 } # the CLI", "stage: 10, note: \"Sign in, then: run `aws configure` # once\" } # the CLI"));
        plan.Changes.Should().Equal("hermitcrab.yaml: note");
        SpecEntry(transport.Files[WinSpec], "Amazon.AWSCLI").Note.Should().Be(note);

        editor = await Open(transport, "Amazon.AWSCLI", TargetOs.Windows);
        await Save(transport, editor, editor.Current with { Stage = 20 });
        transport.Files[WinSpec].Should().StartWith("items:\n  - { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 20, note: \"Sign in");

        editor = await Open(transport, "Amazon.AWSCLI", TargetOs.Windows);
        await Save(transport, editor, editor.Current with { Stage = null, Note = "" });
        transport.Files[WinSpec].Should().Be(OneLine.Replace(", stage: 10 } # the CLI", " } # the CLI"));
    }

    /// <summary>A CRLF file: the one-line entry keeps its line ending, and so does every other line.</summary>
    [TestMethod]
    public async Task A_one_line_entry_in_a_crlf_file_keeps_its_line_endings()
    {
        var crlf = OneLine.Replace("\n", "\r\n");
        var transport = new FakeTransport().WithFile(WinSpec, crlf).WithFile(WinWinget, WingetHead + AwsCli + GitGit);
        var editor = await Open(transport, "Amazon.AWSCLI", TargetOs.Windows);

        await Save(transport, editor, editor.Current with { Note = "AWS" });

        transport.Files[WinSpec].Should().Be(crlf.Replace("stage: 10 } # the CLI", "stage: 10, note: \"AWS\" } # the CLI"));
    }

    /// <summary>"No version here" on a one-line entry, from the item menu: the os goes inside the braces, and unmarking
    /// puts the file back as it was.</summary>
    [TestMethod]
    public async Task Marking_a_one_line_entry_as_having_no_version_here_keeps_it_on_one_line()
    {
        const string spec = "items:\n  - { id: Git.Git, kind: package, backend: winget, note: \"Git\" } # mine\n  - id: jq\n    kind: wish\n";
        var transport = Repo(spec).WithFile(Winget, WingetHead + GitGit);
        var (actions, items) = Load(transport);
        var foreign = Counterparts.Of(items.Single(i => i.Id == "Git.Git"), TargetOs.MacOS)!;

        (await actions.MarkNoCounterpartAsync([foreign])).Problem.Should().BeNull();

        var marked = transport.Files[Spec];
        marked.Should().StartWith("items:\n  - { id: Git.Git, kind: package, backend: winget, note: \"Git\", os: [").And.Contain("] } # mine\n  - id: jq\n");
        SpecEntry(marked, "Git.Git").Os.Should().Equal(TargetOs.Windows);

        (actions, items) = Load(transport);
        (await actions.UnmarkAsync(Counterparts.Of(items.Single(i => i.Id == "Git.Git"), TargetOs.MacOS)!)).Problem.Should().BeNull();
        transport.Files[Spec].Should().Be(spec);
    }

    /// <summary>Braces that go on past their line aren't taken apart: the edit says so in plain words, and nothing is written.</summary>
    [TestMethod]
    public async Task A_one_line_entry_over_several_lines_is_refused_in_plain_words()
    {
        const string spec = "items:\n  - { id: Amazon.AWSCLI, kind: package,\n      backend: winget, os: windows }\n";
        var transport = new FakeTransport().WithFile(WinSpec, spec).WithFile(WinWinget, WingetHead + AwsCli);
        var editor = await Open(transport, "Amazon.AWSCLI", TargetOs.Windows);

        var plan = await editor.PlanAsync(editor.Current with { Note = "AWS" });

        plan.Problem.Should().Be("Amazon.AWSCLI is written in braces in a way HermitCrab can't change safely (over several lines, or with a comment inside them), "
            + "so nothing was written; edit it in hermitcrab.yaml by hand, or write it as a block.");
        transport.Files[WinSpec].Should().Be(spec);
    }

    /// <summary>A value that can't go on one line (a script over several lines) leaves just that entry a block, its
    /// comment on the dash line; the item after it is as it was.</summary>
    [TestMethod]
    public void A_value_that_needs_lines_of_its_own_rewrites_just_that_entry_as_a_block()
    {
        const string yaml = "items:\n  - { id: caps, kind: setting, check: \"true\", apply: run.sh } # mine\n  - id: b\n    kind: wish\n";
        var entry = SpecLoader.Parse(yaml).Spec!.Items[0];

        var (text, problem) = RepoActions.WithKeys(yaml, entry, [("check", "|\n      test -f a\n      test -f b")], entry with { Check = "test -f a\ntest -f b\n" });

        problem.Should().BeNull();
        text.Should().Be("items:\n  - id: caps # mine\n    kind: setting\n    check: |\n      test -f a\n      test -f b\n    apply: run.sh\n  - id: b\n    kind: wish\n");
    }

    /// <summary>A one-line entry comes out of the file as its own line, and the block items round it stay.</summary>
    [TestMethod]
    public void A_one_line_entry_is_taken_out_with_its_line() =>
        RepoActions.WithoutSpecItem(OneLine, "Amazon.AWSCLI").Should().Be(((string?)"items:\n  - id: Git.Git\n    kind: package\n    backend: winget\n    stage: 10\n", (string?)null));

    /// <summary>When the text a writer made isn't YAML at all, the refusal says so plainly rather than in the parser's words.</summary>
    [TestMethod]
    public void A_spec_a_writer_broke_is_refused_without_the_parsers_words()
    {
        const string broken = "items:\n  - { id: a, kind: wish }\n    note: x\n";
        var refusal = RepoActions.RefusalFor(broken, SpecLoader.Parse(broken), "Changing a", "Changing a would have left hermitcrab.yaml unreadable.");

        refusal.Should().Be("Changing a would have left hermitcrab.yaml unreadable.");
    }

    private static SpecItem SpecEntry(string yaml, string id) => SpecLoader.Parse(yaml).Spec!.Items.Single(i => i.Id == id);

    // ---- Versions ----

    [TestMethod]
    public async Task A_mise_tools_version_changes_in_its_configs_source_and_its_comment_stays()
    {
        const string config = "[env]\nX = \"1\"\n\n[tools]\nnode = \"22\"  # LTS\n\"npm:prettier\" = 'latest'\n";
        var transport = Repo(miseSource: MiseSource).WithFile(MiseSource, config);
        var editor = await Open(transport, "node", miseConfig: config);
        editor.Version.Should().Be(EditVersion.Mise);
        editor.Current.Version.Should().Be("22");
        editor.HasStage.Should().BeFalse();
        editor.Files.Should().Equal("hermitcrab.yaml", "mise's config");

        var (_, result) = await Save(transport, editor, editor.Current with { Version = "24" });

        transport.Files[MiseSource].Should().Be(config.Replace("node = \"22\"", "node = \"24\""));
        transport.Files[Spec].Should().Be("items: []\n");
        result.Summary.Should().Be("Saved node: mise's config: node = \"24\". Nothing was installed or upgraded; it's checked again.");
    }

    [TestMethod]
    [DataRow("22; rm -rf ~")]
    [DataRow("\"22\"")]
    [DataRow("")]
    public async Task A_mise_version_that_isnt_one_is_refused(string version)
    {
        const string config = "[tools]\nnode = \"22\"\n";
        var transport = Repo(miseSource: MiseSource).WithFile(MiseSource, config);
        var editor = await Open(transport, "node", miseConfig: config);

        (await editor.PlanAsync(editor.Current with { Version = version })).Problem.Should().StartWith("mise doesn't take");
    }

    [TestMethod]
    public async Task A_mise_tool_written_as_a_table_says_its_version_is_changed_there()
    {
        const string config = "[tools]\nnode = { version = \"22\", os = [\"macos\"] }\n";
        var transport = Repo(miseSource: MiseSource).WithFile(MiseSource, config);
        var editor = await Open(transport, "node", miseConfig: config);

        var plan = await editor.PlanAsync(editor.Current with { Version = "24" });

        plan.Problem.Should().Be("node is written as a table or a list in mise's config, so its version is changed there by hand.");
    }

    /// <summary>A pin goes under settings' <c>id</c>, quoted; another replaces it, its comment kept; none takes it out
    /// and the file is as it was.</summary>
    [TestMethod]
    public async Task A_winget_pin_is_added_replaced_and_taken_out_on_windows()
    {
        const string Winget = "/repo\\configuration.dsc.yaml";
        var transport = new FakeTransport().WithFile("/repo\\hermitcrab.yaml", "items: []\n").WithFile(Winget, WingetHead + AwsCli + GitGit);
        var editor = await Open(transport, "Git.Git", TargetOs.Windows);
        editor.Version.Should().Be(EditVersion.Winget);
        editor.Current.Version.Should().Be("");

        await Save(transport, editor, editor.Current with { Version = "2.47.1" });
        transport.Files[Winget].Should().Be(WingetHead + AwsCli + GitGit.Replace("        id: Git.Git\n", "        id: Git.Git\n        version: \"2.47.1\"\n"));

        transport.WithFile(Winget, transport.Files[Winget].Replace("version: \"2.47.1\"", "version: \"2.47.1\" # held back"));
        editor = await Open(transport, "Git.Git", TargetOs.Windows);
        editor.Current.Version.Should().Be("2.47.1");
        await Save(transport, editor, editor.Current with { Version = "2.48.0" });
        transport.Files[Winget].Should().Contain("        version: \"2.48.0\" # held back\n");

        editor = await Open(transport, "Git.Git", TargetOs.Windows);
        await Save(transport, editor, editor.Current with { Version = "" });
        transport.Files[Winget].Should().Be(WingetHead + AwsCli + GitGit);
    }

    [TestMethod]
    public async Task A_winget_pin_that_isnt_a_version_is_refused()
    {
        var transport = Repo().WithFile(Winget, WingetHead + GitGit);
        var editor = await Open(transport, "Git.Git");

        (await editor.PlanAsync(editor.Current with { Version = "1.0\"\nevil: true" })).Problem.Should().Contain("isn't written like a version");
    }

    // ---- A linked pair: one item, two files ----

    /// <summary>Its WinGet side's pin is the item's version, and the form names both files.</summary>
    [TestMethod]
    public async Task A_linked_formulas_version_is_its_winget_packages_pin()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"awscli\" # winget: Amazon.AWSCLI\n").WithFile(Winget, WingetHead + AwsCli);
        var editor = await Open(transport, "awscli");
        editor.Files.Should().Equal("hermitcrab.yaml", "Brewfile", "configuration.dsc.yaml");
        editor.Version.Should().Be(EditVersion.Winget);
        editor.VersionIsLinked.Should().BeTrue();
        editor.Current.Link.Should().Be("Amazon.AWSCLI");

        var (plan, _) = await Save(transport, editor, editor.Current with { Version = "2.22.0" });

        plan.Writes.Select(w => w.File).Should().Equal("configuration.dsc.yaml");
        transport.Files[Brewfile].Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        WingetConfigurationParser.Parse(transport.Files[Winget]).Packages.Single().Version.Should().Be("2.22.0");
    }

    /// <summary>The note and stage go on both entries, as Add writes a pair.</summary>
    [TestMethod]
    public async Task A_linked_pairs_note_and_stage_go_on_both_sides()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"awscli\" # winget: Amazon.AWSCLI\n").WithFile(Winget, WingetHead + AwsCli);
        var editor = await Open(transport, "awscli");

        var (_, result) = await Save(transport, editor, editor.Current with { Note = "AWS", Stage = 5 });

        Item(transport, "awscli").Should().BeEquivalentTo(new { Note = "AWS", Stage = 5 });
        Item(transport, "Amazon.AWSCLI").Should().BeEquivalentTo(new { Note = "AWS", Stage = 5 });
        result.Summary.Should().Contain("Amazon.AWSCLI's note, stage 5");
    }

    /// <summary>The move takes both lines: the Brewfile's into Brewfile.work, the resource into the work profile's
    /// configuration, which is new, with what makes chezmoi run it and ignore it.</summary>
    [TestMethod]
    public async Task A_linked_pair_moves_to_a_profile_in_both_files()
    {
        var transport = Repo()
            .WithFile(Brewfile, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n")
            .WithFile("/repo/Brewfile.work", "cask \"slack\"\n")
            .WithFile(Winget, WingetHead + AwsCli + GitGit)
            .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\n");
        var editor = await Open(transport, "awscli", profiles: ["work"]);
        editor.Destinations.Select(d => d.Profile).Should().Equal(null, "work");
        editor.Current.Profile.Should().BeNull();

        var (plan, _) = await Save(transport, editor, editor.Current with { Profile = "work" });

        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
        transport.Files["/repo/Brewfile.work"].Should().Be("cask \"slack\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");
        transport.Files[Winget].Should().Be(WingetHead + GitGit);
        transport.Files["/repo/configuration.work.dsc.yaml"].Should().Be(WingetHead + AwsCli);
        transport.Files["/repo/.chezmoiignore"].Should().Contain("configuration.*.dsc.yaml");
        transport.Files[Spec].Should().Be("items: []\n");
        plan.Changes.Should().Contain("Brewfile.work: adds brew \"awscli\"").And.Contain("configuration.work.dsc.yaml: new, with Amazon.AWSCLI");

        var (_, items) = Load(transport, profiles: ["work"]);
        items.Single(i => i.Id == "awscli").Should().Match<CatalogItem>(i => i.Linked != null && i.Item.Profiles.SequenceEqual(new[] { "work" }));
    }

    [TestMethod]
    public async Task A_link_is_changed_taken_off_and_refused_for_a_package_the_repo_hasnt_got()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"awscli\" # the CLI; winget: Amazon.AWSCLI\n").WithFile(Winget, WingetHead + AwsCli + GitGit);
        var editor = await Open(transport, "awscli");
        editor.CanLink.Should().BeTrue();
        editor.LinkWhat.Should().Be("WinGet id");

        (await editor.PlanAsync(editor.Current with { Link = "Not.There" })).Problem.Should().Be("Not.There isn't in the repo's WinGet configuration, so awscli can't be linked to it. Add it first.");

        await Save(transport, editor, editor.Current with { Link = "" });
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"awscli\" # the CLI\n");

        editor = await Open(transport, "awscli");
        await Save(transport, editor, editor.Current with { Link = "Amazon.AWSCLI" });
        BrewfileParser.Parse(transport.Files[Brewfile]).Entries.Single(e => e.Id == "awscli").Link.Should().Be("Amazon.AWSCLI");
        transport.Files[Brewfile].Should().StartWith("brew \"git\"\n");
    }

    // ---- Moving every shared package into one profile ----

    /// <summary>A repo drafted before drafts used the profile's files: every package is shared, so a new profile gets
    /// them all. Both sides of a linked pair move, the emptied shared files are deleted, and the other profile gets none.</summary>
    [TestMethod]
    public async Task Every_shared_package_moves_into_the_profile_and_the_emptied_shared_files_go()
    {
        var transport = Repo()
            .WithFile(Brewfile, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n")
            .WithFile(Winget, WingetHead + AwsCli + GitGit)
            .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\n")
            .Expect(c => c.Arguments.Contains("grep"), Results.Fail(""));
        var (actions, _) = Load(transport, profile: "home", profiles: ["home", "work"]);

        var plan = await actions.PlanMoveSharedPackagesAsync("home");

        plan.Problem.Should().BeNull();
        plan.Packages.Should().Be(4, "git, awscli, and both WinGet packages, Amazon.AWSCLI as awscli's linked side");
        plan.Changes.Should().Equal(
            "2 package(s) from Brewfile to Brewfile.home, and Brewfile is deleted, with nothing left in it",
            "2 package(s) from configuration.dsc.yaml to configuration.home.dsc.yaml, and configuration.dsc.yaml is deleted, with nothing left in it",
            ".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl is new: the chezmoi script that, at each Mac or Linux machine's next apply, installs the shared Brewfile and that machine's profile's",
            ".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl is new: the chezmoi script that, at each Windows machine's next apply, installs the shared WinGet configuration and that machine's profile's",
            ".chezmoiignore lists the profiles' package files, so chezmoi doesn't copy them into the home directory");
        transport.Files[Brewfile].Should().NotBeEmpty("nothing is written until the move is said yes to");

        var result = await actions.MoveSharedPackagesAsync(plan);

        result.Summary.Should().StartWith("Moved 4 shared package(s) into the home profile: ");
        transport.Files.Should().NotContainKey(Brewfile).And.NotContainKey(Winget);
        transport.Files["/repo/Brewfile.home"].Should().Be("brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.home.dsc.yaml"]).Packages.Select(p => p.PackageId)
            .Should().Equal("Amazon.AWSCLI", "Git.Git");
        transport.Files["/repo/.chezmoiignore"].Should().Contain("Brewfile.*").And.Contain("configuration.*.dsc.yaml");

        var (_, items) = Load(transport, profile: "work", profiles: ["home", "work"]);
        items.Where(i => i.Kind == ItemKind.Package).Should().OnlyContain(i => i.Item.Profiles.SequenceEqual(new[] { "home" }));
        items.Single(i => i.Id == "awscli").Linked.Should().NotBeNull("the pair is still linked, in the profile's files");
    }

    /// <summary>A tap still does something for every machine, so a Brewfile left with one stays.</summary>
    [TestMethod]
    public async Task A_shared_brewfile_left_with_a_tap_stays()
    {
        var transport = Repo().WithFile(Brewfile, "tap \"hashicorp/tap\"\nbrew \"hashicorp/tap/terraform\"\n");
        var (actions, _) = Load(transport, profiles: ["work"]);

        var plan = await actions.PlanMoveSharedPackagesAsync("work");
        await actions.MoveSharedPackagesAsync(plan);

        plan.Removed.Should().BeEmpty();
        transport.Files[Brewfile].Should().Be("tap \"hashicorp/tap\"\n");
        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"hashicorp/tap/terraform\"\n");
    }

    /// <summary>A Brewfile left with only comments goes; a WinGet configuration left with a setting resource still does
    /// something on every machine, so it stays.</summary>
    [TestMethod]
    public async Task A_shared_file_goes_only_when_nothing_but_comments_is_left_in_it()
    {
        const string DeveloperMode = "    - resource: Microsoft.Windows.Developer/DeveloperMode\n      id: devmode\n      settings:\n        Ensure: Present\n";
        var transport = Repo()
            .WithFile(Brewfile, "# my packages\nbrew \"git\"\n")
            .WithFile(Winget, WingetHead + GitGit + DeveloperMode)
            .Expect(c => c.Arguments.Contains("grep"), Results.Fail(""));
        var (actions, _) = Load(transport, profiles: ["work"]);

        var plan = await actions.PlanMoveSharedPackagesAsync("work");
        await actions.MoveSharedPackagesAsync(plan);

        plan.Changes.Take(2).Should().Equal(
            "1 package(s) from Brewfile to Brewfile.work, and Brewfile is deleted, with nothing left in it",
            "1 package(s) from configuration.dsc.yaml to configuration.work.dsc.yaml");
        transport.Files.Should().NotContainKey(Brewfile);
        transport.Files[Winget].Should().Contain("DeveloperMode").And.NotContain("Git.Git");
    }

    /// <summary>An emptied shared file stays when something would fail without it: an install script drafted before the
    /// shared file was optional, another script or template that names it, or a repo git can't search. HermitCrab's own
    /// script and .chezmoiignore naming it don't count.</summary>
    [TestMethod]
    [DataRow(false, ".chezmoiscripts/run_onchange_darwin-packages.sh.tmpl\n", 0, ", and Brewfile stays, with no packages, as .chezmoiscripts/run_onchange_darwin-packages.sh.tmpl names it")]
    [DataRow(false, "", 128, ", and Brewfile stays, with no packages, as git couldn't say whether one of the repo's scripts reads it")]
    [DataRow(true, "", 1, ", and Brewfile stays, with no packages, as an install script HermitCrab drafted earlier reads it")]
    [DataRow(false, ".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl\n.chezmoiignore\n", 0, ", and Brewfile is deleted, with nothing left in it")]
    public async Task An_emptied_shared_file_stays_when_a_script_needs_it(bool oldScript, string named, int exit, string ending)
    {
        var transport = Repo()
            .WithFile(Brewfile, "brew \"git\"\n")
            .Expect(c => c.Arguments.Contains("grep"), exit == 0 ? Results.Ok(named) : Results.Fail(exit == 1 ? "" : "fatal: not a git repository", exit));
        if (oldScript)
        {
            transport.WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", "# {{ include \"Brewfile\" | sha256sum }}\nbrew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile\"\n");
        }

        var (actions, _) = Load(transport, profiles: ["work"]);

        var plan = await actions.PlanMoveSharedPackagesAsync("work");
        await actions.MoveSharedPackagesAsync(plan);

        plan.Problem.Should().BeNull();
        plan.Changes[0].Should().Be("1 package(s) from Brewfile to Brewfile.work" + ending);
        if (!oldScript)
        {
            // Every kind of file chezmoi renders or runs is searched: a narrower search would delete a file one needs.
            var grep = transport.Calls.Single(c => c.Arguments.Contains("grep")).Arguments;
            grep.Should().ContainInOrder("-E", "-e", "Brewfile([^.]|$)", "--");
            grep.SkipWhile(a => a != "--").Skip(1).Should().Equal(
                "*.tmpl", ".chezmoitemplates/*", "*/.chezmoitemplates/*", ".chezmoiscripts/*", "*/.chezmoiscripts/*", "run_*", "*/run_*", "*.sh", "*.ps1");
        }
        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"git\"\n");
        if (ending.Contains("stays", StringComparison.Ordinal))
        {
            transport.Files[Brewfile].Should().BeEmpty();
        }
        else
        {
            transport.Files.Should().NotContainKey(Brewfile);
        }
    }

    /// <summary>What the edit form's For refuses for one package stops the move for all of them, rather than leaving
    /// that one shared, or putting it in a profile hermitcrab.yaml doesn't give it.</summary>
    [TestMethod]
    public async Task A_package_the_edit_form_wouldnt_move_stops_the_whole_move()
    {
        // In a profile's file too: the catalog has it there, and its shared line would stay.
        var both = Repo().WithFile(Brewfile, "brew \"jq\"\n").WithFile("/repo/Brewfile.home", "brew \"jq\"\n");
        var (actions, _) = Load(both, profile: "home", profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be(
            "brew \"jq\" is in both the Brewfile and Brewfile.home, so it can't move with the rest; take it out of one first. Nothing changed.");

        // In another profile's file: that profile would go on getting it from its own.
        var other = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"jq\"\n").WithFile("/repo/Brewfile.work", "brew \"jq\"\n");
        (actions, _) = Load(other, profile: "home", profiles: ["home", "work", "play"]);
        (await actions.PlanMoveSharedPackagesAsync("play")).Problem.Should().Be(
            "brew \"jq\" is in both the Brewfile and Brewfile.work, so it can't move with the rest; take it out of one first. Nothing changed.");

        // Named with its tap in the other file: the catalog has the two as one package.
        var tapped = Repo("items:\n  - id: ghostty\n    kind: package\n    backend: brew\n")
            .WithFile(Brewfile, "cask \"ghostty\"\n").WithFile("/repo/Brewfile.work", "cask \"homebrew/cask/ghostty\"\n");
        (actions, _) = Load(tapped, profile: "home", profiles: ["home", "work", "play"]);
        (await actions.PlanMoveSharedPackagesAsync("play")).Problem.Should().Be(
            "cask \"ghostty\" is in both the Brewfile and Brewfile.work, so it can't move with the rest; take it out of one first. Nothing changed.");

        // The other way round, with this machine's file naming it short: the catalog has it there, and the shared line
        // names its tap.
        var swapped = Repo("items:\n  - id: ghostty\n    kind: package\n    backend: brew\n")
            .WithFile(Brewfile, "brew \"git\"\ncask \"homebrew/cask/ghostty\"\n").WithFile("/repo/Brewfile.home", "cask \"ghostty\"\n");
        (actions, _) = Load(swapped, profile: "home", profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Contain("is in both the Brewfile and Brewfile.home");

        // The same short name as another kind of entry is another package: a tap's formula isn't the shared cask.
        var unrelated = Repo().WithFile(Brewfile, "cask \"docker\"\n").WithFile("/repo/Brewfile.work", "brew \"some/tap/docker\"\n");
        (actions, _) = Load(unrelated, profile: "home", profiles: ["home", "work", "play"]);
        (await actions.PlanMoveSharedPackagesAsync("play")).Problem.Should().BeNull();

        // hermitcrab.yaml's docker folds the shared cask and this machine's tap formula into one item, in Brewfile.home: the
        // cask line is no shared item's, and would stay behind.
        var folded = Repo("items:\n  - id: docker\n    kind: package\n    backend: brew\n")
            .WithFile(Brewfile, "brew \"git\"\ncask \"docker\"\n").WithFile("/repo/Brewfile.home", "brew \"some/tap/docker\"\n");
        (actions, _) = Load(folded, profile: "home", profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be(
            "cask \"docker\" in the Brewfile isn't a package of its own to HermitCrab (another line of the same name stands for it), so it wouldn't move and would stay shared. Nothing changed; move it by hand, or take one of the two lines out.");

        // The same name as another kind is one item to the catalog: the shared formula and this machine's cask.
        var kinds = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"docker\"\n").WithFile("/repo/Brewfile.home", "cask \"docker\"\n");
        (actions, _) = Load(kinds, profile: "home", profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Contain("is in both the Brewfile and Brewfile.home");

        // Its profiles named in hermitcrab.yaml: moving to that one profile is fine, to another isn't.
        var named = Repo("items:\n  - id: jq\n    kind: package\n    backend: brew\n    profiles: [work]\n").WithFile(Brewfile, "brew \"jq\"\n");
        (actions, _) = Load(named, profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("home")).Problem.Should().Be(
            "hermitcrab.yaml names jq's profiles itself (profiles: [work]), so it doesn't move with the rest; change them there first. Nothing changed.");
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().BeNull();

        // A pair whose other side is in another profile's file.
        var split = Repo().WithFile(Brewfile, "brew \"awscli\" # winget: Amazon.AWSCLI\n").WithFile("/repo/configuration.work.dsc.yaml", WingetHead + AwsCli);
        (actions, _) = Load(split, profile: "work", profiles: ["home", "work"]);
        (await actions.PlanMoveSharedPackagesAsync("home")).Problem.Should().Be(
            "awscli is linked to Amazon.AWSCLI, which is in configuration.work.dsc.yaml, so moving it to home's file would split the pair. Nothing changed; move them with the edit form's For.");
    }

    /// <summary>A Brewfile is Ruby: a package inside a condition, or beside a line HermitCrab doesn't read, can't be moved
    /// out on its own without changing which machines get it.</summary>
    [TestMethod]
    [DataRow("brew \"git\"\nif OS.mac?\n  cask \"ghostty\"\nend\n", 2, "if OS.mac?")]
    [DataRow("brew \"git\"\nuv \"ruff\"\n", 2, "uv \"ruff\"")]
    [DataRow("cask_args appdir: \"~/Applications\"\ncask \"ghostty\"\n", 1, "cask_args appdir: \"~/Applications\"")]
    [DataRow("brew \"git\",\n  link: true\n", 1, "brew \"git\",")]
    public async Task A_shared_brewfile_that_isnt_plain_lines_isnt_taken_apart(string brewfile, int line, string shown)
    {
        var transport = Repo().WithFile(Brewfile, brewfile);
        var (actions, _) = Load(transport, profiles: ["work"]);

        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be(
            $"Line {line} of the Brewfile, \"{shown}\", isn't a plain brew, cask, mas, vscode, whalebrew or tap line, so moving its packages out one by one could change which machines get them. Nothing changed; move them by hand.");
    }

    /// <summary>Resources that depend on each other, or assertions that gate the whole file: its packages can't leave it
    /// one by one.</summary>
    [TestMethod]
    public async Task A_winget_configuration_its_packages_cant_leave_one_by_one_isnt_taken_apart()
    {
        var depends = Repo().WithFile(Winget, WingetHead + GitGit + AwsCli.Replace("      settings:", "      dependsOn:\n        - Git.Git\n      settings:", StringComparison.Ordinal));
        var (actions, _) = Load(depends, profiles: ["work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be(
            "configuration.dsc.yaml has resources that depend on others (dependsOn), which moving its packages one by one would break. Nothing changed; move them by hand.");

        const string Assertion = "  assertions:\n    - resource: Microsoft.Windows.Developer/OsVersion\n      settings:\n        MinVersion: '10.0.22000'\n";
        var asserted = Repo().WithFile(Winget, "properties:\n  configurationVersion: 0.2.0\n" + Assertion + "  resources:\n" + GitGit);
        (actions, _) = Load(asserted, profiles: ["work"]);
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be(
            "configuration.dsc.yaml has assertions beside its resources, which the moved packages would leave behind. Nothing changed; move them by hand.");
    }

    /// <summary>Every file or none: a delete that fails after the writes puts the writes back too.</summary>
    [TestMethod]
    public async Task A_move_that_fails_part_way_puts_every_file_back()
    {
        const string Brew = "brew \"git\"\n";
        var transport = Repo()
            .WithFile(Brewfile, Brew)
            .WithFile(Winget, WingetHead + GitGit)
            .Expect(c => c.Arguments.Contains("grep"), Results.Fail(""));
        transport.FailDelete = path => path == Winget;
        var (actions, _) = Load(transport, profiles: ["work"]);
        var plan = await actions.PlanMoveSharedPackagesAsync("work");
        plan.Removed.Select(r => r.Path).Should().Equal(Brewfile, Winget);

        var result = await actions.MoveSharedPackagesAsync(plan);

        result.Problem.Should().StartWith("Couldn't move the shared packages (").And.EndWith("), so every file is as it was.");
        transport.Files[Brewfile].Should().Be(Brew);
        transport.Files[Winget].Should().Be(WingetHead + GitGit);
        transport.Files.Should().NotContainKey("/repo/Brewfile.work").And.NotContainKey("/repo/configuration.work.dsc.yaml");
    }

    [TestMethod]
    public async Task Moving_shared_packages_is_refused_for_a_name_the_repo_hasnt_got_or_with_nothing_shared()
    {
        var transport = Repo().WithFile("/repo/Brewfile.work", "brew \"jq\"\n");
        var (actions, _) = Load(transport, profiles: ["work"]);

        (await actions.PlanMoveSharedPackagesAsync("home")).Problem.Should().Be("home isn't one of the repo's profiles (work), so nothing changed.");
        (await actions.PlanMoveSharedPackagesAsync("work")).Problem.Should().Be("No package is in the shared Brewfile or WinGet configuration, so there's nothing to move.");
    }

    [TestMethod]
    public async Task A_file_changed_since_the_move_was_worked_out_stops_it_with_nothing_written()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\n");
        var (actions, _) = Load(transport, profiles: ["work"]);
        var plan = await actions.PlanMoveSharedPackagesAsync("work");
        transport.WithFile(Brewfile, "brew \"git\"\nbrew \"gh\"\n");

        var result = await actions.MoveSharedPackagesAsync(plan);

        result.Problem.Should().Be("Brewfile changed since HermitCrab worked out the move, so nothing was written. Try again.");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"gh\"\n");
        transport.Files.Should().NotContainKey("/repo/Brewfile.work");
    }

    // ---- Moving between the shared file and a profile's ----

    [TestMethod]
    public async Task A_formula_moves_from_a_profiles_brewfile_to_the_shared_one_as_it_is()
    {
        var transport = Repo()
            .WithFile(Brewfile, "# shared\r\nbrew \"git\"\r\n")
            .WithFile("/repo/Brewfile.work", "brew \"jq\", link: true # mine\nbrew \"gh\"\n");
        var editor = await Open(transport, "jq", profiles: ["work"]);
        editor.Current.Profile.Should().Be("work");

        var (_, result) = await Save(transport, editor, editor.Current with { Profile = null });

        transport.Files[Brewfile].Should().Be("# shared\r\nbrew \"git\"\r\nbrew \"jq\", link: true # mine\r\n", "it takes the CRLF of the file it goes to");
        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"gh\"\n");
        result.Summary.Should().Contain("Brewfile.work: takes out brew \"jq\"").And.Contain("Brewfile: adds brew \"jq\"");
    }

    [TestMethod]
    public async Task A_formula_moved_to_a_new_profiles_brewfile_creates_it()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"jq\"\n").WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n");
        var editor = await Open(transport, "jq", profiles: ["work"]);

        await Save(transport, editor, editor.Current with { Profile = "work" });

        transport.Files["/repo/Brewfile.work"].Should().Be("brew \"jq\"\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\n");
        transport.Files["/repo/.chezmoiignore"].Should().Contain("Brewfile.*");
    }

    /// <summary>A resource indented differently in the file it goes to is shifted to that file's indent.</summary>
    [TestMethod]
    public async Task A_winget_resource_moves_into_a_profiles_crlf_file_at_its_indent()
    {
        const string work = "properties:\r\n  resources:\r\n  - resource: Microsoft.WinGet.DSC/WinGetPackage\r\n    id: Slack\r\n    settings:\r\n      id: SlackTechnologies.Slack\r\n";
        var transport = Repo().WithFile(Winget, WingetHead + GitGit + AwsCli).WithFile("/repo/configuration.work.dsc.yaml", work);
        var editor = await Open(transport, "Git.Git", profiles: ["work"]);

        await Save(transport, editor, editor.Current with { Profile = "work" });

        transport.Files[Winget].Should().Be(WingetHead + AwsCli);
        transport.Files["/repo/configuration.work.dsc.yaml"].Should().Be(work
            + "  - resource: Microsoft.WinGet.DSC/WinGetPackage\r\n    id: Git.Git\r\n    settings:\r\n      id: Git.Git\r\n      source: winget\r\n");
    }

    [TestMethod]
    public async Task A_package_both_files_list_or_whose_entry_names_its_profiles_doesnt_move()
    {
        var both = Repo().WithFile(Brewfile, "brew \"jq\"\n").WithFile("/repo/Brewfile.work", "brew \"jq\"\n");
        var editor = await Open(both, "jq", profile: "work", profiles: ["work"]);
        editor.Destinations.Should().BeEmpty();
        editor.ForNote.Should().Be("Brewfile and Brewfile.work both list it, so it stays where it is; take it out of one first.");

        var named = Repo("items:\n  - id: jq\n    kind: package\n    backend: brew\n    profiles: [work]\n").WithFile(Brewfile, "brew \"jq\"\n");
        editor = await Open(named, "jq", profiles: ["work"]);
        editor.Destinations.Should().BeEmpty();
        editor.ForNote.Should().StartWith("hermitcrab.yaml names its profiles itself");
    }

    // ---- What isn't edited here ----

    [TestMethod]
    public async Task A_brewfile_entry_that_goes_on_past_its_line_isnt_edited_and_the_brewfile_is_offered()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"jq\",\n  args: [\"HEAD\"]\nbrew \"git\"\n");
        var (actions, items) = Load(transport);

        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "jq"));

        editor.Refusal.Should().Be("brew \"jq\" goes on past its line in the Brewfile, so it isn't edited here; edit it there.");
        editor.OpenInstead.Should().Be("Brewfile");
        (await editor.PlanAsync(editor.Current with { Note = "x" })).Problem.Should().Be(editor.Refusal);
    }

    [TestMethod]
    public async Task A_package_from_a_templated_mise_config_isnt_edited()
    {
        const string config = "[tools]\nnode = \"22\"\n";
        var transport = Repo(miseSource: "/repo/dot_config/mise/config.toml.tmpl").WithFile("/repo/dot_config/mise/config.toml.tmpl", config);
        var (actions, items) = Load(transport, miseConfig: config);

        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "node"));

        editor.Refusal.Should().Be("mise's config is a template in the spec repo, so what it lists isn't edited here; edit dot_config/mise/config.toml.tmpl instead.");
        editor.OpenInstead.Should().Be("dot_config/mise/config.toml.tmpl");
    }

    [TestMethod]
    public async Task A_dotfile_isnt_edited_and_its_source_file_is_offered()
    {
        var transport = Repo();
        var (actions, _) = Load(transport);
        var dotfile = new CatalogItem(new SpecItem(".zshrc", ItemKind.Dotfile), new NativeEntry(".zshrc"));

        var editor = await actions.BeginEditAsync(dotfile);

        editor.Refusal.Should().Be("A dotfile is its own file, so it isn't edited here. Open it in the Spec view, where e opens your editor.");
        editor.OpenInstead.Should().Be("dot_zshrc");
    }

    [TestMethod]
    public async Task A_spec_with_errors_isnt_edited()
    {
        var transport = Repo("items:\n  - id: jq\n    kind: package\n    backend: brew\n").WithFile(Brewfile, "brew \"jq\"\n");
        var (actions, items) = Load(transport);
        transport.WithFile(Spec, "items:\n  - id: jq\n    kind: nonsense\n");

        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "jq"));

        editor.Refusal.Should().Be("hermitcrab.yaml has errors, so nothing in it can be edited safely; fix it first.");
    }

    // ---- Saving: all or nothing ----

    [TestMethod]
    public async Task Saving_what_the_item_has_writes_nothing_and_says_so()
    {
        var transport = Repo("items:\n  - id: jq\n    kind: package\n    backend: brew\n    note: \"x\"\n").WithFile(Brewfile, "brew \"jq\"\n");
        var editor = await Open(transport, "jq");

        var plan = await editor.PlanAsync(editor.Current with { Note = " x " });
        var result = await editor.SaveAsync(plan);

        plan.IsEmpty.Should().BeTrue();
        result.Should().Be(new SetupResult(null, "Nothing changed in jq, so nothing was written."));
    }

    [TestMethod]
    public async Task A_file_changed_on_disk_since_the_form_opened_stops_the_save_and_nothing_is_written()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n").WithFile(Winget, WingetHead + AwsCli);
        var editor = await Open(transport, "awscli", profiles: ["work"]);
        var plan = await editor.PlanAsync(editor.Current with { Note = "AWS", Profile = "work" });
        transport.WithFile(Winget, WingetHead + AwsCli + GitGit);

        var result = await editor.SaveAsync(plan);

        result.Problem.Should().Be("configuration.dsc.yaml changed on disk since the form opened, so nothing was written. Close it and edit again.");
        transport.Files[Spec].Should().Be("items: []\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");
        transport.Files.Should().NotContainKey("/repo/Brewfile.work");
    }

    [TestMethod]
    public async Task A_write_that_fails_puts_back_every_file_written_before_it()
    {
        var transport = Repo().WithFile(Brewfile, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n").WithFile(Winget, WingetHead + AwsCli);
        var editor = await Open(transport, "awscli", profiles: ["work"]);
        var plan = await editor.PlanAsync(editor.Current with { Note = "AWS", Profile = "work" });
        plan.Writes.Count.Should().BeGreaterThan(2);
        transport.FailWrite = path => path == plan.Writes[^1].Path;

        var result = await editor.SaveAsync(plan);

        result.Problem.Should().StartWith("Couldn't save awscli (").And.EndWith("), so every file is as it was.");
        transport.Files[Spec].Should().Be("items: []\n");
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");
        transport.Files[Winget].Should().Be(WingetHead + AwsCli);
    }

    // ---- Toolchains ----

    /// <summary>.NET 10 to 11 through mise: the version, the id that followed it, and mise's entry, in one save.</summary>
    [TestMethod]
    public async Task A_dotnet_toolchain_through_mise_goes_from_10_to_11_with_its_id()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n  - id: git\n    kind: package\n    backend: brew\n    note: \"x\"\n";
        const string config = "[tools]\ndotnet = \"10\"\nnode = \"22\"\n";
        var transport = Repo(spec, MiseSource).WithFile(MiseSource, config).WithFile(Brewfile, "brew \"git\"\n");
        var editor = await Open(transport, "dotnet-10", miseConfig: config);
        editor.Version.Should().Be(EditVersion.Toolchain);
        editor.Current.Version.Should().Be("10");
        editor.Current.Via.Should().Be(ToolchainInstaller.Mise);

        var (plan, result) = await Save(transport, editor, editor.Current with { Version = "11", Id = "dotnet-11" });

        plan.Id.Should().Be("dotnet-11");
        transport.Files[Spec].Should().Be(spec.Replace("id: dotnet-10", "id: \"dotnet-11\"").Replace("version: \"10\"", "version: \"11\""));
        transport.Files[MiseSource].Should().Be("[tools]\ndotnet = \"11\"\nnode = \"22\"\n");
        result.Summary.Should().Be("Saved dotnet-11: hermitcrab.yaml: id dotnet-11, version 11; mise's config: dotnet = \"11\". Nothing was installed or upgraded; it's checked again.");
    }

    /// <summary>When chezmoi can't say where mise's config is, a mise toolchain isn't edited: its version would change in
    /// hermitcrab.yaml and not in what mise installs.</summary>
    [TestMethod]
    public async Task A_mise_toolchain_is_not_edited_when_chezmoi_cant_say_where_mises_config_is()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n";
        var transport = Repo(spec);
        var (actions, items) = Load(transport, miseConfig: "[tools]\ndotnet = \"10\"\n");

        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == "dotnet-10"));

        editor.Refusal.Should().Be("chezmoi couldn't say where ~/.config/mise/config.toml is in the spec repo, so dotnet-10 isn't edited here.");
        transport.Files.Keys.Should().Equal([Spec], "nothing was written");
    }

    /// <summary>Through Microsoft's installer on Windows the version is the WinGet package's name.</summary>
    [TestMethod]
    public async Task An_official_dotnet_toolchain_on_windows_renames_its_winget_package()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n    os: [windows]\n";
        var sdk10 = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Microsoft.DotNet.SDK.10\n      settings:\n        id: Microsoft.DotNet.SDK.10\n        source: winget\n";
        var transport = Repo(spec).WithFile(Winget, WingetHead + GitGit + sdk10);
        var editor = await Open(transport, "dotnet-10");

        await Save(transport, editor, editor.Current with { Version = "11", Id = "dotnet-11" });

        transport.Files[Winget].Should().Be(WingetHead + GitGit + sdk10.Replace("SDK.10", "SDK.11"));
        Item(transport, "dotnet-11").Version.Should().Be("11");
    }

    /// <summary>Two .NET toolchains side by side: one moving to 11 doesn't touch the other's package.</summary>
    [TestMethod]
    public async Task Moving_one_of_two_dotnet_toolchains_leaves_the_others_package()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"10\"\n    os: [windows]\n"
            + "  - id: dotnet-9\n    kind: toolchain\n    runtime: dotnet\n    via: official\n    version: \"9\"\n    os: [windows]\n";
        var sdk9 = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Microsoft.DotNet.SDK.9\n      settings:\n        id: Microsoft.DotNet.SDK.9\n        source: winget\n";
        var sdk10 = sdk9.Replace("SDK.9", "SDK.10");
        var transport = Repo(spec).WithFile(Winget, WingetHead + sdk9 + sdk10);
        var editor = await Open(transport, "dotnet-9");

        (await editor.PlanAsync(editor.Current with { Version = "10" })).Problem.Should().Be("Microsoft.DotNet.SDK.10 is already in configuration.dsc.yaml.");

        await Save(transport, editor, editor.Current with { Version = "11", Id = "dotnet-11" });
        WingetConfigurationParser.Parse(transport.Files[Winget]).Packages.Select(p => p.PackageId).Should().Equal("Microsoft.DotNet.SDK.11", "Microsoft.DotNet.SDK.10");
    }

    [TestMethod]
    public async Task A_toolchain_id_another_item_has_is_refused()
    {
        const string spec = "items:\n  - id: node-22\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n    default: true\n  - id: node-24\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n";
        var transport = Repo(spec).WithFile(Brewfile, "brew \"fnm\"\n");
        var editor = await Open(transport, "node-22");

        (await editor.PlanAsync(editor.Current with { Version = "24", Id = "node-24" })).Problem.Should().Be("hermitcrab.yaml already has an item called node-24. Give it another id.");
    }

    /// <summary>fnm has one default Node, and the spec refuses two or none, so the toolchain made the default takes it
    /// from the one that had it in the same write; moving it back leaves the file as it was.</summary>
    [TestMethod]
    public async Task Fnms_default_moves_from_one_toolchain_to_the_other_and_back()
    {
        const string spec = "items:\n  - id: node-22\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n    default: true\n  - id: node-24\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"24\"\n";
        var transport = Repo(spec).WithFile(Brewfile, "brew \"fnm\"\n");
        var editor = await Open(transport, "node-24");
        editor.Current.Default.Should().BeFalse();

        var (_, result) = await Save(transport, editor, editor.Current with { Default = true });
        transport.Files[Spec].Should().Be(spec.Replace("    version: \"22\"\n    default: true\n", "    version: \"22\"\n") + "    default: true\n");
        result.Summary.Should().Contain("hermitcrab.yaml: fnm's default, node-22 isn't fnm's default any more");

        editor = await Open(transport, "node-22");
        await Save(transport, editor, editor.Current with { Default = true });
        transport.Files[Spec].Should().Be(spec);

        editor = await Open(transport, "node-22");
        (await editor.PlanAsync(editor.Current with { Default = false })).Problem.Should().Contain("fnm has one default");
    }

    /// <summary>The catalog makes the only fnm toolchain the default itself, so ticking it writes nothing.</summary>
    [TestMethod]
    public async Task The_only_fnm_toolchain_is_the_default_already_and_writes_no_key()
    {
        const string spec = "items:\n  - id: node\n    kind: toolchain\n    runtime: node\n    via: fnm\n    version: \"22\"\n";
        var transport = Repo(spec).WithFile(Brewfile, "brew \"fnm\"\n");
        var editor = await Open(transport, "node");

        (await editor.PlanAsync(editor.Current with { Default = editor.Current.Default })).IsEmpty.Should().BeTrue();
    }

    /// <summary>From mise to fnm: the spec says fnm, fnm goes in the Brewfile with its scripts, and mise's entry for it
    /// comes out, since nothing else stands for it.</summary>
    [TestMethod]
    public async Task A_toolchain_moved_from_mise_to_fnm_writes_fnms_files_and_takes_out_mises_entry()
    {
        const string spec = "items:\n  - id: node\n    kind: toolchain\n    runtime: node\n    via: mise\n    version: \"22\"\n";
        const string config = "[tools]\nnode = \"22\"\nripgrep = \"15\"\n";
        var transport = Repo(spec, MiseSource).WithFile(MiseSource, config).WithFile(Brewfile, "brew \"git\"\n").WithFile("/repo/.chezmoiignore", "hermitcrab.yaml\nBrewfile\n");
        var editor = await Open(transport, "node", miseConfig: config);
        editor.ChoosesInstaller.Should().BeTrue();

        var (_, result) = await Save(transport, editor, editor.Current with { Via = ToolchainInstaller.Fnm });

        Item(transport, "node").Via.Should().Be(ToolchainInstaller.Fnm);
        transport.Files[Brewfile].Should().Be("brew \"git\"\nbrew \"fnm\"\n");
        transport.Files[MiseSource].Should().Be("[tools]\nripgrep = \"15\"\n");
        transport.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl");
        result.Summary.Should().Contain("mise's config: takes out node");
    }

    [TestMethod]
    public async Task An_installer_that_doesnt_run_here_is_refused()
    {
        const string spec = "items:\n  - id: dotnet\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n";
        var transport = Repo(spec, MiseSource).WithFile(MiseSource, "[tools]\ndotnet = \"10\"\n");
        var editor = await Open(transport, "dotnet", miseConfig: "[tools]\ndotnet = \"10\"\n");

        (await editor.PlanAsync(editor.Current with { Via = ToolchainInstaller.Fnm })).Problem.Should().StartWith("fnm doesn't install .NET SDK on macOS");
    }

    // ---- Settings and folders ----

    [TestMethod]
    public async Task A_settings_check_and_note_change_and_a_librarys_check_stays()
    {
        const string spec = "items:\n  - id: dock\n    kind: setting\n    check: \"defaults read com.apple.dock autohide\" # exit 0\n    apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"\n";
        var transport = Repo(spec);
        var editor = await Open(transport, "dock");
        editor.CanEditCheck.Should().BeTrue();

        await Save(transport, editor, editor.Current with { Check = "defaults read com.apple.dock autohide | grep -q 1", Note = "Hide the Dock" });

        transport.Files[Spec].Should().Be("items:\n  - id: dock\n    kind: setting\n    check: \"defaults read com.apple.dock autohide | grep -q 1\" # exit 0\n    apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"\n    note: \"Hide the Dock\"\n");
        (await (await Open(transport, "dock")).PlanAsync(editor.Current with { Check = " " })).Problem.Should().Be("A setting needs a check command: exit 0 means it's set.");
    }

    [TestMethod]
    public async Task A_folders_path_changes_single_quoted_and_dropbox_keeps_its_rule()
    {
        const string spec = "items:\n  - id: documents\n    kind: folder\n    folder: documents\n    path: 'D:\\Docs'\n  - id: dropbox\n    kind: folder\n    folder: dropbox\n    path: 'D:\\Dropbox'\n";
        var transport = Repo(spec);
        var editor = await Open(transport, "documents");

        await Save(transport, editor, editor.Current with { Path = "E:\\Bob's Docs" });
        Item(transport, "documents").Path.Should().Be("E:\\Bob's Docs");
        transport.Files[Spec].Should().Contain("    path: 'E:\\Bob''s Docs'\n").And.EndWith("  - id: dropbox\n    kind: folder\n    folder: dropbox\n    path: 'D:\\Dropbox'\n");

        editor = await Open(transport, "dropbox");
        (await editor.PlanAsync(editor.Current with { Path = "E:\\Sync" })).Problem.Should().StartWith("Dropbox names its folder itself");
    }

    // ---- The text edits, directly ----

    [TestMethod]
    [DataRow(" \"old\" # why", "# why")]
    [DataRow(" 'it''s # not' # why", "# why")]
    [DataRow(" \"a \\\" # b\"", null)]
    [DataRow(" [macos] # Macs", "# Macs")]
    [DataRow(" plain", null)]
    public void A_keys_trailing_comment_is_found_after_a_quoted_value(string rest, string? comment) =>
        RepoActions.TrailingComment(rest).Should().Be(comment);

    [TestMethod]
    public void A_brew_line_already_in_the_file_it_goes_to_isnt_moved() =>
        RepoActions.MoveBrewLine("brew \"jq\"\n", "brew \"jq\"\n", "jq", "brew", "Brewfile", "Brewfile.work").Problem.Should().Be("jq is already in Brewfile.work.");

    [TestMethod]
    public void A_resource_goes_into_an_empty_resources_list()
    {
        var (from, to, problem) = RepoActions.MoveWingetResource(WingetHead + GitGit + AwsCli, "properties:\n  resources: [] # none yet\n", "Git.Git", "configuration.dsc.yaml", "configuration.work.dsc.yaml");

        problem.Should().BeNull();
        from.Should().Be(WingetHead + AwsCli);
        to.Should().Be("properties:\n  resources: # none yet\n" + GitGit);
    }

    [TestMethod]
    public void A_pin_on_settings_written_inline_is_refused() =>
        RepoActions.WithWingetVersion("properties:\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      settings: { id: Git.Git }\n", "Git.Git", "1.0").Problem
            .Should().Be("Git.Git's settings in configuration.dsc.yaml aren't written as a block, so its version is changed there by hand.");
}
