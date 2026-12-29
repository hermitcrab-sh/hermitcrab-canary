using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsTests
{
    private const string Spec = "/repo/hermitcrab.yaml";

    private static RepoActions Build(FakeTransport transport, params CatalogItem[] items)
    {
        transport.Target = transport.Target with { HomeDirectory = "/Users/t" };
        return new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []));
    }

    private static FakeTransport Git(string status = " M a\n", string? remote = null)
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "status"], Results.Ok(status));
        transport.Expect("git", ["-C", "/repo", "remote", "get-url"], remote is null ? Results.Fail("no such remote") : Results.Ok(remote + "\n"));
        return transport
            .Expect("git", ["-C", "/repo", "remote", "add"], Results.Ok())
            .Expect("git", ["-C", "/repo", "add"], Results.Ok())
            .Expect("git", ["-C", "/repo", "commit"], Results.Ok())
            .Expect("git", ["-C", "/repo", "push"], Results.Ok());
    }

    private static IEnumerable<IReadOnlyList<string>> Calls(FakeTransport t, string verb) =>
        t.Calls.Where(c => c.Arguments.Count > 2 && c.Arguments[2] == verb).Select(c => c.Arguments);

    [TestMethod]
    public async Task Dotfiles_found_leave_out_what_chezmoi_already_manages()
    {
        var transport = new FakeTransport().WithFile("/Users/t/.zshrc", "x").WithFile("/Users/t/.gitconfig", "x");
        var managed = new CatalogItem(new SpecItem(".zshrc", ItemKind.Dotfile), new NativeEntry(".zshrc")) { InSpec = true };

        var found = await Build(transport, managed).FindDotfilesAsync();

        found.Should().Equal(".gitconfig");
    }

    [TestMethod]
    public async Task Adding_dotfiles_runs_chezmoi_add_with_full_paths_after_a_separator()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("add"), Results.Ok());

        var result = await Build(transport).AddDotfilesAsync([".zshrc", ".config/ghostty/config"]);

        result.Summary.Should().Be("Added 2 dotfile(s) to the spec repo.");
        transport.Calls.Single().Arguments.Should().Equal("--source", "/repo", "--no-tty", "add", "--", "/Users/t/.zshrc", "/Users/t/.config/ghostty/config");
    }

    [TestMethod]
    public async Task Adding_nothing_says_so_and_runs_nothing()
    {
        var transport = new FakeTransport();

        (await Build(transport).AddDotfilesAsync([])).Problem.Should().Be("Tick the files to add first.");

        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task State_reports_changes_and_the_remote()
    {
        var state = await Build(Git(" M a\n?? b\n", "git@x:y.git")).StateAsync();

        state.Should().Be(new RepoState(true, 2, "git@x:y.git"));
    }

    /// <summary>Every check rewrites the fleet file, so counting it asked for a commit straight after one.</summary>
    [TestMethod]
    public async Task The_fleet_file_doesnt_count_as_a_change()
    {
        var state = await Build(Git(" M fleet/mac.yaml\n?? fleet/\n M \"fleet/my mac.yaml\"\n M dot_zshrc\n", "git@x:y.git")).StateAsync();

        state.Changed.Should().Be(1);
    }

    private const string Octo = """{"login":"octo","id":42,"name":"Octo Cat","email":null}""";

    [TestMethod]
    public async Task The_github_account_is_who_gh_is_signed_in_as()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "gh", Results.Ok(Octo + "\n"));

        var account = await Build(transport).GitHubAccountAsync();

        account.Should().Be(new GitHubAccount(true, "octo") { Gh = "gh", Id = 42, Name = "Octo Cat" });
        account.NoreplyEmail.Should().Be("42+octo@users.noreply.github.com", "a private email gets GitHub's noreply address");
        transport.Calls.Single().Arguments.Should().Equal("api", "user");
        transport.Calls.Single().Environment!["GH_PROMPT_DISABLED"].Should().Be("1");
    }

    [TestMethod]
    public async Task Gh_installed_but_signed_out_has_no_login()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "gh", Results.Fail("not logged in"));

        (await Build(transport).GitHubAccountAsync()).Should().Be(new GitHubAccount(true, null) { Gh = "gh" });
    }

    [TestMethod]
    public async Task Without_gh_it_says_it_isnt_installed()
    {
        var transport = new FakeTransport().Expect(c => c.Executable.EndsWith("gh", StringComparison.Ordinal), Results.NotStarted());

        (await Build(transport).GitHubAccountAsync()).Should().Be(new GitHubAccount(false, null));
    }

    [TestMethod]
    public async Task Creating_on_github_is_private_from_the_spec_repo_and_never_prompts()
    {
        var transport = new FakeTransport()
            .Expect("gh", ["api"], Results.Ok(Octo))
            .Expect(c => c.Executable == "gh", Results.Ok());

        var result = await Build(transport).CreateGitHubRepoAsync(" dotfiles ");

        result.Ok.Should().BeTrue();
        var call = transport.Calls.Single(c => c.Arguments[0] == "repo");
        call.Arguments.Should().Equal("repo", "create", "dotfiles", "--private", "--source", "/repo", "--remote", "origin", "--push");
        call.Environment!["GH_PROMPT_DISABLED"].Should().Be("1");
        call.Environment!["GIT_CONFIG_VALUE_1"].Should().Be("!gh auth git-credential", "gh's own push uses its sign-in without setup-git");
    }

    [TestMethod]
    public async Task A_push_to_github_over_https_uses_ghs_sign_in_through_the_environment_only()
    {
        var transport = Git(remote: "https://github.com/octo/dotfiles.git").Expect("gh", ["api"], Results.Ok(Octo));

        (await Build(transport).PushAsync(null)).Ok.Should().BeTrue();

        var push = transport.Calls.Single(c => c.Arguments.Contains("push"));
        push.Environment.Should().Contain(new Dictionary<string, string>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_CONFIG_COUNT"] = "2",
            ["GIT_CONFIG_KEY_0"] = GitHub.HelperKey,
            ["GIT_CONFIG_VALUE_0"] = "",
            ["GIT_CONFIG_KEY_1"] = GitHub.HelperKey,
            ["GIT_CONFIG_VALUE_1"] = "!gh auth git-credential",
        });
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("--global"), "nothing writes ~/.gitconfig");
    }

    [TestMethod]
    public async Task A_push_without_a_github_sign_in_keeps_gits_own_helper()
    {
        var transport = Git(remote: "https://github.com/octo/dotfiles.git").Expect("gh", ["api"], Results.Fail("not logged in"));

        await Build(transport).PushAsync(null);

        transport.Calls.Single(c => c.Arguments.Contains("push")).Environment.Should().NotContainKey("GIT_CONFIG_COUNT");
    }

    private static FakeTransport Identity(string? name, string? email) => new FakeTransport()
        .Expect("git", ["-C", "/repo", "config", "--get", "user.name"], name is null ? Results.Fail("", 1) : Results.Ok(name + "\n"))
        .Expect("git", ["-C", "/repo", "config", "--get", "user.email"], email is null ? Results.Fail("", 1) : Results.Ok(email + "\n"))
        .Expect("git", ["-C", "/repo", "config", "--local"], Results.Ok());

    [TestMethod]
    public async Task The_identity_is_what_git_reads_from_any_config()
    {
        (await Build(Identity("Ann", null)).IdentityAsync()).Should().Be(new GitIdentity("Ann", null));
        (await Build(Identity("Ann", "a@b.c")).IdentityAsync()).IsComplete.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_missing_identity_is_saved_in_the_repos_own_config()
    {
        var transport = Identity(null, null);

        var result = await Build(transport).SetIdentityAsync(" Ann Lee ", " 1+ann@users.noreply.github.com ");

        result.Summary.Should().Be("Saved your name and email in this repo's git settings.");
        transport.Calls.Where(c => c.Arguments.Contains("--local")).Select(c => c.Arguments).Should().BeEquivalentTo(new[]
        {
            new[] { "-C", "/repo", "config", "--local", "user.name", "Ann Lee" },
            new[] { "-C", "/repo", "config", "--local", "user.email", "1+ann@users.noreply.github.com" },
        }, o => o.WithStrictOrdering());
    }

    [TestMethod]
    public async Task An_identity_git_already_has_is_never_replaced()
    {
        var transport = Identity("Ann", null);

        (await Build(transport).SetIdentityAsync("Someone Else", "ann@example.com")).Ok.Should().BeTrue();

        transport.Calls.Where(c => c.Arguments.Contains("--local")).Select(c => c.Arguments[^2]).Should().Equal("user.email");
    }

    [TestMethod]
    [DataRow("", "a@b.c", "Type your name first.")]
    [DataRow("--global", "a@b.c", "can't be a name for git")]
    [DataRow("Ann\nEvil", "a@b.c", "can't be a name for git")]
    [DataRow("Ann", "", "Type your email first.")]
    [DataRow("Ann", "not an email", "isn't an email address")]
    [DataRow("Ann", "-x@y", "isn't an email address")]
    public async Task A_name_or_email_git_cant_take_is_refused_and_nothing_is_set(string name, string email, string problem)
    {
        var transport = Identity(null, null);

        (await Build(transport).SetIdentityAsync(name, email)).Problem.Should().Contain(problem);

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("--local"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("--public")]
    [DataRow("owner/dotfiles")]
    [DataRow("my dotfiles")]
    public async Task A_bad_repo_name_is_refused_without_running_gh(string name)
    {
        var transport = new FakeTransport();

        var result = await Build(transport).CreateGitHubRepoAsync(name);

        result.Ok.Should().BeFalse();
        transport.Calls.Should().BeEmpty();
    }

    private static (RepoActions Actions, FakeTransport Transport) ForSetting(TargetOs os)
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");
        transport.Target = transport.Target with { Os = os };   // before Build: the workspace keeps what it's given
        return (Build(transport), transport);
    }

    [TestMethod]
    public async Task A_set_command_on_a_mac_is_a_sh_script_limited_to_macos()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);

        var result = await actions.AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x y");

        result.Summary.Should().Contain("chezmoi script");
        transport.Files[Spec].Should().Contain("os: macos").And.Contain("apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"");
        transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should()
            .StartWith("{{ if eq .chezmoi.os \"darwin\" -}}\n#!/bin/sh\nset -e\ndefaults write x y\n{{ end -}}");
    }

    [TestMethod]
    public async Task A_set_command_on_windows_is_a_powershell_script_that_prefers_pwsh()
    {
        var (actions, transport) = ForSetting(TargetOs.Windows);

        await actions.AddItemAsync(ItemKind.Setting, "theme", null, "1 -eq 1", "Set-ItemProperty a b 1");

        // A Windows target joins paths with a backslash.
        transport.Files.Single(f => f.Key.EndsWith("hermitcrab.yaml", StringComparison.Ordinal) && f.Value != "items: []\n").Value.Should()
            .Contain("os: windows").And.Contain("apply: \".chezmoiscripts/run_onchange_theme.ps1.tmpl\"");
        transport.Files.Single(f => f.Key.EndsWith("run_onchange_theme.ps1.tmpl", StringComparison.Ordinal)).Value.Should()
            .StartWith("{{ if eq .chezmoi.os \"windows\" -}}").And.Contain("& pwsh -NoProfile -File $PSCommandPath").And.Contain("Set-ItemProperty a b 1");
    }

    [TestMethod]
    public void Template_braces_in_a_command_stay_literal()
    {
        RepoActions.SetScript("echo {{x}}", TargetOs.Linux).Should().Contain("echo {{ \"{{\" }}x}}");
    }

    /// <summary>A setting's script is LF, whatever line endings its template or a pasted command came with: a Mac or
    /// Linux can't run <c>#!/bin/sh</c> and a carriage return.</summary>
    [TestMethod]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public void A_setting_script_is_lf_even_from_a_crlf_command(TargetOs os)
    {
        var script = RepoActions.SetScript("defaults write a b 1\r\nkillall Dock", os);

        script.Should().NotContain("\r").And.Contain("defaults write a b 1\nkillall Dock\n");
    }

    [TestMethod]
    public async Task An_id_with_odd_characters_still_makes_a_safe_script_name()
    {
        var (actions, transport) = ForSetting(TargetOs.Linux);

        var result = await actions.AddItemAsync(ItemKind.Setting, "caps.lock+v2", null, "true", "true");

        result.Ok.Should().BeTrue();
        transport.Files.Keys.Should().Contain("/repo/.chezmoiscripts/run_onchange_caps-lock-v2.sh.tmpl");
    }

    [TestMethod]
    public async Task A_script_already_there_is_never_overwritten_and_the_spec_is_left_alone()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);
        transport.WithFile("/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl", "mine");

        var result = await actions.AddItemAsync(ItemKind.Setting, "dock", null, "true", "x");

        result.Ok.Should().BeFalse();
        transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should().Be("mine");
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task Without_a_set_command_no_script_is_written()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);

        await actions.AddItemAsync(ItemKind.Setting, "dock", null, "true");

        transport.Files[Spec].Should().Contain("os: macos").And.NotContain("apply:");
        transport.Files.Keys.Should().NotContain(k => k.Contains("chezmoiscripts"));
    }

    [TestMethod]
    public async Task A_manual_step_isnt_limited_to_an_os_and_ignores_a_set_command()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);

        await actions.AddItemAsync(ItemKind.Manual, "signin", null, null, "x");

        transport.Files[Spec].Should().NotContain("os:").And.NotContain("apply:");
    }

    [TestMethod]
    public async Task A_folder_is_written_as_the_loader_reads_it_with_its_path_as_typed()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);

        var result = await actions.AddFolderAsync("documents", @" C:\Data\John's Documents ", "documents-folder", "On the data drive");

        result.Summary.Should().Be(@"Added documents-folder to hermitcrab.yaml. On Windows, f moves Documents to C:\Data\John's Documents.");
        transport.Files[Spec].Should().Contain(@"path: 'C:\Data\John''s Documents'", "single quotes keep the backslashes readable");
        var item = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();
        (item.Id, item.Kind, item.Folder, item.Path, item.Note).Should().Be(("documents-folder", ItemKind.Folder, "documents", @"C:\Data\John's Documents", "On the data drive"));
        item.Os.Should().Equal(TargetOs.Windows);
    }

    [TestMethod]
    public async Task Dropbox_says_only_dropbox_moves_it()
    {
        var (actions, _) = ForSetting(TargetOs.Windows);

        var result = await actions.AddFolderAsync("dropbox", @"D:\Dropbox", "dropbox");

        result.Summary.Should().Be("Added dropbox to hermitcrab.yaml. Only Dropbox moves its folder: on Windows, f says how.");
    }

    [TestMethod]
    [DataRow("documents", "", "documents", @"Give it a path, such as C:\Data\Documents.")]
    [DataRow("documents", @"C:\Data\Documents", " ", "Give it an id first.")]
    [DataRow("documents", @"Data\Documents", "documents", @"`path` must be a whole Windows path")]
    [DataRow("documents", "C:\\Data\\Doc\tuments", "documents", @"`path` must be a whole Windows path")]
    [DataRow("dropbox", @"C:\Data\DropboxBackup", "dropbox", @"end the path in Dropbox, such as C:\Data\DropboxBackup\Dropbox.")]
    [DataRow("dropbox", @"C:\Data\", "dropbox", @"end the path in Dropbox, such as C:\Data\Dropbox.")]
    [DataRow("library", @"C:\Data\Library", "library", "library isn't a folder HermitCrab knows; it knows desktop, documents, downloads, music, pictures, videos, dropbox.")]
    public async Task A_folder_that_cant_be_one_is_refused_and_nothing_is_written(string folder, string path, string id, string problem)
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);

        var result = await actions.AddFolderAsync(folder, path, id);

        result.Problem.Should().Contain(problem);
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_folder_the_spec_already_puts_somewhere_is_refused_with_the_loaders_reason()
    {
        var (actions, transport) = ForSetting(TargetOs.MacOS);
        const string Existing = "items:\n  - id: docs\n    kind: folder\n    folder: documents\n    path: 'C:\\Data\\Documents'\n";
        transport.WithFile(Spec, Existing);

        var result = await actions.AddFolderAsync("documents", @"E:\Documents", "documents-folder");

        result.Problem.Should().Be("Items `docs` and `documents-folder` both put Documents somewhere, on the same machines: give each its own `profiles`, or keep one.");
        transport.Files[Spec].Should().Be(Existing);
    }

    private static CatalogItem Listed(string id, PackageBackend backend) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = backend }, new NativeEntry(id));

    [TestMethod]
    public async Task Leaving_out_takes_just_those_lines_out_of_the_brewfile()
    {
        var transport = new FakeTransport().WithFile("/repo/Brewfile", "tap \"homebrew/bundle\"\nbrew \"git\" # keep\ncask \"ghostty\"\nbrew \"jq\"\n");

        var result = await Build(transport).LeaveOutAsync([Listed("ghostty", PackageBackend.Brew), Listed("jq", PackageBackend.Brew)]);

        result.Summary.Should().Be("Left 2 packages out of the repo. They stay installed on this machine.");
        transport.Files["/repo/Brewfile"].Should().Be("tap \"homebrew/bundle\"\nbrew \"git\" # keep\n");
    }

    [TestMethod]
    public async Task A_package_from_a_profiles_brewfile_is_left_out_of_that_file()
    {
        var transport = new FakeTransport()
            .WithFile("/repo/Brewfile", "brew \"jq\"\n")
            .WithFile("/repo/Brewfile.standard", "brew \"jq\"\ncask \"slack\"\n");
        var slack = new CatalogItem(new SpecItem("slack", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["standard"] },
            new NativeEntry("slack") { File = "Brewfile.standard", Profile = "standard" });

        var result = await Build(transport).LeaveOutAsync([slack]);

        result.Ok.Should().BeTrue();
        transport.Files["/repo/Brewfile.standard"].Should().Be("brew \"jq\"\n");
        transport.Files["/repo/Brewfile"].Should().Be("brew \"jq\"\n", "the shared Brewfile isn't touched");
    }

    [TestMethod]
    public async Task An_entry_that_runs_past_its_line_is_refused_and_nothing_is_written()
    {
        const string brewfile = "brew \"git\"\nbrew \"postgresql\",\n  restart_service: true\n";
        var transport = new FakeTransport().WithFile("/repo/Brewfile", brewfile);

        var result = await Build(transport).LeaveOutAsync([Listed("postgresql", PackageBackend.Brew)]);

        result.Problem.Should().Contain("by hand");
        transport.Files["/repo/Brewfile"].Should().Be(brewfile);
    }

    [TestMethod]
    public async Task Leaving_out_takes_the_whole_resource_out_of_the_winget_configuration()
    {
        var yaml = RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("Microsoft.PowerToys", "winget"), ("jqlang.jq", "winget")]);
        var transport = new FakeTransport().WithFile("/repo/configuration.dsc.yaml", yaml);
        transport.Target = transport.Target with { Os = TargetOs.Linux };

        var result = await Build(transport).LeaveOutAsync([Listed("Microsoft.PowerToys", PackageBackend.Winget)]);

        result.Ok.Should().BeTrue(result.Problem);
        var left = transport.Files.Single(f => f.Key.EndsWith("configuration.dsc.yaml", StringComparison.Ordinal)).Value;
        WingetConfigurationParser.Parse(left).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "jqlang.jq");
        left.Should().NotContain("PowerToys");
    }

    [TestMethod]
    public async Task A_package_the_spec_names_itself_is_refused()
    {
        var transport = new FakeTransport().WithFile("/repo/Brewfile", "brew \"git\"\n");
        var named = Listed("git", PackageBackend.Brew) with { InSpec = true };

        var result = await Build(transport).LeaveOutAsync([named]);

        result.Problem.Should().Contain("hermitcrab.yaml");
        transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task One_bad_file_means_neither_is_written()
    {
        var transport = new FakeTransport().WithFile("/repo/Brewfile", "brew \"git\"\n");

        var result = await Build(transport).LeaveOutAsync([Listed("git", PackageBackend.Brew), Listed("Git.Git", PackageBackend.Winget)]);

        result.Problem.Should().Contain("configuration.dsc.yaml");
        transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task A_folder_outside_git_is_reported_as_that()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "git", Results.Fail("not a git repository"));

        (await Build(transport).StateAsync()).IsRepo.Should().BeFalse();
    }

    [TestMethod]
    public async Task Commit_stages_everything_commits_and_never_pushes()
    {
        var transport = Git();

        var result = await Build(transport).CommitAsync("Update");

        result.Ok.Should().BeTrue();
        Calls(transport, "add").Single().Should().Equal("-C", "/repo", "add", "-A");
        Calls(transport, "commit").Single().Should().Equal("-C", "/repo", "commit", "-m", "Update");
        Calls(transport, "push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task With_nothing_changed_commit_doesnt_run()
    {
        var transport = Git(status: "");

        var result = await Build(transport).CommitAsync("Update");

        result.Summary.Should().StartWith("Nothing to commit");
        Calls(transport, "commit").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Push_without_a_remote_asks_for_one_and_pushes_nothing()
    {
        var transport = Git();

        (await Build(transport).PushAsync(" ")).Problem.Should().Be("Type a remote URL first.");

        Calls(transport, "push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task Push_adds_the_remote_it_was_given_and_cant_prompt()
    {
        var transport = Git();

        var result = await Build(transport).PushAsync(" git@x:y.git ");

        result.Ok.Should().BeTrue();
        Calls(transport, "remote").Last().Should().Equal("-C", "/repo", "remote", "add", "origin", "git@x:y.git");
        Calls(transport, "push").Single().Should().Equal("-C", "/repo", "push", "-u", "origin", "HEAD");
        transport.Calls.Last().Environment!["GIT_TERMINAL_PROMPT"].Should().Be("0", "a credential prompt could never be answered from here");
    }

    [TestMethod]
    public async Task Push_uses_the_remote_that_is_already_there()
    {
        var transport = Git(remote: "git@x:y.git");

        await Build(transport).PushAsync("git@other:z.git");

        Calls(transport, "remote").Should().NotContain(a => a.Contains("add"));
    }

    [TestMethod]
    public async Task A_remote_that_looks_like_a_flag_is_refused()
    {
        var transport = Git();

        (await Build(transport).PushAsync("--upload-pack=evil")).Ok.Should().BeFalse();

        Calls(transport, "remote").Should().NotContain(a => a.Contains("add"));
        Calls(transport, "push").Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_push_that_fails_says_why()
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "status"], Results.Ok(""))
            .Expect("git", ["-C", "/repo", "remote", "get-url"], Results.Ok("u\n"))
            .Expect("git", ["-C", "/repo", "push"], Results.Fail("fatal: Authentication failed\nmore"));

        (await Build(transport).PushAsync(null)).Problem.Should().Be("fatal: Authentication failed");
    }

    [TestMethod]
    public async Task A_new_item_replaces_the_empty_list_keeps_the_comments_and_parses()
    {
        var transport = new FakeTransport().WithFile(Spec, "# Keep me\nitems: []\n");

        var result = await Build(transport).AddItemAsync(ItemKind.Manual, " signin ", "Sign in", null);

        result.Summary.Should().Be("Added signin to hermitcrab.yaml.");
        transport.Files[Spec].Should().StartWith("# Keep me\nitems:\n  - id: \"signin\"\n    kind: manual\n    note: \"Sign in\"\n");
        var spec = SpecLoader.Parse(transport.Files[Spec]);
        spec.Diagnostics.Should().BeEmpty();
        spec.Spec!.Items.Single().Note.Should().Be("Sign in");
    }

    [TestMethod]
    public async Task A_second_item_goes_after_the_first()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");
        var actions = Build(transport);

        await actions.AddItemAsync(ItemKind.Manual, "a", null, null);
        await actions.AddItemAsync(ItemKind.Wish, "b", null, null);

        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Select(i => i.Id).Should().Equal("a", "b");
    }

    [TestMethod]
    public async Task Quotes_in_what_was_typed_stay_text()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");

        await Build(transport).AddItemAsync(ItemKind.Setting, "s", "a \"b\" \\ c: d", "test -f \"$HOME/x\"");

        var item = SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single();
        item.Note.Should().Be("a \"b\" \\ c: d");
        item.Check.Should().Be("test -f \"$HOME/x\"");
    }

    [TestMethod]
    public async Task A_setting_needs_a_check_and_an_item_needs_an_id()
    {
        var transport = new FakeTransport().WithFile(Spec, "items: []\n");
        var actions = Build(transport);

        (await actions.AddItemAsync(ItemKind.Setting, "s", null, " ")).Ok.Should().BeFalse();
        (await actions.AddItemAsync(ItemKind.Manual, " ", null, null)).Ok.Should().BeFalse();

        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task An_entry_that_would_break_the_spec_is_refused_and_nothing_is_written()
    {
        var existing = "items:\n  - id: a\n    kind: manual\n";
        var transport = new FakeTransport().WithFile(Spec, existing);

        var result = await Build(transport).AddItemAsync(ItemKind.Manual, "a", null, null);

        result.Ok.Should().BeFalse("the id is already taken");
        transport.Files[Spec].Should().Be(existing);
    }

    [TestMethod]
    public async Task With_no_spec_yet_one_is_created()
    {
        var transport = new FakeTransport();

        await Build(transport).AddItemAsync(ItemKind.Manual, "a", null, null);

        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Should().ContainSingle();
    }

    /// <summary>cubic on #13: Brewfile.Work and Brewfile.work are one file on a Mac, so leaving out from both writes it once.</summary>
    [TestMethod]
    public async Task Profile_files_differing_only_in_case_are_one_file_on_a_mac()
    {
        var transport = new FakeTransport().WithFile("/repo/Brewfile.Work", "brew \"jq\"\ncask \"slack\"\nbrew \"git\"\n");
        CatalogItem From(string id, string file) =>
            new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { File = file, Profile = file[9..] });

        var result = await Build(transport).LeaveOutAsync([From("jq", "Brewfile.Work"), From("slack", "Brewfile.work")]);

        result.Ok.Should().BeTrue(result.Problem);
        transport.Files["/repo/Brewfile.Work"].Should().Be("brew \"git\"\n");
    }

    private static FakeTransport MiseSource(string source, string text) => new FakeTransport()
        .Expect(c => c.Arguments.Contains("source-path"), Results.Ok(source + "\n"))
        .WithFile(source, text);

    [TestMethod]
    public async Task Leaving_out_a_mise_tool_edits_the_source_chezmoi_names()
    {
        const string config = "[tools]\nnode = \"22\"\ngo = \"1.25\"\n\n[tools.\"cargo:eza\"]\nversion = \"0.23\"\n\n[settings]\nexperimental = true\n";
        var transport = MiseSource("/repo/private_dot_config/mise/config.toml.tmpl", config);

        var result = await Build(transport).LeaveOutAsync([Listed("go", PackageBackend.Mise), Listed("cargo:eza", PackageBackend.Mise)]);

        result.Summary.Should().Be("Left 2 packages out of the repo. They stay installed on this machine. " +
            "chezmoi apply takes it out of ~/.config/mise/config.toml here too, so mise stops providing it.");
        transport.Files["/repo/private_dot_config/mise/config.toml.tmpl"].Should().Be("[tools]\nnode = \"22\"\n\n\n[settings]\nexperimental = true\n");
        transport.Calls.Single(c => c.Arguments.Contains("source-path")).Arguments.Should().EndWith("/Users/t/.config/mise/config.toml");
    }

    [TestMethod]
    public async Task A_mise_tool_the_source_doesnt_write_out_or_an_encrypted_config_is_refused()
    {
        const string template = "[tools]\n{{ range .tools }}{{ . }} = \"latest\"\n{{ end }}";
        var generated = MiseSource("/repo/dot_config/mise/config.toml.tmpl", template);

        var result = await Build(generated).LeaveOutAsync([Listed("node", PackageBackend.Mise)]);

        result.Problem.Should().Be("Couldn't find node written out in the source of mise's config; edit it by hand.");
        generated.Files["/repo/dot_config/mise/config.toml.tmpl"].Should().Be(template);

        var encrypted = MiseSource("/repo/dot_config/mise/encrypted_config.toml.age", "age…");
        (await Build(encrypted).LeaveOutAsync([Listed("node", PackageBackend.Mise)])).Problem.Should().StartWith("mise's config is encrypted");
    }

    [TestMethod]
    public async Task Adding_a_profile_edits_only_the_config_template_and_makes_no_brewfile()
    {
        var transport = new FakeTransport().WithFile("/repo/.chezmoi.toml.tmpl", Profiles.Template(["standard"]));

        var result = await Build(transport).AddProfileAsync(" work ");

        result.Summary.Should().Be("Added the work profile to .chezmoi.toml.tmpl. Save the repo to keep it; Brewfile.work is made when you add a package for it.");
        transport.Files["/repo/.chezmoi.toml.tmpl"].Should().Be(Profiles.Template(["standard", "work"]));
        transport.Files.Keys.Should().Equal("/repo/.chezmoi.toml.tmpl");
        transport.Calls.Should().BeEmpty("nothing is committed, and chezmoi isn't asked");
    }

    /// <summary>The first profile: writing a config template would have the next chezmoi init replace a config file
    /// written by hand, so it's refused, and nothing is written.</summary>
    [TestMethod]
    public async Task Adding_the_first_profile_to_a_repo_without_a_config_template_is_refused()
    {
        var transport = new FakeTransport();

        var result = await Build(transport).AddProfileAsync("work");

        result.Problem.Should().StartWith("The repo has no chezmoi config template asking which profile a machine is");
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Adding_a_profile_the_template_cant_take_changes_nothing()
    {
        const string template = "[data]\n    email = \"me@example.com\"\n";
        var transport = new FakeTransport().WithFile("/repo/.chezmoi.yaml.tmpl", template);

        var result = await Build(transport).AddProfileAsync("work");

        result.Problem.Should().Be(".chezmoi.yaml.tmpl doesn't ask which profile a machine is, so there's no list to add work to.");
        transport.Files["/repo/.chezmoi.yaml.tmpl"].Should().Be(template);
    }
}
