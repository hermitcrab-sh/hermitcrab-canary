using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fonts;

/// <summary>Fonts in the repo's <c>fonts/</c>: listed, named in the spec, checked, fixed, added and removed. The scripts
/// themselves are <see cref="FontScriptTests"/>'.</summary>
[TestClass]
public sealed class RepoFontsTests
{
    private const string MacScript = "/repo/.chezmoiscripts/run_onchange_after_install-fonts.sh.tmpl";
    private const string Installed = "/Users/tester/Library/Fonts/";

    private static FakeTransport Repo() => new FakeTransport()
        .WithFile("/repo/fonts/JetBrains Mono/JetBrainsMono-Regular.ttf", "regular")
        .WithFile("/repo/fonts/JetBrains Mono/otf/JetBrainsMono-Bold.OTF", "bold")
        .WithFile("/repo/fonts/JetBrains Mono/OFL.txt", "license")
        .WithFile("/repo/fonts/Hack.ttf", "hack")
        .WithFile("/repo/fonts/._Hack.ttf", "junk")
        .WithFile("/repo/fonts/README.md", "read me")
        .WithFile("/repo/fonts/empty/notes.txt", "no fonts");

    private static async Task<NativeSource> Read(FakeTransport transport) => (await RepoFonts.ReadAsync(transport, transport.Target, "/repo"))!;

    private static async Task<IReadOnlyList<CatalogItem>> Items(FakeTransport transport, string spec = "items: []\n") =>
        BuildCatalog(spec, await Read(transport));

    // ---- What fonts/ lists ----

    [TestMethod]
    public async Task A_folder_is_one_item_with_every_font_file_in_it_and_so_is_a_loose_file()
    {
        var fonts = await Read(Repo());

        fonts.Entries.Select(e => e.Id).Should().Equal("fonts/Hack.ttf", "fonts/JetBrains Mono");
        fonts.Entries[0].Files.Should().Equal("fonts/Hack.ttf");
        fonts.Entries[1].Files.Should().Equal("fonts/JetBrains Mono/JetBrainsMono-Regular.ttf", "fonts/JetBrains Mono/otf/JetBrainsMono-Bold.OTF");
        (await RepoFonts.ReadAsync(new FakeTransport(), new FakeTransport().Target, "/repo")).Should().BeNull("the repo has no fonts/");
        RepoFonts.Clashes(fonts).Should().BeEmpty();

        var clashing = await Read(Repo().WithFile("/repo/fonts/Other/hack.TTF", "x"));
        RepoFonts.Clashes(clashing).Should().ContainSingle().Which.Message.Should()
            .StartWith("fonts/Hack.ttf and fonts/Other/hack.TTF have the same file name");
    }

    [TestMethod]
    public async Task A_spec_entry_adds_to_the_font_it_names_rather_than_listing_it_twice()
    {
        var items = await Items(Repo(), "items:\n  - id: mono\n    kind: font\n    path: fonts/JetBrains Mono\n    profiles: work\n    note: For the terminal\n");

        items.Select(i => i.Id).Should().Equal("mono", "fonts/Hack.ttf");
        items[0].Native!.Files.Should().HaveCount(2);
        items[0].Item.Os.Should().Equal(TargetOs.MacOS, TargetOs.Windows);
        items[1].Kind.Should().Be(ItemKind.Font);
        items[1].InSpec.Should().BeFalse();
        Applicability.CantCheckHere(items[1], new FakeTransport().Target with { Os = TargetOs.Linux })!.State.Should().Be(ItemState.CantCheckHere);
    }

    [TestMethod]
    [DataRow("", "a font needs its `path` in the repo")]
    [DataRow("    path: JetBrains Mono\n", "directly in fonts/")]
    [DataRow("    path: fonts/JetBrains Mono/\n", "directly in fonts/")]
    [DataRow("    path: fonts/a/b.ttf\n", "directly in fonts/")]
    [DataRow("    path: fonts/a\n    os: [macos, linux]\n", "on macOS and Windows only")]
    [DataRow("    path: fonts/a\n    folder: documents\n", "`folder` only applies to")]
    [DataRow("    path: fonts/a\n  - id: g\n    kind: font\n    path: fonts/A\n", "are both fonts/a: keep one")]
    public void A_font_the_scripts_couldnt_match_is_refused_by_the_loader(string rest, string error)
    {
        var result = SpecLoader.Parse("items:\n  - id: f\n    kind: font\n" + rest);

        result.Diagnostics.Should().ContainSingle(d => d.Severity == DiagnosticSeverity.Error).Which.Message.Should().Contain(error);
    }

    [TestMethod]
    public void A_font_with_no_os_is_for_mac_and_windows_even_when_the_repo_doesnt_have_it() =>
        SpecLoader.Parse("items:\n  - id: f\n    kind: font\n    path: fonts/a\n").Spec!.Items.Single().Os
            .Should().Equal(TargetOs.MacOS, TargetOs.Windows);

    // ---- Checking ----

    [TestMethod]
    public async Task On_a_mac_a_font_is_ok_only_when_every_file_is_installed_with_the_repos_contents()
    {
        var transport = Repo();
        async Task<(ItemState, string)> Check() => ById(await new FontBackend().CheckAsync(await Items(transport), Context(transport)))["fonts/JetBrains Mono"];

        (await Check()).Should().Be((ItemState.Missing, "None of its 2 files are installed."));
        transport.WithFile(Installed + "JetBrainsMono-Regular.ttf", "regular");
        (await Check()).Should().Be((ItemState.Drifted, "1 of its 2 files isn't installed."));
        transport.WithFile(Installed + "JetBrainsMono-Bold.OTF", "an older bold");
        (await Check()).Should().Be((ItemState.Drifted, "1 of its 2 files differs from the repo's."));
        transport.WithFile(Installed + "JetBrainsMono-Bold.OTF", "bold");
        (await Check()).Should().Be((ItemState.Ok, "2 files, installed for this user."));
        transport.Calls.Should().BeEmpty("a Mac has no registry to ask");
    }

    [TestMethod]
    public async Task On_windows_a_font_has_to_be_registered_too()
    {
        static string Base64(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
        const string Fonts = @"C:\Users\Jörg\AppData\Local\Microsoft\Windows\Fonts\";
        var registry = "";
        var transport = new FakeTransport().WithFile(@"/repo\fonts\Hack.ttf", "hack").WithFile(Fonts + "Hack.ttf", "hack")
            .Expect(c => c.Executable == "pwsh", _ => Results.Ok($"LOCALAPPDATA={Base64(@"C:\Users\Jörg\AppData\Local")}\r\n{registry}"));
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\Jörg" };
        var item = Item(new SpecItem("hack", ItemKind.Font) { Path = "fonts/Hack.ttf" }, new NativeEntry("fonts/Hack.ttf") { Files = ["fonts/Hack.ttf"] });
        async Task<ItemResult> Check() => (await new FontBackend().CheckAsync([item], Context(transport))).Single();

        var result = await Check();
        (result.State, result.Summary).Should().Be((ItemState.Drifted, "It isn't registered with Windows, so no app sees it."));

        registry = Base64(Fonts.ToLowerInvariant() + "hack.ttf") + "\r\n";
        (await Check()).State.Should().Be(ItemState.Ok, "Windows' paths have no case");
    }

    [TestMethod]
    public async Task A_registry_that_cant_be_read_is_a_failed_check_not_a_missing_font()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "pwsh", Results.Fail("Access is denied."));
        transport.Target = transport.Target with { Os = TargetOs.Windows };

        var result = (await new FontBackend().CheckAsync([Item(new SpecItem("f", ItemKind.Font) { Path = "fonts/f.ttf" })], Context(transport))).Single();

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Contain("Access is denied.");
    }

    // ---- Fixing ----

    [TestMethod]
    public async Task A_fix_writes_the_script_a_repo_lacks_and_runs_it_once_for_every_font()
    {
        var transport = Repo()
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState": {}, "scriptState": {}}"""))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var results = (await Items(transport)).Select(i => new ItemResult(i, ItemState.Missing, "")).ToList();

        var plan = await new Fixer().PlanAsync(results, Context(transport));

        plan.Refused.Should().BeEmpty();
        var action = plan.Actions.Should().ContainSingle().Which;
        action.Description.Should().Be("Add .chezmoiscripts/run_onchange_after_install-fonts.sh.tmpl to the repo (uncommitted) and run it: "
            + "it installs fonts/Hack.ttf, fonts/JetBrains Mono for this user.");
        action.Target.Should().Be("/Users/tester/.chezmoiscripts/install-fonts.sh");
        action.Step.Should().Be(FixStep.ScriptAfterFiles);
        (await new Fixer().ApplyAsync(plan, Context(transport))).Ok.Should().BeTrue();
        transport.Files[MacScript].Should().Be(RepoFonts.Script(TargetOs.MacOS));
    }

    [TestMethod]
    public async Task A_fix_reruns_the_script_and_refuses_a_font_the_repo_doesnt_have()
    {
        var transport = Repo()
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(RepoFonts.SourcePath(TargetOs.MacOS) + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState": {"/Users/tester/.chezmoiscripts/install-fonts.sh": {}}, "scriptState": {}}"""));
        var items = await Items(transport, "items:\n  - id: gone\n    kind: font\n    path: fonts/Gone\n  - id: hack\n    kind: font\n    path: fonts/Hack.ttf\n");
        var checkedItems = await new FontBackend().CheckAsync([.. items.Where(i => i.InSpec)], Context(transport));

        var plan = await new Fixer().PlanAsync(checkedItems, Context(transport));

        var action = plan.Actions.Should().ContainSingle().Which;
        action.Items.Select(i => i.Id).Should().Equal("hack");
        action.ClearState.Should().Equal(("entryState", "/Users/tester/.chezmoiscripts/install-fonts.sh"));
        action.Writes.Should().BeEmpty();
        plan.Refused.Single().Summary.Should().Be("Can't fix: There's no fonts/Gone in the repo to install.");
    }

    // ---- Adding ----

    private static RepoActions Actions(FakeTransport transport, params CatalogItem[] items) =>
        new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []));

    [TestMethod]
    [DataRow(@"/Users/tester/Downloads/Fira\ Code/", "a folder dragged onto a Mac's terminal")]
    [DataRow("'/Users/tester/Downloads/Fira Code'", "a quoted path")]
    [DataRow("~/Downloads/Fira Code", "a path from the home folder")]
    public async Task Adding_a_folder_copies_its_fonts_with_both_scripts_and_the_ignore_line(string path, string why)
    {
        var transport = new FakeTransport()
            .WithFile("/repo/.chezmoiignore", "hermitcrab.yaml")
            .WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .WithFile("/Users/tester/Downloads/Fira Code/ttf/FiraCode-Bold.ttf", "bold")
            .WithFile("/Users/tester/Downloads/Fira Code/variable/FiraCode[wght].ttf", "variable")
            .WithFile("/Users/tester/Downloads/Fira Code/web/FiraCode.woff2", "web");

        var result = await Actions(transport).AddFontAsync(path);

        result.Problem.Should().BeNull(why);
        result.Summary.Should().StartWith("Added fonts/Fira Code (2 files) to the repo.");
        transport.Files.Keys.Where(k => k.StartsWith("/repo/", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "/repo/.chezmoiignore", "/repo/hermitcrab.yaml", "/repo/fonts/Fira Code/FiraCode-Bold.ttf", "/repo/fonts/Fira Code/FiraCode[wght].ttf",
            MacScript, "/repo/.chezmoiscripts/run_onchange_after_install-fonts.ps1.tmpl");
        transport.Files["/repo/.chezmoiignore"].Should().Be("hermitcrab.yaml\nfonts/**\n");
        transport.Files["/repo/hermitcrab.yaml"].Should().Be("items: []\n", "fonts/ is the list, so only a note needs an entry");
    }

    [TestMethod]
    public async Task A_star_picks_a_family_out_of_the_installed_fonts_and_a_note_goes_in_the_spec()
    {
        var transport = new FakeTransport()
            .WithFile(Installed + "JetBrainsMono-Bold.ttf", "bold")
            .WithFile(Installed + "JetBrainsMono-Regular.ttf", "regular")
            .WithFile(Installed + "Hack.ttf", "hack");

        var result = await Actions(transport).AddFontAsync("~/Library/Fonts/jetbrainsmono-*", "For the \"terminal\"");

        result.Problem.Should().BeNull();
        transport.Files.Keys.Where(k => k.StartsWith("/repo/fonts/", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "/repo/fonts/jetbrainsmono/JetBrainsMono-Bold.ttf", "/repo/fonts/jetbrainsmono/JetBrainsMono-Regular.ttf");
        var item = SpecLoader.Parse(transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items.Single();
        (item.Id, item.Kind, item.Path, item.Note).Should().Be(("jetbrainsmono-font", ItemKind.Font, "fonts/jetbrainsmono", "For the \"terminal\""));
    }

    [TestMethod]
    [DataRow("", "Give it the path")]
    [DataRow("~/none", "There's nothing at /Users/tester/none.")]
    [DataRow("~/notes.txt", "isn't a font file")]
    [DataRow("~/empty", "has no font files")]
    [DataRow("~/*", "Start the name with the font's own")]
    [DataRow("~/no*/x.ttf", "There's nothing at")]
    [DataRow("~/twice", "more than once")]
    [DataRow("~/Hack.ttf", "already has fonts/Hack.ttf")]
    [DataRow("~/clash", "already has fonts/JetBrains Mono/JetBrainsMono-Regular.ttf")]
    [DataRow("~/odd", "isn't a name every OS can have")]
    public async Task What_cant_be_added_is_refused_and_nothing_is_written(string path, string problem)
    {
        var transport = Repo()
            .WithFile("/Users/tester/notes.txt", "x").WithFile("/Users/tester/empty/a.woff2", "x").WithFile("/Users/tester/Hack.ttf", "x")
            .WithFile("/Users/tester/twice/a/F.ttf", "x").WithFile("/Users/tester/twice/b/f.ttf", "x")
            .WithFile("/Users/tester/clash/JetBrainsMono-Regular.ttf", "x").WithFile("/Users/tester/odd/a:b.ttf", "x");
        var before = transport.Files;

        var result = await Actions(transport).AddFontAsync(path);

        result.Problem.Should().Contain(problem);
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task A_copy_that_fails_leaves_no_half_added_font()
    {
        var transport = new FakeTransport { FailWrite = p => p.EndsWith("B.ttf", StringComparison.Ordinal) }
            .WithFile("/Users/tester/F/A.ttf", "a").WithFile("/Users/tester/F/B.ttf", "b");

        var result = await Actions(transport).AddFontAsync("~/F", "A note");

        result.Problem.Should().StartWith("Couldn't copy F into the repo:");
        transport.Files.Keys.Should().NotContain(k => k.StartsWith("/repo/fonts/", StringComparison.Ordinal))
            .And.NotContain("/repo/hermitcrab.yaml", "the note's entry would name a font that isn't there");
    }

    // ---- Removing ----

    [TestMethod]
    public async Task Removing_a_font_deletes_it_from_the_repo_and_the_last_one_takes_the_scripts()
    {
        var transport = Repo().WithFile(MacScript, "x").WithFile(Installed + "Hack.ttf", "hack")
            .WithFile("/repo/hermitcrab.yaml", "items:\n  - id: hack\n    kind: font\n    path: fonts/Hack.ttf\n");
        var items = await Items(transport, transport.Files["/repo/hermitcrab.yaml"]);
        var (hack, mono) = (items.Single(i => i.Id == "hack"), items.Single(i => i.Id == "fonts/JetBrains Mono"));

        var first = await Actions(transport, [.. items]).RemoveAsync(hack);

        first.Summary.Should().Be("Removed hack from fonts/ and hermitcrab.yaml. It stays installed on this machine.");
        transport.Files.Keys.Should().NotContain("/repo/fonts/Hack.ttf").And.Contain([MacScript, Installed + "Hack.ttf", "/repo/fonts/JetBrains Mono/JetBrainsMono-Regular.ttf"]);

        var last = await Actions(transport, mono).RemoveAsync(mono);

        last.Summary.Should().Be("Removed fonts/JetBrains Mono from fonts/. Also took out the chezmoi script that installed it. It stays installed on this machine.");
        transport.Files.Keys.Should().NotContain(k => k.StartsWith("/repo/fonts/JetBrains Mono", StringComparison.Ordinal)).And.NotContain(MacScript);
    }

    // ---- Editing ----

    [TestMethod]
    public async Task A_note_on_a_font_only_fonts_lists_makes_its_spec_entry_and_a_later_edit_changes_that_one()
    {
        var transport = Repo().WithFile("/repo/hermitcrab.yaml", "items:\n  - id: hack-font   # taken\n    kind: wish\n");
        var items = await Items(transport, transport.Files["/repo/hermitcrab.yaml"]);
        var editor = await Actions(transport, [.. items]).BeginEditAsync(items.Single(i => i.Id == "fonts/Hack.ttf"));

        editor.Refusal.Should().BeNull();
        (await editor.PlanAsync(editor.Current)).IsEmpty.Should().BeTrue();
        var plan = await editor.PlanAsync(editor.Current with { Note = "For \"code\"" });
        plan.Problem.Should().BeNull();
        plan.Id.Should().Be("hack-ttf-font");
        plan.Changes.Should().Equal("hermitcrab.yaml: note");
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();

        var yaml = transport.Files["/repo/hermitcrab.yaml"];
        yaml.Should().StartWith("items:\n  - id: hack-font   # taken\n    kind: wish\n");
        items = await Items(transport, yaml);
        var font = items.Single(i => i.Kind == ItemKind.Font && i.Item.Path == "fonts/Hack.ttf");
        (font.Id, font.Item.Note, font.Native is not null).Should().Be(("hack-ttf-font", "For \"code\"", true));

        editor = await Actions(transport, [.. items]).BeginEditAsync(font);
        editor.Current.Note.Should().Be("For \"code\"");
        plan = await editor.PlanAsync(editor.Current with { Note = "Mono" });
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();
        SpecLoader.Parse(transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items.Select(i => (i.Id, i.Note)).Should().Equal(("hack-font", null), ("hack-ttf-font", "Mono"));
    }

    // ---- Loading ----

    [TestMethod]
    public async Task A_fonts_folder_chezmoi_would_copy_home_is_warned_about_and_never_listed_as_dotfiles()
    {
        var transport = Repo().WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".zshrc\nfonts/Hack.ttf\nfonts/JetBrains Mono/OFL.txt\n"));

        var load = await Workspace.LoadAsync(transport, "/repo");

        load.Workspace!.Items.Select(i => (i.Id, i.Kind)).Should().BeEquivalentTo(
            [(".zshrc", ItemKind.Dotfile), ("fonts/Hack.ttf", ItemKind.Font), ("fonts/JetBrains Mono", ItemKind.Font)]);
        load.Diagnostics.Should().ContainSingle(d => d.Message.Contains("Add fonts/** to .chezmoiignore."));
    }
}
