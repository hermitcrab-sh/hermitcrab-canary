using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>Pane [5] for a package or toolchain: what HermitCrab would do for it (its plan), since chezmoi has no diff
/// of one. A dotfile keeps its diff.</summary>
[TestClass]
public sealed class ItemPlanTests
{
    private static async Task<StatusRig.Rig> Build()
    {
        var rig = StatusRig.Build();
        rig.Backend.Versions["git"] = new PackageVersion("2.47.0", "2.48.1", true) { Index = "Homebrew" };
        rig.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".chezmoiscripts/run_onchange_install-packages.sh.tmpl\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{\"entryState\":{\"/Users/tester/.chezmoiscripts/install-packages.sh\":{}}}"))
            .Expect(c => c.Arguments.Contains("diff"), Results.Ok("--- a/.zshrc\n+++ b/.zshrc\n"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh.tmpl", "brew bundle --file=Brewfile --no-upgrade\n");
        await rig.Status.CheckAsync();
        return rig;
    }

    private static async Task<DetailViewModel> Show(StatusRig.Rig rig, string id)
    {
        await rig.Status.Detail.ShowAsync(rig.Status.Find(id));
        return rig.Status.Detail;
    }

    [TestMethod]
    public async Task A_missing_package_shows_its_source_versions_and_the_exact_commands_its_fix_runs()
    {
        var detail = await Show(await Build(), "ghostty");

        detail.ShowsPlan.Should().BeTrue();
        detail.Diff.Should().BeNull("a package has no chezmoi diff, so none is asked for");
        detail.Plan.Should().Equal(
            ("source", "Brewfile · cask \"ghostty\""),
            ("page", "https://formulae.brew.sh/cask/ghostty"),
            ("installed", "no"),
            ("wanted", "any version: the Brewfile doesn't pin one"),
            ("fix", "Re-run .chezmoiscripts/run_onchange_install-packages.sh.tmpl"),
            ("runs", "chezmoi --source /repo --no-tty state delete --bucket=entryState --key=/Users/tester/.chezmoiscripts/install-packages.sh"),
            ("runs", "chezmoi --source /repo --no-tty apply --force /Users/tester/.chezmoiscripts/install-packages.sh"));
    }

    [TestMethod]
    public async Task An_installed_package_with_an_update_says_a_fix_wont_update_it()
    {
        var detail = await Show(await Build(), "git");

        detail.Plan.Should().Equal(
            ("source", "Brewfile · brew \"git\""),
            ("page", "https://formulae.brew.sh/formula/git"),
            ("installed", "2.47.0"),
            ("wanted", "any version: the Brewfile doesn't pin one"),
            ("newest", "2.48.1 · update available; HermitCrab doesn't update packages (the install script it writes runs brew bundle --no-upgrade)"),
            ("fix", "nothing to do: it's in place"));
    }

    [TestMethod]
    [DataRow("1.2.0,4751", null, "1.5.3,6604 · the app updates itself, so Homebrew can't say if it's up to date")]
    [DataRow("1.5.3,6604", null, "1.5.3,6604 · up to date")]
    [DataRow("1.5.3,6604", "1.2.0,4751", "1.5.3,6604 · up to date")]
    [DataRow("1.6.0", "1.2.0,4751", "1.5.3,6604")]
    public async Task A_self_updating_app_is_up_to_date_only_at_the_newest_version(string installed, string? recorded, string newest)
    {
        var rig = StatusRig.Build();
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "Installed.", null);
        rig.Backend.Versions["ghostty"] = new PackageVersion(installed, "1.5.3,6604", false) { Index = "Homebrew", UpdatesItself = true, Recorded = recorded };
        await rig.Status.CheckAsync();

        var detail = await Show(rig, "ghostty");

        detail.Plan.Should().Contain(("newest", newest));
    }

    [TestMethod]
    public async Task A_toolchains_plan_names_its_installer_its_version_and_the_runtimes_page()
    {
        var node = StatusRig.Catalog(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "22" });
        var rig = StatusRig.Build(items: [node]);
        await rig.Status.CheckAsync();

        var detail = await Show(rig, "node");

        detail.ShowsPlan.Should().BeTrue();
        detail.Plan.Select(p => p.Key).Should().Equal("source", "page", "installed by", "installed", "wanted", "fix");
        detail.Plan.Should().Contain(("page", "https://nodejs.org/en/download"));
        detail.Plan.Should().Contain(("wanted", "22"));
        detail.Plan.Single(p => p.Key == "source").Value.Should().StartWith("hermitcrab.yaml · ").And.EndWith(" 22 through fnm");
        detail.Plan.Single(p => p.Key == "installed by").Value.Should().Contain("fnm");
    }

    [TestMethod]
    public async Task A_refused_fix_shows_why_in_the_plan()
    {
        var rig = StatusRig.Build();   // chezmoi lists no scripts, so nothing can install ghostty
        await rig.Status.CheckAsync();

        var detail = await Show(rig, "ghostty");

        detail.Plan.Single(p => p.Key == "fix").Value.Should().StartWith("Can't fix:");
    }

    [TestMethod]
    public async Task An_unpinned_mise_tool_says_mises_config_doesnt_pin_it()
    {
        var ripgrep = StatusRig.Catalog(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise }, "ripgrep");
        var rig = StatusRig.Build(items: [ripgrep]);
        await rig.Status.CheckAsync();

        var detail = await Show(rig, "ripgrep");

        detail.Plan.Should().Contain(("wanted", "any version: mise's config doesn't pin one"));
    }

    /// <summary>mise's config is written to fix a mise tool, and chezmoi doesn't create its folder when the home folder lacks
    /// it: the plan's command names the missing folders first, as the fix runs it. With the folder there, it's the plain apply.</summary>
    [TestMethod]
    [DataRow(false, "chezmoi --source /repo --no-tty apply --force --recursive=false /Users/tester/.config /Users/tester/.config/mise /Users/tester/.config/mise/config.toml")]
    [DataRow(true, "chezmoi --source /repo --no-tty apply --force /Users/tester/.config/mise/config.toml")]
    public async Task A_missing_mise_tools_plan_makes_mises_config_folder_when_it_isnt_there(bool there, string command)
    {
        var ripgrep = StatusRig.Catalog(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise }, "ripgrep");
        var rig = StatusRig.Build(items: [ripgrep]);
        rig.Backend.Answers["ripgrep"] = (ItemState.Missing, "Not installed.", null);
        rig.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl", "mise install\n");
        if (there)
        {
            rig.Transport.WithFolder("/Users/tester/.config/mise");
        }

        await rig.Status.CheckAsync();

        var detail = await Show(rig, "ripgrep");

        detail.Plan.SkipWhile(p => p.Key != "fix").Should().Equal(
            ("fix", "Write ~/.config/mise/config.toml from the source where it differs, replacing any edits made on disk"),
            ("runs", command),
            ("fix", "Re-run .chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl"),
            ("runs", "chezmoi --source /repo --no-tty apply --force /Users/tester/.chezmoiscripts/install-mise-tools.sh"));
    }

    [TestMethod]
    [DataRow(".zshrc")]
    [DataRow("caps-to-escape")]
    [DataRow("1password-signin")]
    public async Task Anything_but_a_package_or_toolchain_keeps_the_diff_pane(string id)
    {
        var detail = await Show(await Build(), id);

        detail.ShowsPlan.Should().BeFalse();
        detail.Plan.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_dotfile_still_loads_its_diff()
    {
        var detail = await Show(await Build(), ".zshrc");

        detail.Diff.Should().StartWith("--- a/.zshrc");
    }
}
