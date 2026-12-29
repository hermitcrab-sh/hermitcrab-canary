using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>Package scripts run first in a whole apply, and existing repos' are renamed to.</summary>
[TestClass]
public sealed class ScriptOrderTests
{
    private const string Source = "/repo";

    private static FakeTransport Repo(params (string Path, string Text)[] scripts)
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(string.Join('\n', scripts.Select(s => s.Path)) + "\n"));
        foreach (var (path, text) in scripts)
        {
            transport.WithFile($"{Source}/{path}", text);
        }

        return transport;
    }

    [TestMethod]
    public async Task An_old_package_script_is_renamed_to_run_before_the_files_and_settings()
    {
        var transport = Repo(
            (".chezmoiscripts/run_onchange_install-packages.sh.tmpl", RepoSetup.BrewScript),
            (".chezmoiscripts/run_onchange_install-packages.ps1.tmpl", RepoSetup.WingetScript),
            (".chezmoiscripts/run_onchange_caps-to-escape.sh", "#!/bin/sh\nhidutil property --set x\n"),
            (RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript));

        var renames = await ScriptOrder.FindAsync(transport, transport.Target, Source);

        renames.Should().Equal(
            new ScriptRename(".chezmoiscripts/run_onchange_install-packages.sh.tmpl", ".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"),
            new ScriptRename(".chezmoiscripts/run_onchange_install-packages.ps1.tmpl", ".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl"));
    }

    [TestMethod]
    public async Task A_package_script_already_before_is_left_and_so_is_one_that_also_runs_mise_install()
    {
        var transport = Repo(
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", RepoSetup.BrewScript),
            (".chezmoiscripts/run_onchange_tools.sh", "#!/bin/sh\nbrew bundle\nmise install\n"));

        (await ScriptOrder.FindAsync(transport, transport.Target, Source)).Should().BeEmpty();
    }

    [TestMethod]
    public void Before_takes_the_place_of_after_and_keeps_how_often_it_runs()
    {
        ScriptOrder.Before("run_once_after_brew.sh").Should().Be("run_once_before_brew.sh");
        ScriptOrder.Before("dir/run_brew.sh").Should().Be("dir/run_before_brew.sh");
        ScriptOrder.Before(".chezmoiscripts/run_onchange_before_x.sh").Should().BeNull();
        ScriptOrder.Before("dot_zshrc").Should().BeNull();
    }

    [TestMethod]
    public async Task Renaming_moves_the_text_and_never_overwrites()
    {
        var transport = Repo()
            .WithFile($"{Source}/.chezmoiscripts/run_onchange_install-packages.sh.tmpl", "old")
            .WithFile($"{Source}/.chezmoiscripts/run_onchange_a.sh", "a")
            .WithFile($"{Source}/.chezmoiscripts/run_onchange_before_a.sh", "taken");

        var result = await ScriptOrder.RenameAsync(transport, transport.Target, Source,
        [
            new(".chezmoiscripts/run_onchange_install-packages.sh.tmpl", ".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"),
            new(".chezmoiscripts/run_onchange_a.sh", ".chezmoiscripts/run_onchange_before_a.sh"),
        ]);

        transport.Files.Should().ContainKey($"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl").WhoseValue.Should().Be("old");
        transport.Files.Should().NotContainKey($"{Source}/.chezmoiscripts/run_onchange_install-packages.sh.tmpl");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_before_a.sh"].Should().Be("taken");
        transport.Files.Should().ContainKey($"{Source}/.chezmoiscripts/run_onchange_a.sh");
        result.Problem.Should().Contain("already there");
        result.Summary.Should().Contain("run_onchange_before_install-packages.sh.tmpl");
    }

    [TestMethod]
    public async Task A_new_repo_drafts_its_package_script_as_before()
    {
        var transport = new FakeTransport().WithChezmoiProfiles();

        await RepoSetup.WriteDraftAsync(transport, transport.Target, Source,
            new MachineScan("brew \"git\"\n", "properties:\n", [], 1));

        transport.Files.Keys.Should().Contain($"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl")
            .And.Contain($"{Source}/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl")
            .And.NotContain(k => k.Contains("run_onchange_install-packages", StringComparison.Ordinal));
    }

    /// <summary>A package script in the repo with CRLF line endings, as an editor on Windows saves it, is still found and
    /// still renamed with its text as it was.</summary>
    [TestMethod]
    public async Task A_crlf_package_script_is_still_found_and_renamed_as_it_is()
    {
        var crlf = OlderPackageScripts.Brew.Replace("\n", "\r\n", StringComparison.Ordinal);
        var transport = Repo((".chezmoiscripts/run_onchange_install-packages.sh.tmpl", crlf));

        var renames = await ScriptOrder.FindAsync(transport, transport.Target, Source);
        await ScriptOrder.RenameAsync(transport, transport.Target, Source, renames);

        renames.Should().ContainSingle();
        transport.Files.Should().NotContainKey($"{Source}/.chezmoiscripts/run_onchange_install-packages.sh.tmpl");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"].Should().Be(crlf);
    }
}
