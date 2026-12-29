using System.Text.RegularExpressions;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Toolchains;

[TestClass]
public sealed class RuntimeCatalogTests
{
    private static Runtime Find(string id) => RuntimeCatalog.Find(id)!;

    [TestMethod]
    public void Mise_installs_every_runtime_fnm_only_node_and_official_means_each_oss_own_installer()
    {
        RuntimeCatalog.All.Select(r => r.Id).Should().Equal("node", "python", "dotnet", "rust", "go");
        Find("node").Offered(TargetOs.MacOS).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm, ToolchainInstaller.Official);
        Find("node").Offered(TargetOs.Linux).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm);
        Find("node").Offered(TargetOs.Windows).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm);
        Find("python").Offered(TargetOs.Windows).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Official);

        Find("dotnet").Installer(ToolchainInstaller.Official, TargetOs.Windows)!.WingetFor("10").Should().Be("Microsoft.DotNet.SDK.10");
        Find("node").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeTrue();
        Find("python").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeTrue();
        Find("rust").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeFalse();
    }

    /// <summary>A design choice: system-wide, where IDEs like Rider look, by default; per user when the spec says so.</summary>
    [TestMethod]
    public void Official_dotnet_on_a_mac_is_microsofts_pkg_unless_the_spec_asks_for_the_per_user_script()
    {
        var dotnet = Find("dotnet");

        dotnet.Installer(ToolchainInstaller.Official, TargetOs.MacOS).Should().BeEquivalentTo(
            new { Owner = "Microsoft's .pkg installer", Script = "install-dotnet-pkg", Sudo = true, Variant = "system" });
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.MacOS, "user").Should().BeEquivalentTo(
            new { Owner = "Microsoft's dotnet-install script", Script = "install-dotnet-official", Sudo = false });
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.Linux)!.Owner.Should().Be("Microsoft's dotnet-install script", "Linux stays as it was");
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.Windows, "user").Should().BeNull();
        dotnet.Choices(TargetOs.MacOS).Select(i => (i.Via, i.Variant)).Should().Equal(("official", "system"), ("official", "user"), ("mise", null));
        dotnet.Variants(ToolchainInstaller.Official).Should().Equal("system", "user");
    }

    /// <summary>John: which installer is the preferred one wasn't clear. Each runtime recommends one choice on each OS it
    /// can be installed on, first in the picker, and every choice says why, and the same facts, for comparing.</summary>
    [TestMethod]
    public void Every_runtime_recommends_one_installer_per_os_and_every_choice_can_be_compared()
    {
        foreach (var runtime in RuntimeCatalog.All)
        {
            foreach (var os in Enum.GetValues<TargetOs>().Where(os => runtime.Offered(os).Count > 0))
            {
                var choices = runtime.Choices(os);
                choices.Count(c => c.IsRecommendedOn(os)).Should().Be(1, $"{runtime.Id} on {os}");
                choices[0].Should().BeSameAs(runtime.Recommended(os), $"{runtime.Id} on {os}: the recommended one first");
                foreach (var choice in choices)
                {
                    choice.Why.Should().NotBeNullOrWhiteSpace($"{runtime.Id} through {choice.Owner}");
                    choice.Facts.Should().NotBeNull($"{runtime.Id} through {choice.Owner}");
                    new[] { choice.Facts!.Where, choice.Facts.Versions, choice.Facts.Updates, choice.Facts.Admin, choice.Facts.Tools, choice.Facts.Shell }
                        .Should().OnlyContain(f => f.Length > 0, $"{runtime.Id} through {choice.Owner}");
                }
            }

            runtime.Installs.Where(i => i.Via is null).Should().OnlyContain(i => i.RecommendedOn.Count == 0, "an install no choice makes isn't offered");
        }
    }

    /// <summary>John's picks, and the ones proposed for him to confirm: .NET's own installer, because IDEs, dotnet
    /// workload and most docs expect the system location; fnm for Node; mise for Python but python.org's install
    /// manager on Windows; rustup for Rust.</summary>
    [TestMethod]
    public void The_recommendations_are_dotnets_own_installer_fnm_for_node_mise_for_python_and_rustup()
    {
        string Pick(string id, TargetOs os) => Find(id).Recommended(os) is { } r ? r.Variant is null ? r.Via! : $"{r.Via} {r.Variant}" : "none";

        Pick("dotnet", TargetOs.MacOS).Should().Be("official system");
        Pick("dotnet", TargetOs.Windows).Should().Be("official");
        Pick("dotnet", TargetOs.Linux).Should().Be("official user");
        Pick("node", TargetOs.MacOS).Should().Be("fnm");
        Pick("node", TargetOs.Windows).Should().Be("fnm");
        Pick("python", TargetOs.MacOS).Should().Be("mise");
        Pick("python", TargetOs.Windows).Should().Be("official");
        Pick("rust", TargetOs.Linux).Should().Be("official");
        Find("dotnet").Choices(TargetOs.MacOS).Single(c => c.Via == "mise").Why.Should().Contain("per project");
    }

    /// <summary>No runtime in the catalog recommends a variant that isn't its OS's default yet; one that did still
    /// comes first, ahead of the default.</summary>
    [TestMethod]
    public void A_recommended_variant_comes_before_its_installers_default()
    {
        var runtime = new Runtime
        {
            Id = "x",
            Installs =
            [
                new RuntimeInstall { Via = "mise", Os = ["macos"] },
                new RuntimeInstall { Via = "official", Variant = "system", Default = true, Os = ["macos"] },
                new RuntimeInstall { Via = "official", Variant = "user", Os = ["macos"], RecommendedOn = ["macos"] },
            ],
        };

        runtime.Choices(TargetOs.MacOS).Select(i => (i.Via, i.Variant)).Should().Equal(("official", "user"), ("official", "system"), ("mise", null));
    }

    [TestMethod]
    [DataRow("dotnet", "10", "dotnet-10")]
    [DataRow("dotnet", "10.0.100", "dotnet-10")]
    [DataRow("node", "22", "node-22")]
    [DataRow("node", "22.11.0", "node-22")]
    [DataRow("python", "3.13", "python-3.13")]
    [DataRow("python", "3.13.1", "python-3.13")]
    [DataRow("python", "3", "python-3")]
    [DataRow("rust", "1.83.0", "rust-1.83")]
    [DataRow("go", "1.26.4", "go-1.26")]
    [DataRow("dotnet", "latest", "dotnet")]
    [DataRow("node", "lts", "node")]
    [DataRow("rust", "stable", "rust")]
    [DataRow("dotnet", " ", "dotnet")]
    public void The_suggested_id_is_the_runtime_and_its_versions_major(string runtime, string version, string id) =>
        Find(runtime).SuggestedId(version).Should().Be(id);

    /// <summary>A design choice: python.org deprecated its full installer in 3.14; the install manager replaces it, from
    /// python.org's MSI (the docs' advanced install), which an administrator installs once into Program Files.</summary>
    [TestMethod]
    public void Official_python_on_windows_is_the_install_manager_from_its_msi()
    {
        var manager = Find("python").Installer(ToolchainInstaller.Official, TargetOs.Windows)!;

        manager.Should().BeEquivalentTo(new { Owner = "the Python install manager", Script = "install-python-manager", Winget = (string?)null });
        RuntimeCatalog.MsiFor(manager).Should().Be(new InstallMsi(
            "https://www.python.org/ftp/python/pymanager/python-manager-26.4.msi", "AB8C6B8A484525B000E8E9453FDE0ED6CDEF762DD433622725696A8E1EF2DF4E"));
        manager.Probe!.Alternatives.Should().Equal("{programfiles}\\PyManager\\pymanager.exe");
        manager.Shell.Should().Contain("%LocalAppData%\\Python\\bin");
        RuntimeCatalog.All.SelectMany(r => r.Installs).Where(i => RuntimeCatalog.MsiFor(i) is not null).Should().Equal(manager);
    }

    [TestMethod]
    public void Every_script_probe_and_version_the_catalog_names_is_there_and_usable()
    {
        foreach (var runtime in RuntimeCatalog.All)
        {
            runtime.Versions.Should().NotBeEmpty(runtime.Id);
            runtime.Offers(ToolchainInstaller.Mise).Should().BeTrue(runtime.Id);
            foreach (var install in runtime.Installs)
            {
                install.Os.Should().NotBeEmpty().And.OnlyContain(o => o == "macos" || o == "windows" || o == "linux");
                install.Owner.Should().NotBeEmpty();
                if (install.Script is { } script)
                {
                    RuntimeCatalog.Scripts.Should().ContainKey(script);
                }

                if (install.Probe is { } probe)
                {
                    new Regex(probe.Pattern).GetGroupNumbers().Should().HaveCountGreaterThan(1, $"{runtime.Id}'s {install.Owner} probe needs a version group");
                    install.Remove.Should().NotBeNullOrEmpty($"a found {install.Owner} needs removal guidance");
                }

                if (install.Via == "official" && install.RunsOn(TargetOs.Windows))
                {
                    (install.Winget ?? install.Script).Should().NotBeNull("official on Windows is a WinGet package or an installer's script");
                }

                if (install.NeedsTool is { } tool)
                {
                    RuntimeCatalog.Tools.Should().ContainKey(tool);
                }
            }
        }

        RuntimeCatalog.Tools.Keys.Should().BeEquivalentTo("homebrew", "mise", "fnm");
    }
}
