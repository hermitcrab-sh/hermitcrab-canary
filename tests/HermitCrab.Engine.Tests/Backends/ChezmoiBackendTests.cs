using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class ChezmoiBackendTests
{
    private static readonly IReadOnlyList<CatalogItem> Items =
        BuildCatalog("items: []", ChezmoiManagedParser.Parse(Fixture.Read("chezmoi/managed.txt")));

    private static bool Is(CommandRequest c, string verb) => c.Arguments.Contains(verb);

    [TestMethod]
    public void Status_reads_the_second_letter_and_skips_scripts_and_settled_lines()
    {
        ChezmoiStatus.Parse(Fixture.Read("chezmoi/status.txt")).Should().BeEquivalentTo(
            new Dictionary<string, char> { [".gitconfig"] = 'A', [".newfile"] = 'A', [".zshrc"] = 'M' });

        // First letter set, second blank: changed since chezmoi last wrote it, but it already matches the source.
        ChezmoiStatus.Parse("M  .vimrc\n").Should().BeEmpty();
        ChezmoiStatus.Parse(" D .old-config\r\n").Should().BeEquivalentTo(new Dictionary<string, char> { [".old-config"] = 'D' });
    }

    [TestMethod]
    public async Task Recorded_status_gives_missing_drifted_and_ok_per_file()
    {
        var transport = new FakeTransport().Expect(c => Is(c, "status"), Results.Ok(Fixture.Read("chezmoi/status-files.txt")));

        var results = ById(await new ChezmoiBackend().CheckAsync(Items, Context(transport)));

        results.Should().BeEquivalentTo(new Dictionary<string, (ItemState, string)>
        {
            [".config/ghostty/config"] = (ItemState.Ok, "Matches the source."),
            [".gitconfig"] = (ItemState.Missing, "Not on disk; chezmoi apply would create it."),
            [".newfile"] = (ItemState.Missing, "Not on disk; chezmoi apply would create it."),
            [".zshrc"] = (ItemState.Drifted, "Differs from the source; chezmoi apply would change it."),
        });

        var call = transport.Calls.Should().ContainSingle().Which;
        call.Executable.Should().Be("chezmoi");
        call.Arguments.Should().Equal("--source", Repo, "--no-tty", "status", "--exclude=scripts");
    }

    [TestMethod]
    public async Task A_spec_dotfile_matches_chezmoi_by_path_and_keeps_its_id_and_note()
    {
        var items = BuildCatalog("""
            items:
              - id: zshrc
                kind: dotfile
                path: ~/.zshrc
                note: Shell setup.
            """, ChezmoiManagedParser.Parse(Fixture.Read("chezmoi/managed.txt")));
        var transport = new FakeTransport().Expect(c => Is(c, "status"), Results.Ok(Fixture.Read("chezmoi/status-files.txt")));

        var zshrc = (await new ChezmoiBackend().CheckAsync(items, Context(transport))).Single(r => r.Id == "zshrc");

        zshrc.State.Should().Be(ItemState.Drifted);
        zshrc.Item.Item.Note.Should().Be("Shell setup.");
    }

    [TestMethod]
    public async Task A_failing_chezmoi_is_check_failed_with_its_own_words()
    {
        var noSource = new FakeTransport().Expect(c => Is(c, "status"), Results.Fail(Fixture.Read("chezmoi/status-no-source.stderr.txt")));
        (await new ChezmoiBackend().CheckAsync(Items, Context(noSource)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "chezmoi: stat /home/tester/nope: no such file or directory");

        var nowhere = new FakeTransport().Expect(_ => true, Results.NotStarted());
        (await new ChezmoiBackend().CheckAsync(Items, Context(nowhere)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "chezmoi isn't installed here (couldn't start it).");
        nowhere.Calls.Select(c => c.Executable).Should().Equal(
            "chezmoi", "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi",
            "/Users/tester/.local/bin/chezmoi", "/Users/tester/bin/chezmoi");
    }

    [TestMethod]
    public async Task A_spec_dotfile_chezmoi_doesnt_manage_says_how_to_add_it_without_running_chezmoi()
    {
        var items = BuildCatalog("items:\n  - id: vimrc\n    kind: dotfile\n    path: ~/.vimrc\n", ChezmoiManagedParser.Parse(""));
        var transport = new FakeTransport();

        var result = (await new ChezmoiBackend().CheckAsync(items, Context(transport))).Should().ContainSingle().Which;

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Be("chezmoi doesn't manage ~/.vimrc. Add it with `chezmoi add ~/.vimrc`.");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Diff_is_fetched_on_demand_for_one_file_without_a_pager()
    {
        var transport = new FakeTransport().Expect(c => Is(c, "diff"), Results.Ok(Fixture.Read("chezmoi/diff-zshrc.txt")));
        var zshrc = Items.Single(i => i.Id == ".zshrc");

        var diff = await ChezmoiBackend.DiffAsync(zshrc, Context(transport));

        diff.Should().Contain("-export EDITOR=nano").And.Contain("+export EDITOR=vim");
        transport.Calls.Single().Arguments.Should().Equal("--source", Repo, "--no-tty", "--no-pager", "diff", "/Users/tester/.zshrc");
    }

    [TestMethod]
    public async Task Managed_files_load_into_a_catalog_source_or_say_why_not()
    {
        var ok = new FakeTransport().Expect(c => Is(c, "managed"), Results.Ok(Fixture.Read("chezmoi/managed.txt")));
        var (source, failure) = await ChezmoiBackend.LoadManagedAsync(Context(ok));
        failure.Should().BeNull();
        source!.Entries.Select(e => e.Id).Should().Equal(".config/ghostty/config", ".gitconfig", ".newfile", ".zshrc");
        ok.Calls.Single().Arguments.Should().Equal("--source", Repo, "--no-tty", "managed", "--include=files,symlinks");

        var broken = new FakeTransport().Expect(_ => true, Results.Fail(Fixture.Read("chezmoi/status-no-source.stderr.txt")));
        (await ChezmoiBackend.LoadManagedAsync(Context(broken))).Should().Be(((NativeSource?)null, "chezmoi: stat /home/tester/nope: no such file or directory"));
    }

    [TestMethod]
    public void Only_the_chezmoi_backend_handles_dotfiles()
    {
        new ChezmoiBackend().Handles(Items[0]).Should().BeTrue();
        new SettingBackend().Handles(Items[0]).Should().BeFalse();
    }
}
