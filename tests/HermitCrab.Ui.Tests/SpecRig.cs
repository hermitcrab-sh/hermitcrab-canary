using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// A spec repo for the Spec view, on the fake transport at <c>/repo</c>: <c>hermitcrab.yaml</c> with ripgrep and a
/// setting, the shared Brewfile (ripgrep on line 3, which is uncommitted), the work and home profiles' Brewfiles (home's
/// untracked), the WinGet configuration, mise's config, the package scripts and the setting's script. The machine is a
/// Mac of the work profile, and the fleet file is changed too, which the save step doesn't count. Shared by the view
/// model's tests and the TUI's.
/// </summary>
internal static class SpecRig
{
    public const string Spec = """
        items:
          # Search
          - id: ripgrep
            kind: package
            backend: brew
            note: Fast grep.

          # Keyboard
          - id: caps-to-escape
            kind: setting
            os: macos
            check: hidutil property --get UserKeyMapping
            apply: .chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl

        """;

    public const string Brewfile = """
        tap "homebrew/bundle"
        brew "git"
        brew "ripgrep"
        cask "ghostty"

        """;

    public static readonly CatalogItem Ripgrep = new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew, Note = "Fast grep.", Location = new(3, 5) },
        new NativeEntry("ripgrep") { Subtype = "brew", Location = new(3, 1) }) { InSpec = true };

    public static readonly CatalogItem Git = new(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew },
        new NativeEntry("git") { Subtype = "brew", Location = new(2, 1) });

    public static readonly CatalogItem Awscli = new(new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["work"] },
        new NativeEntry("awscli") { Subtype = "brew", File = "Brewfile.work", Profile = "work", Location = new(1, 1) });

    public static readonly CatalogItem Caps = new(new SpecItem("caps-to-escape", ItemKind.Setting)
    {
        Os = [TargetOs.MacOS],
        Check = "hidutil property --get UserKeyMapping",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl",
        Location = new(9, 5),
    }, null) { InSpec = true };

    public static readonly CatalogItem Zshrc = StatusRig.Zshrc;

    public static StatusRig.Rig Build(StatusRig.Rig? rig = null)
    {
        rig ??= StatusRig.Build(items: [Ripgrep, Git, Awscli, Caps, Zshrc], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport
            .WithFile("/repo/hermitcrab.yaml", Spec)
            .WithFile("/repo/Brewfile", Brewfile)
            .WithFile("/repo/Brewfile.work", "brew \"awscli\"\n")
            .WithFile("/repo/Brewfile.home", "cask \"steam\"\n")
            .WithFile("/repo/configuration.dsc.yaml", "properties:\n  configurationVersion: 0.2.0\n")
            .WithFile("/repo/dot_config/mise/config.toml", "[tools]\nnode = \"22\"\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", "brew bundle\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", "winget configure\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", "#!/bin/sh\nhidutil property --set '{}'\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("status"),
                Results.Ok(" M Brewfile\n?? Brewfile.home\n M fleet/test-mac.yaml\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("diff") && c.Arguments.Contains("Brewfile"),
                Results.Ok("diff --git a/Brewfile b/Brewfile\n@@ -2,0 +3 @@\n+brew \"ripgrep\"\n"));
        return rig;
    }

    /// <summary><c>hermitcrab.yaml</c> for <see cref="BuildProfiles"/>: ripgrep for every machine (lines 2–4), docker for
    /// work (6–9) and caps-to-escape for home (11–16).</summary>
    public const string ProfileSpec = """
        items:
          - id: ripgrep
            kind: package
            backend: brew

          - id: docker
            kind: package
            backend: brew
            profiles: [work]

          - id: caps-to-escape
            kind: setting
            os: macos
            profiles: [home]
            check: hidutil property --get UserKeyMapping
            apply: .chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl

        """;

    /// <summary>mise's config as a template, unrendered: terraform (line 4) is work's.</summary>
    public const string MiseTemplate = """
        [tools]
        node = "22"
        {{ if eq .profile "work" }}
        terraform = "1.9"
        {{ end }}

        """;

    public static readonly CatalogItem CapsHome = new(Caps.Item with { Profiles = ["home"], Location = new(11, 5) }, null) { InSpec = true };

    /// <summary>
    /// A repo with profiles, for the Spec view's tags and filter: the config template's work and home, an item for each
    /// in <c>hermitcrab.yaml</c>, their Brewfiles, mise's config as a template with a block for work, and home's
    /// setting script. The machine is a Mac of the work profile; nothing is uncommitted.
    /// </summary>
    public static StatusRig.Rig BuildProfiles()
    {
        var rig = StatusRig.Build(items: [Ripgrep, Git, Awscli, CapsHome], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport
            .WithFile("/repo/hermitcrab.yaml", ProfileSpec)
            .WithFile("/repo/Brewfile", Brewfile)
            .WithFile("/repo/Brewfile.work", "brew \"awscli\"\n")
            .WithFile("/repo/Brewfile.home", "cask \"steam\"\n")
            .WithFile("/repo/dot_config/mise/config.toml.tmpl", MiseTemplate)
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", "brew bundle\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", "#!/bin/sh\nhidutil property --set '{}'\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml.tmpl\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("status"), Results.Ok(""));
        return rig;
    }

    /// <summary>The first rig's repo on a machine with no profile, of a repo without any: no tags, no filter.</summary>
    public static StatusRig.Rig BuildWithoutProfiles() =>
        Build(StatusRig.Build(items: [Ripgrep, Git, Caps, Zshrc], profile: null, repoProfiles: []));

    /// <summary>The rig's repo with another machine's fleet file beside this Mac's (which the check writes, and
    /// <see cref="Build"/>'s git status has changed), as git lists them.</summary>
    public static StatusRig.Rig WithFleet(StatusRig.Rig rig)
    {
        rig.Transport
            .WithFile("/repo/fleet/build-box.yaml", "host: build-box\n")
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("ls-files"), Results.Ok("fleet/build-box.yaml\nfleet/test-mac.yaml\n"));
        return rig;
    }

    /// <summary>A shell over the rig, checked, with Settings when <paramref name="settings"/>.</summary>
    public static async Task<ShellViewModel> Shell(StatusRig.Rig rig, bool settings = false)
    {
        await rig.Status.CheckAsync();
        return new ShellViewModel(rig.Status, () => { })
        {
            Settings = settings
                ? new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult<IReadOnlyList<Engine.Backends.BackendStatus>>([]))
                : null,
        };
    }
}
