using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Search;

[TestClass]
public sealed class PackageListTests
{
    /// <summary>A source that answers each name with <paramref name="hits"/>, holding every search until
    /// <see cref="Gate"/> opens when it's held, and counting how many run at once.</summary>
    private sealed class ByName(string name, Func<string, PackageHit[]> hits, bool held = false) : IPackageSource
    {
        private int _running;

        private readonly Dictionary<int, TaskCompletionSource> _started = [];

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Done once <paramref name="count"/> searches have started.</summary>
        public Task WhenStarted(int count)
        {
            lock (Queries)
            {
                if (Queries.Count >= count)
                {
                    return Task.CompletedTask;
                }

                if (!_started.TryGetValue(count, out var started))
                {
                    _started[count] = started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                return started.Task;
            }
        }

        public int MostAtOnce { get; private set; }

        public List<string> Queries { get; } = [];

        public int Started
        {
            get
            {
                lock (Queries)
                {
                    return Queries.Count;
                }
            }
        }

        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
        {
            lock (Queries)
            {
                Queries.Add(query);
                MostAtOnce = Math.Max(MostAtOnce, ++_running);
                if (_started.Remove(Queries.Count, out var started))
                {
                    started.SetResult();
                }
            }

            try
            {
                if (held)
                {
                    await Gate.Task.WaitAsync(ct);
                }

                return new SourceResult(name, SearchOutcome.Answered, hits(query));
            }
            finally
            {
                lock (Queries)
                {
                    _running--;
                }
            }
        }
    }

    private static PackageHit Hit(PackageSourceKind kind, string id, string? name = null, params string[] others) =>
        new(new PackageRef(kind, id), name ?? id) { OtherIds = others };

    private static PackageHit Formula(string id, string? homepage, string? source = null) =>
        Hit(PackageSourceKind.BrewFormula, id) with { Homepage = homepage, SourceUrl = source };

    private static PackageHit Mise(string id, params string[] backends) => Hit(PackageSourceKind.Mise, id, null, backends);

    [TestMethod]
    public void Names_are_split_on_commas_and_line_breaks_but_not_spaces()
    {
        PackageList.Parse("chrome, vscode\nripgrep\r\nnode\rvisual studio code").Should()
            .Equal("chrome", "vscode", "ripgrep", "node", "visual studio code");
    }

    [TestMethod]
    [DataRow("chrome, ripgrep, node and task")]
    [DataRow("chrome, ripgrep, node, and task")]
    [DataRow("chrome, ripgrep, node AND task.")]
    [DataRow("chrome, ripgrep, node & task")]
    [DataRow("chrome, ripgrep, node, & task.  ")]
    public void A_list_written_as_a_sentence_splits_its_last_name_on_and_and_loses_its_full_stop(string text)
    {
        PackageList.Parse(text).Should().Equal("chrome", "ripgrep", "node", "task");
    }

    [TestMethod]
    public void Only_a_separate_and_on_a_line_with_a_comma_splits_and_only_the_last_full_stop_goes()
    {
        PackageList.Parse("Google.Chrome, Mozilla.Firefox.").Should().Equal("Google.Chrome", "Mozilla.Firefox");
        PackageList.Parse("pandoc, android-studio, brand&co, sandbox").Should().Equal("pandoc", "android-studio", "brand&co", "sandbox");
        // A name on a line of its own is kept whole: a line without a comma isn't a sentence.
        PackageList.Parse("Barnes and Noble\nAT & T\nnode.js").Should().Equal("Barnes and Noble", "AT & T", "node.js");
        // Only the last name of a line splits.
        PackageList.Parse("jq,\nfd and bat, eza").Should().Equal("jq", "fd and bat", "eza");
    }

    [TestMethod]
    public void Blanks_bullets_quotes_and_repeats_are_dropped()
    {
        PackageList.Parse("- chrome\n* vscode\n• ripgrep\n1. node\n2) jq\n- [ ] fd\n[x] bat\n\"fzf\"\n,, ,\n  \nChrome\nVisual Studio Code\nvisual-studio-code")
            .Should().Equal("chrome", "vscode", "ripgrep", "node", "jq", "fd", "bat", "fzf", "Visual Studio Code");
    }

    [TestMethod]
    public void A_name_keeps_what_it_is_made_of_such_as_c_plus_plus_and_a_tap()
    {
        PackageList.Parse("c++, gcc@14, homebrew/cask/firefox, npm:prettier").Should().Equal("c++", "gcc@14", "homebrew/cask/firefox", "npm:prettier");
    }

    /// <summary>Pasted text is untrusted: an escape sequence or a control character never reaches the screen or a
    /// search, and a name can't start like an option.</summary>
    [TestMethod]
    public void Escape_sequences_control_characters_and_leading_dashes_are_taken_out()
    {
        var names = PackageList.Parse("\u001b[31mripgrep\u001b[0m, --force, -rf node, jq\u0007\u0000");

        names.Should().Equal("ripgrep", "force", "rf node", "jq");
        names.Should().OnlyContain(n => !n.Any(char.IsControl));
        PackageList.Parse("- - - -x, \"-y\", -- - 'zz'").Should().Equal("x", "y", "zz");
        BrewSearchSource.CommandQuery("- - - -x1").Should().Be("x1");
        BrewSearchSource.CommandQuery(" -\t- ").Should().BeNull();
    }

    [TestMethod]
    public void A_list_is_text_with_a_comma_or_a_line_break()
    {
        PackageList.IsList("ripgrep").Should().BeFalse();
        PackageList.IsList("visual studio code").Should().BeFalse();
        PackageList.IsList("chrome,").Should().BeTrue();
        PackageList.IsList("chrome\nvscode").Should().BeTrue();
        PackageList.IsList("chrome\rvscode").Should().BeTrue();
    }

    [TestMethod]
    public void A_name_that_is_a_results_id_name_or_alias_is_a_clear_match()
    {
        var ripgrep = Hit(PackageSourceKind.BrewFormula, "ripgrep", others: "rg");
        var code = Hit(PackageSourceKind.BrewCask, "visual-studio-code", "Microsoft Visual Studio Code", "vscode");

        PackageMatcher.ClearMatch("ripgrep", [ripgrep, Hit(PackageSourceKind.BrewFormula, "ripgrep-all")]).Should().Be(ripgrep);
        PackageMatcher.ClearMatch("rg", [ripgrep]).Should().Be(ripgrep, "an alias is one of its names");
        PackageMatcher.ClearMatch("vscode", [code]).Should().Be(code);
        PackageMatcher.ClearMatch("Visual Studio Code", [code]).Should().Be(code, "spaces and hyphens compare alike");
        PackageMatcher.ClearMatch("Microsoft Visual Studio Code", [code]).Should().Be(code, "its own name");
    }

    /// <summary>A match the search ranks first but the name doesn't say exactly is doubtful, and so is a name two
    /// results share: neither is picked for the person.</summary>
    [TestMethod]
    public void A_doubtful_match_is_not_preselected()
    {
        var chrome = Hit(PackageSourceKind.BrewCask, "google-chrome", "Google Chrome");
        var docker = Hit(PackageSourceKind.BrewFormula, "docker");
        var desktop = Hit(PackageSourceKind.BrewCask, "docker-desktop", "Docker Desktop", "docker");

        PackageMatcher.ClearMatch("chrome", [chrome, Hit(PackageSourceKind.BrewFormula, "chrome-cli")]).Should().BeNull("chrome is only part of google-chrome");
        PackageMatcher.ClearMatch("docker", [docker, desktop]).Should().BeNull("a formula and a cask both answer to docker");
        PackageMatcher.ClearMatch("rip", [Hit(PackageSourceKind.BrewFormula, "ripgrep")]).Should().BeNull();

        var match = PackageMatcher.Classify("chrome", [Hit(PackageSourceKind.BrewFormula, "chrome-cli"), chrome]);
        match.Clear.Should().BeNull();
        match.Candidates.Should().HaveCount(2, "what was found is still offered to choose from");
    }

    private static PackageHit Winget(string id, string name, string source = "winget") => new(new PackageRef(PackageSourceKind.Winget, id) { Channel = source }, name);

    /// <summary>"vlc" as winget search answered it on a clean Windows machine: the Store's VLC first, VideoLAN's second.
    /// The Store's can't be added (RepoActions.WingetRefusal), so it neither ranks first nor stops VideoLAN.VLC being
    /// clear; it, and one from a company's own source, stay in the choices after everything that can be added.</summary>
    [TestMethod]
    public void A_store_match_never_ranks_above_one_that_can_be_added_or_stops_it_being_clear()
    {
        var store = Winget("XPDM1ZW6815MQM", "VLC", "msstore");
        var vlc = Winget("VideoLAN.VLC", "VLC media player");
        var skin = Winget("Someone.VLCSkins", "VLC skins");
        var company = Winget("Contoso.VLC", "VLC", "contoso");

        var match = PackageMatcher.Classify("vlc", [store, company, skin, vlc]);

        match.Clear.Should().Be(vlc);
        match.Candidates.Should().Equal([vlc, skin, store, company], "what can be added first, exact matches first within each");
        match.Note.Should().BeNull();
        PackageMatcher.ClearMatch("vlc", [store, vlc, Winget("VideoLAN.VLC.Nightly", "VLC")]).Should().BeNull("two that can be added still need a choice");
    }

    /// <summary>A name only the Store has stays its Store match, so the list says it's refused and why, rather than "not
    /// found" or a choice among packages that can't be added.</summary>
    [TestMethod]
    public void A_name_only_the_store_has_is_matched_so_it_can_say_why_it_cant_be_added()
    {
        var store = Winget("9NKSQGP7F2NH", "WhatsApp", "msstore");
        var tray = Winget("Someone.WhatsAppTray", "WhatsApp tray");
        var match = PackageMatcher.Classify("whatsapp", [store, tray]);

        match.Clear.Should().Be(store);
        match.Candidates.Should().Equal([tray, store], "one that can be added still comes first");
        RepoActions.WingetRefusal(store.Ref).Should().StartWith("9NKSQGP7F2NH comes from the Microsoft Store");
        PackageMatcher.ClearMatch("whatsapp", [store, Winget("9WZDNCRDFWBS", "WhatsApp", "msstore")]).Should().BeNull("two in the Store need a choice too");
    }

    /// <summary>As Homebrew's index and mise's registry have them: <c>task</c> is Taskwarrior in Homebrew and
    /// go-task in mise, and <c>air</c> is Posit's R formatter in Homebrew and a Go live-reloader in mise.</summary>
    [TestMethod]
    public void A_name_homebrew_and_mise_share_needs_a_choice_unless_something_shows_its_the_same_project()
    {
        var task = Formula("task", "https://taskwarrior.org/", "https://github.com/GothenburgBitFactory/taskwarrior/releases/download/v3.4.2/task-3.4.2.tar.gz");
        var air = Formula("air", "https://posit-dev.github.io/air/", "https://github.com/posit-dev/air/archive/refs/tags/0.7.1.tar.gz");
        PackageMatcher.ClearMatch("task", [task, Mise("task", "aqua:go-task/task")]).Should().BeNull("Taskwarrior isn't go-task");
        PackageMatcher.ClearMatch("air", [air, Mise("air", "aqua:air-verse/air")]).Should().BeNull("posit-dev/air isn't air-verse/air");

        var ripgrep = Formula("ripgrep", "https://github.com/BurntSushi/ripgrep");
        var jq = Formula("jq", "https://jqlang.org/", "https://github.com/jqlang/jq/releases/download/jq-1.8.1/jq-1.8.1.tar.gz");
        var node = Formula("node", "https://nodejs.org/", "https://nodejs.org/dist/v25.2.1/node-v25.2.1.tar.xz");
        PackageMatcher.ClearMatch("ripgrep", [ripgrep, Mise("ripgrep", "aqua:BurntSushi/ripgrep", "cargo:ripgrep")]).Should().Be(ripgrep, "the homepage is the repository mise installs from");
        PackageMatcher.ClearMatch("jq", [jq, Mise("jq", "aqua:jqlang/jq")]).Should().Be(jq, "the source download is");
        PackageMatcher.ClearMatch("node", [node, Mise("node", "core:node")]).Should().Be(node, "mise's own node is Node.js");
        PackageMatcher.ClearMatch("fd", [Formula("fd", "https://github.com/sharkdp/fd"), Mise("fd", "asdf:asdf-community/asdf-fd")])
            .Should().BeNull("an asdf plugin's repository is the plugin's, not fd's");
    }

    [TestMethod]
    public void A_name_that_needs_a_choice_offers_both_and_says_why()
    {
        var task = Formula("task", "https://taskwarrior.org/");
        var goTask = Mise("task", "aqua:go-task/task");

        var match = PackageMatcher.Classify("task", [task, Hit(PackageSourceKind.BrewFormula, "taskell"), goTask]);

        match.Clear.Should().BeNull();
        match.Candidates.Should().StartWith([task, goTask]);
        match.Note.Should().Be("Homebrew formula task and mise's task may be different projects: nothing shows they're the same.");
    }

    [TestMethod]
    public void Mise_alone_is_clear_unless_two_of_its_tools_answer_to_the_name()
    {
        var mise = Mise("usage", "aqua:jdx/usage");

        PackageMatcher.ClearMatch("usage", [mise]).Should().Be(mise);
        PackageMatcher.ClearMatch("usage", [mise, Hit(PackageSourceKind.Mise, "jdx-usage", "usage")]).Should().BeNull("two of mise's tools answer to it");
    }

    /// <summary>WinGet's search gives no homepage, but its ids start with the publisher, which is often the
    /// repository's owner.</summary>
    [TestMethod]
    public void On_windows_a_winget_publisher_that_owns_mises_repository_is_the_same_project()
    {
        var bat = Hit(PackageSourceKind.Winget, "sharkdp.bat", "bat");
        var task = Hit(PackageSourceKind.Winget, "Task.Task", "Task");

        PackageMatcher.ClearMatch("bat", [bat, Mise("bat", "aqua:sharkdp/bat")]).Should().Be(bat);
        PackageMatcher.ClearMatch("task", [task, Mise("task", "aqua:go-task/task")]).Should().BeNull("Task isn't go-task's owner");
        PackageMatcher.ClearMatch("task", [task]).Should().Be(task, "with nothing else of the name, it's clear");
    }

    [TestMethod]
    public void Repositories_are_read_from_homepages_downloads_and_mises_backends()
    {
        PackageMatcher.Repositories(Formula("x", "https://jqlang.github.io/jq/", "https://github.com/jqlang/jq.git")).Should().Equal("github.com/jqlang/jq");
        PackageMatcher.Repositories(Formula("x", "https://gitlab.com/Owner/Tool/-/releases", "https://example.org/x.tar.gz")).Should().Equal("gitlab.com/owner/tool");
        PackageMatcher.Repositories(Formula("x", "https://github.com/sharkdp", "https://sharkdp.github.io/")).Should().BeEmpty("neither names a repository");
        PackageMatcher.Repositories(Mise("x", "ubi:owner/one[exe=one]", "github:owner/two@1.2", "gitlab:group/three", "go:github.com/owner/four/cmd/four",
            "aqua:kubernetes/kubernetes/kubectl", "asdf:owner/asdf-x", "vfox:version-fox/vfox-x", "npm:x", "core:x"))
            .Should().Equal("github.com/owner/one", "github.com/owner/two", "gitlab.com/group/three", "github.com/owner/four", "github.com/kubernetes/kubernetes");
    }

    [TestMethod]
    public void A_winget_id_matches_by_what_follows_its_publisher()
    {
        var chrome = Hit(PackageSourceKind.Winget, "Google.Chrome", "Google Chrome");
        var beta = Hit(PackageSourceKind.Winget, "Google.Chrome.Beta", "Google Chrome Beta");

        PackageMatcher.ClearMatch("chrome", [chrome, beta]).Should().Be(chrome);
        PackageMatcher.ClearMatch("google", [chrome]).Should().BeNull("the publisher alone isn't the package");
    }

    [TestMethod]
    public void Exact_matches_come_first_among_the_candidates()
    {
        var all = PackageMatcher.Classify("jq", [Hit(PackageSourceKind.BrewFormula, "jq-lsp"), Hit(PackageSourceKind.BrewFormula, "gojq"), Hit(PackageSourceKind.Mise, "jq")]);

        all.Candidates.Select(c => c.Id).Should().Equal("jq", "jq-lsp", "gojq");
        all.Clear!.Id.Should().Be("jq");
    }

    /// <summary>The searches are held until as many as may run at once have started: no more start, and once let go
    /// every name is answered.</summary>
    [TestMethod]
    public async Task Every_name_is_searched_in_every_source_but_only_a_few_at_once()
    {
        var brew = new ByName("Homebrew", q => [Hit(PackageSourceKind.BrewFormula, q)], held: true);
        var mise = new ByName("mise", _ => []);
        var search = new PackageSearch([brew, mise], []);
        string[] names = ["jq", "fd", "bat", "fzf", "eza", "zoxide", "ripgrep"];

        var found = new List<(int, PackageMatch)>();
        var matching = Task.Run(async () =>
        {
            await foreach (var match in PackageMatcher.MatchAllAsync(search, names))
            {
                found.Add(match);
            }
        });
        await brew.WhenStarted(PackageMatcher.Parallel).WaitAsync(TimeSpan.FromSeconds(10));
        brew.Started.Should().Be(PackageMatcher.Parallel, "the rest wait for a turn");
        brew.Gate.SetResult();
        await matching;

        found.Select(f => f.Item1).Should().BeEquivalentTo(Enumerable.Range(0, names.Length));
        found.Should().OnlyContain(f => f.Item2.Clear!.Id == names[f.Item1]);
        brew.Queries.Should().BeEquivalentTo(names);
        mise.Queries.Should().BeEquivalentTo(names);
        brew.MostAtOnce.Should().Be(PackageMatcher.Parallel);
    }

    [TestMethod]
    public async Task Cancelling_stops_the_names_still_waiting()
    {
        var brew = new ByName("Homebrew", q => [Hit(PackageSourceKind.BrewFormula, q)], held: true);
        var search = new PackageSearch([brew], []);
        using var cancel = new CancellationTokenSource();

        var matching = Task.Run(async () =>
        {
            await foreach (var _ in PackageMatcher.MatchAllAsync(search, ["jq", "fd", "bat", "fzf", "eza"], cancel.Token))
            {
            }
        });
        await brew.WhenStarted(PackageMatcher.Parallel).WaitAsync(TimeSpan.FromSeconds(10));
        await cancel.CancelAsync();

        await matching.Invoking(m => m).Should().ThrowAsync<OperationCanceledException>();
        brew.Started.Should().Be(PackageMatcher.Parallel, "the rest never started");
    }

    [TestMethod]
    public async Task A_source_that_failed_is_noted_and_nothing_is_preselected_and_a_short_name_isnt_searched()
    {
        var search = new PackageSearch([new ByName("Homebrew", q => [Hit(PackageSourceKind.BrewFormula, q)]), new Answers(new SourceResult("mise", SearchOutcome.Failed, []))], []);

        var match = await PackageMatcher.MatchAsync(search, "zoxide");
        var short_ = await PackageMatcher.MatchAsync(search, "r");

        match.Clear.Should().BeNull("mise may have had a zoxide too, and a different one");
        match.Candidates.Select(c => c.Id).Should().Equal("zoxide");
        match.Note.Should().Be("mise failed, so this may not be all and nothing was chosen.");
        short_.Note.Should().Be("Too short to search: at least 2 letters.");

        var unavailable = new PackageSearch([new ByName("Homebrew", q => [Hit(PackageSourceKind.BrewFormula, q)]), new Answers(SourceResult.Unavailable("WinGet", "Not on a Mac."))], []);
        (await PackageMatcher.MatchAsync(unavailable, "zoxide")).Clear!.Id.Should().Be("zoxide", "a source that isn't on this machine can't have had a match");
    }

    [TestMethod]
    public async Task With_this_OSs_package_manager_missing_a_clear_match_is_still_chosen_but_finding_nothing_proves_nothing()
    {
        const string missing = "winget isn't installed here (App Installer, from the Microsoft Store).";
        var search = new PackageSearch([new Answers(SourceResult.Unavailable("WinGet", missing)), new ByName("mise", q => q == "zoxide" ? [Mise("zoxide")] : [])], []);

        var found = await PackageMatcher.MatchAsync(search, "zoxide");
        var none = await PackageMatcher.MatchAsync(search, "tmux");

        found.Clear!.Id.Should().Be("zoxide", "mise answered, and its one exact match is still clear");
        found.Complete.Should().BeFalse();
        found.Note.Should().Be(missing, "the source says why, in its own words");
        none.Candidates.Should().BeEmpty();
        none.Complete.Should().BeFalse("WinGet wasn't asked, so it may have one");
        none.Note.Should().Be(missing);
    }

    [TestMethod]
    public async Task With_only_mise_missing_finding_nothing_is_still_complete()
    {
        var search = new PackageSearch([new ByName("Homebrew", _ => []), new Answers(SourceResult.Unavailable("mise", "mise isn't installed here."))], []);

        var match = await PackageMatcher.MatchAsync(search, "tmux");

        match.Candidates.Should().BeEmpty();
        match.Complete.Should().BeTrue("many machines have no mise, and that says nothing about Homebrew's packages");
        match.Note.Should().BeNull();
    }

    private static PackageHit App(string name, long id) => new(new PackageRef(PackageSourceKind.MasApp, name) { AppStoreId = id }, name);

    [TestMethod]
    public async Task With_mas_missing_finding_nothing_is_still_complete_and_says_nothing_of_it()
    {
        var search = new PackageSearch([new ByName("Homebrew", _ => []), new Answers(SourceResult.Unavailable(MasSearchSource.SourceName, "mas isn't installed here.")),
            new ByName("mise", _ => [])], []);

        var match = await PackageMatcher.MatchAsync(search, "tmux");

        match.Complete.Should().BeTrue("many Macs have no mas, and that says nothing about Homebrew's packages");
        match.Note.Should().BeNull();
    }

    [TestMethod]
    public void A_cask_is_chosen_over_an_app_store_app_of_the_same_name_and_an_app_alone_is_clear()
    {
        var cask = Hit(PackageSourceKind.BrewCask, "slack", "Slack");
        var app = App("Slack", 803453959);

        PackageMatcher.ClearMatch("slack", [cask, app]).Should().BeSameAs(cask, "Homebrew's comes first, and the app stays offered");
        PackageMatcher.Classify("slack", [cask, app]).Candidates.Should().Equal(cask, app);
        PackageMatcher.ClearMatch("xcode", [App("Xcode", 497799835)])!.Id.Should().Be("Xcode");
        PackageMatcher.ClearMatch("slack", [Mise("slack"), app]).Should().BeNull("a mise tool and an app of one name may be different software");
    }

    [TestMethod]
    public async Task The_app_store_failing_keeps_a_clear_homebrew_match_but_not_one_it_might_have_rivalled()
    {
        var failed = new Answers(new SourceResult(MasSearchSource.SourceName, SearchOutcome.TimedOut, []));
        var search = new PackageSearch([new ByName("Homebrew", q => q == "jq" ? [Hit(PackageSourceKind.BrewFormula, "jq")] : []), failed,
            new ByName("mise", q => q == "zoxide" ? [Mise("zoxide")] : [])], []);

        var formula = await PackageMatcher.MatchAsync(search, "jq");
        var tool = await PackageMatcher.MatchAsync(search, "zoxide");

        (formula.Clear?.Id, formula.Complete, formula.Note).Should().Be(("jq", true, "App Store timed out, so its apps aren't among these."));
        (tool.Clear, tool.Complete).Should().Be(((PackageHit?)null, false), "the App Store may have had a zoxide app");
    }

    [TestMethod]
    public async Task The_app_store_failing_keeps_a_clear_cask_too_but_nothing_is_clear_when_another_source_failed_with_it()
    {
        var brew = new ByName("Homebrew", q => q switch
        {
            "slack" => [Hit(PackageSourceKind.BrewCask, "slack", "Slack")],
            "jq" => [Hit(PackageSourceKind.BrewFormula, "jq")],
            _ => [],
        });
        var store = new Answers(new SourceResult(MasSearchSource.SourceName, SearchOutcome.TimedOut, []));
        var mise = new Answers(new SourceResult("mise", SearchOutcome.Failed, []));

        var cask = await PackageMatcher.MatchAsync(new PackageSearch([brew, store], []), "slack");
        var both = await PackageMatcher.MatchAsync(new PackageSearch([brew, store, mise], []), "jq");

        (cask.Clear?.Id, cask.Clear?.Ref.Kind, cask.Complete).Should().Be(("slack", (PackageSourceKind?)PackageSourceKind.BrewCask, true));
        (both.Clear, both.Complete).Should().Be(((PackageHit?)null, false), "mise may have had a different jq");
        both.Note.Should().Be("App Store timed out, mise failed, so this may not be all and nothing was chosen.");
    }

    [TestMethod]
    public async Task A_name_too_short_to_search_is_never_complete()
    {
        var brew = new ByName("Homebrew", _ => []);
        var search = new PackageSearch([brew], []);

        var match = await PackageMatcher.MatchAsync(search, "r");

        match.Complete.Should().BeFalse("nothing was searched, so nothing found proves nothing");
        match.Note.Should().Be("Too short to search: at least 2 letters.");
        brew.Queries.Should().BeEmpty();
    }

    private sealed class Answers(SourceResult answer) : IPackageSource
    {
        public string Name => answer.Source;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) => Task.FromResult(answer);
    }
}
