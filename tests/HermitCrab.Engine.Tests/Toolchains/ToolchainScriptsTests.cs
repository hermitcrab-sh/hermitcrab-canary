using System.Diagnostics;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Toolchains;

[TestClass]
public sealed class ToolchainScriptsTests
{
    private static IReadOnlyList<(string Path, string Text)> For(string runtime, ToolchainInstaller via, TargetOs os, string? installer = null)
    {
        var known = RuntimeCatalog.Find(runtime)!;
        return ToolchainScripts.For(known, known.Installer(via, os, installer)!);
    }

    [TestMethod]
    public void Fnm_gets_a_script_for_each_shell_and_neither_holds_a_version_of_its_own()
    {
        var scripts = For("node", ToolchainInstaller.Fnm, TargetOs.MacOS);

        scripts.Select(s => s.Path).Should().Equal(
            ".chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl",
            ".chezmoiscripts/run_onchange_after_install-node-fnm.ps1.tmpl");
        scripts.Should().OnlyContain(s => s.Text.Contains("include \"hermitcrab.yaml\" | fromYaml") && s.Text.Contains("fnm install {{ . }}"));
        scripts[0].Text.Should().StartWith("{{ if or (eq .chezmoi.os \"darwin\") (eq .chezmoi.os \"linux\") -}}");
        scripts[1].Text.Should().StartWith("{{ if eq .chezmoi.os \"windows\" -}}").And.Contain("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }");
        scripts.Should().OnlyContain(s => s.Text.Contains("{{ with $default -}}") && s.Text.Contains("fnm default {{ . }}"), "fnm default runs once, for the default");
    }

    /// <summary>A fix runs chezmoi with no terminal, where a password prompt would wait for ever.</summary>
    [TestMethod]
    public void A_pkg_installer_asks_sudo_for_a_password_only_with_a_terminal_and_otherwise_fails_at_once()
    {
        var script = For("node", ToolchainInstaller.Official, TargetOs.MacOS).Should().ContainSingle().Subject.Text;

        script.Should().Contain("if [ -t 0 ]; then sudo \"$@\"; return; fi")
            .And.Contain("sudo -n \"$@\" ||")
            .And.Contain("as_admin /usr/sbin/installer -pkg");
        script.Should().NotContain("\nsudo /usr/sbin/installer", "every sudo goes through as_admin");
        For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS, "user").Single().Text.Should().NotContain("sudo", "dotnet-install is per user");
    }

    [TestMethod]
    public void A_bare_dotnet_major_is_given_to_dotnet_install_as_its_channel()
    {
        For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS, "user").Single().Text.Should().Contain(
            "--channel {{ if contains \".\" . }}{{ . }}{{ else }}{{ . }}.0{{ end }} --install-dir \"$HOME/.dotnet\"");
    }

    /// <summary>Microsoft publishes each SDK's newest version per channel and a .sha512 beside each file (checked live on
    /// builds.dotnet.microsoft.com, 2026-11-10).</summary>
    [TestMethod]
    public void Microsofts_pkg_is_checked_against_its_sha512_before_it_is_installed_with_a_password()
    {
        var script = For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS).Should().ContainSingle().Subject;

        script.Path.Should().Be(".chezmoiscripts/run_onchange_after_install-dotnet-pkg.sh.tmpl");
        script.Text.Should().Contain("dotnet/Sdk/{{ if contains \".\" . }}{{ . }}{{ else }}{{ . }}.0{{ end }}/latest.version")
            .And.Contain("shasum -a 512 -c -")
            .And.Contain("as_admin /usr/sbin/installer -pkg");
        script.Text.IndexOf("shasum", StringComparison.Ordinal).Should().BeLessThan(script.Text.IndexOf("as_admin /usr", StringComparison.Ordinal));
    }

    /// <summary>python.org: "Scripted installs … should consider using pymanager", since the old launcher's py may be
    /// first on PATH; and install doesn't replace an older 3.14.x without --update.</summary>
    [TestMethod]
    public void Python_on_windows_is_installed_by_pymanager_with_update_and_no_prompt()
    {
        var script = For("python", ToolchainInstaller.Official, TargetOs.Windows).Should().ContainSingle().Subject;

        script.Path.Should().Be(".chezmoiscripts/run_onchange_after_install-python-manager.ps1.tmpl");
        script.Text.Should().Contain("pymanager install -y --update {{ . }}\nif ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }")
            .And.Contain("$env:ProgramFiles\\PyManager").And.Contain("$env:LOCALAPPDATA\\Microsoft\\WindowsApps");
    }

    /// <summary>
    /// Microsoft serves each SDK's <c>.sha512</c> as <c>&lt;hash&gt;  &lt;file&gt;</c> (a clean-VM run on real macOS found it:
    /// stripping every space glued the name onto the hash, and every install failed its check). The catalog's own
    /// checksum lines run through <c>sh</c>, with a <c>curl</c> that serves a file and a checksum in that form: the
    /// .pkg it describes passes, with LF or CRLF endings, and one that isn't it fails.
    /// </summary>
    [TestMethod]
    public void Dotnets_pkg_checksum_step_takes_microsofts_sha512_line_and_refuses_a_file_that_doesnt_match_it()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh") || !File.Exists("/usr/bin/shasum"))
        {
            Assert.Inconclusive("No sh and shasum here to run the step with.");
        }

        var lines = RuntimeCatalog.Scripts["install-dotnet-pkg"].Sh;
        string Line(string start) => lines.Single(l => l.StartsWith(start, StringComparison.Ordinal));
        var step = string.Join('\n',
            Line("name="), Line("curl -fsSL \"https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/$name\""), Line("hash="), Line("(cd "));
        const string Pkg = "the .pkg Microsoft published";
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA512.HashData(System.Text.Encoding.UTF8.GetBytes(Pkg)));

        int Run(string served, string ending)
        {
            var dir = Directory.CreateTempSubdirectory("hermitcrab-sha512-");
            try
            {
                File.WriteAllText(Path.Combine(dir.FullName, "served.pkg"), served);
                File.WriteAllText(Path.Combine(dir.FullName, "sha512"), $"{hash}  dotnet-sdk-10.0.404-osx-arm64.pkg{ending}");
                var script = $$"""
                    set -eu
                    work='{{dir.FullName}}/work'; mkdir -p "$work"
                    sdk=10.0.404
                    arch=arm64
                    curl() {
                      out=''; url=''
                      while [ $# -gt 0 ]; do case "$1" in -o) out=$2; shift 2;; -*) shift;; *) url=$1; shift;; esac; done
                      case "$url" in *.sha512) src='{{dir.FullName}}/sha512';; *) src='{{dir.FullName}}/served.pkg';; esac
                      if [ -n "$out" ]; then cp "$src" "$out"; else cat "$src"; fi
                    }
                    {{step}}
                    """;
                using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(20_000).Should().BeTrue();
                return process.ExitCode;
            }
            finally
            {
                dir.Delete(recursive: true);
            }
        }

        Run(Pkg, "\n").Should().Be(0, "the hash in Microsoft's line matches the .pkg");
        Run(Pkg, "\r\n").Should().Be(0, "a CRLF line is the same hash");
        Run("a .pkg someone swapped in", "\n").Should().NotBe(0, "a file the checksum doesn't describe is never installed");
    }

    /// <summary>
    /// The manager's MSI installs per machine, so only an administrator runs it. Elevated, the script does; otherwise it
    /// asks through UAC only with someone at a console of its own, which a fix from HermitCrab (input redirected) never
    /// is; anywhere else it prints what an administrator runs and ends without failing, so the rest of chezmoi apply
    /// goes on. The download is checked against the catalog's SHA-256 before msiexec sees it.
    /// </summary>
    [TestMethod]
    public void Pythons_script_installs_the_managers_msi_as_an_administrator_and_otherwise_skips_itself_saying_how()
    {
        var text = For("python", ToolchainInstaller.Official, TargetOs.Windows).Single().Text;
        var msi = RuntimeCatalog.Scripts["install-python-manager"].Msi!;
        var block = text.IndexOf("if (-not (Get-Command pymanager -ErrorAction SilentlyContinue)) {\n    $identity", StringComparison.Ordinal);

        block.Should().BeGreaterThan(text.IndexOf("& pwsh -NoProfile", StringComparison.Ordinal), "it runs in the PowerShell that does the work");
        text.Should().Contain("-and -not [Console]::IsInputRedirected\n", "a fix from HermitCrab never waits on a UAC prompt")
            .And.Contain("Where-Object { $_.Value -eq 'S-1-5-4' }");
        var skip = text.IndexOf("    if (-not $admin -and -not $console) {", block, StringComparison.Ordinal);
        var exit = text.IndexOf("exit 0", skip, StringComparison.Ordinal);
        skip.Should().BeGreaterThan(block);
        var skipped = text[skip..exit];
        skipped.Should().Contain("Write-Host \"Skipped Python through the Python install manager:").And.NotContain("exit 1");
        foreach (var command in msi.AdminCommands)
        {
            skipped.Should().Contain($"Write-Host '    {command.Replace("'", "''", StringComparison.Ordinal)}'");
        }

        var check = text.IndexOf($"if ((Get-FileHash -Algorithm SHA256 $msi).Hash -ne '{msi.Sha256}') {{", exit, StringComparison.Ordinal);
        var run = text.IndexOf("try { $installed = Start-Process @msiexec }", StringComparison.Ordinal);
        check.Should().BeGreaterThan(text.IndexOf($"Invoke-WebRequest -UseBasicParsing -Uri '{msi.Url}' -OutFile $msi", exit, StringComparison.Ordinal));
        run.Should().BeGreaterThan(check, "a download that isn't the MSI is never run");
        text.Should().Contain("if (-not $admin) { $msiexec.Verb = 'RunAs' }").And.Contain("ArgumentList = \"/i `\"$msi`\" /qn /l*v `\"$msi.log`\"\"")
            .And.NotContain("winget");
        text.IndexOf("pymanager install -y --update", StringComparison.Ordinal).Should().BeGreaterThan(run);
        For("node", ToolchainInstaller.Fnm, TargetOs.Windows)[1].Text.Should().NotContain("msiexec", "fnm installs as the user");
    }

    /// <summary>The MSI block and the commands an administrator is given are PowerShell that parses (with pwsh's own
    /// parser; nothing is run).</summary>
    [TestMethod]
    public void Pythons_msi_block_and_the_administrators_commands_parse_as_powershell()
    {
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")).FirstOrDefault(File.Exists);
        if (pwsh is null)
        {
            Assert.Inconclusive("No pwsh on PATH to parse with.");
        }

        var python = RuntimeCatalog.Find("python")!;
        var manager = python.Installer(ToolchainInstaller.Official, TargetOs.Windows)!;
        var msi = RuntimeCatalog.MsiFor(manager)!;
        var file = Path.Combine(Path.GetTempPath(), $"hermitcrab-msi-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(file, ToolchainScripts.MsiInstall(python, manager, "pymanager", msi) + string.Join('\n', msi.AdminCommands) + "\n");
        try
        {
            var start = new ProcessStartInfo(pwsh, ["-NoProfile", "-NonInteractive", "-Command",
                "$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:HC_PS1, [ref]$t, [ref]$e); $e | ForEach-Object { $_.Message }; exit $e.Count"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.Environment["HC_PS1"] = file;
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(30_000).Should().BeTrue();
            process.ExitCode.Should().Be(0, output);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A spec naming no installer gets the OS's default: the .pkg on a Mac, the per-user script on Linux.</summary>
    [TestMethod]
    public void Each_dotnet_script_takes_the_items_naming_its_installer_and_those_naming_none_where_it_is_the_default()
    {
        For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS).Single().Text
            .Should().Contain("(or (eq $installer \"system\") (and (eq $installer \"\") (has $os (list \"macos\"))))");
        For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS, "user").Single().Text
            .Should().Contain("(or (eq $installer \"user\") (and (eq $installer \"\") (has $os (list \"linux\"))))");
    }

    /// <summary>The one test that renders through the real chezmoi, when it's installed: the template functions and
    /// <c>missingkey</c> behaviour only chezmoi itself can confirm. Rendering writes nothing and runs nothing.</summary>
    [TestMethod]
    public void Chezmoi_renders_the_specs_versions_for_this_os_and_profile_only()
    {
        var chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }.FirstOrDefault(File.Exists);
        if (chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("chezmoi isn't installed here, so the script isn't rendered.");
        }

        var dir = Directory.CreateTempSubdirectory("hermitcrab-render-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "hermitcrab.yaml"), """
                items:
                  - id: node
                    kind: toolchain
                    runtime: node
                    via: fnm
                    version: "24"
                  - id: node-work
                    kind: toolchain
                    runtime: node
                    via: fnm
                    version: "22"
                    profiles: work
                    default: true
                  - id: node-windows
                    kind: toolchain
                    runtime: node
                    via: fnm
                    version: "20"
                    os: [windows]
                  - id: node-official
                    kind: toolchain
                    runtime: node
                    via: official
                    version: "18"
                  - id: dotnet
                    kind: toolchain
                    runtime: dotnet
                    via: official
                    version: "10"
                  - id: dotnet-user
                    kind: toolchain
                    runtime: dotnet
                    via: official
                    installer: user
                    version: "9"
                  - id: go
                    kind: toolchain
                    runtime: go
                    via: official
                    version: "1.27"
                  - id: signin
                    kind: manual
                """);
            var script = For("node", ToolchainInstaller.Fnm, TargetOs.MacOS)[0].Text;
            string Render(string data, string? template = null)
            {
                var config = Path.Combine(dir.FullName, "chezmoi.toml");
                File.WriteAllText(config, $"[data]\n{data}");
                var start = new ProcessStartInfo(chezmoi, ["--source", dir.FullName, "--config", config,
                    "--persistent-state", Path.Combine(dir.FullName, "state.boltdb"), "--no-tty", "execute-template"])
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var process = Process.Start(start)!;
                process.StandardInput.Write(template ?? script);
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit(20_000).Should().BeTrue();
                process.ExitCode.Should().Be(0, error);
                return output;
            }

            string[] Commands(string output) => [.. output.Split('\n').Where(l => l.StartsWith("fnm ", StringComparison.Ordinal))];

            Commands(Render("profile = \"standard\"\n")).Should().Equal("fnm install 24", "fnm default 24");
            Commands(Render("profile = \"work\"\n")).Should().Equal("fnm install 24", "fnm install 22", "fnm default 22");
            Commands(Render("")).Should().Equal("fnm install 24", "fnm default 24");

            var go = Render("", For("go", ToolchainInstaller.Official, TargetOs.MacOS).Single().Text);
            go.Should().Contain("--arg v 'go1.27'").And.Contain("as_admin /usr/sbin/installer");

            // chezmoi renders for the OS it runs on. dotnet names no installer, so it gets that OS's default: the .pkg on
            // a Mac, the per-user script on Linux, where the .pkg's script renders nothing.
            var pkg = Render("", For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS).Single().Text);
            var channels = Render("", For("dotnet", ToolchainInstaller.Official, TargetOs.MacOS, "user").Single().Text).Split('\n')
                .Where(l => l.Contains("--channel", StringComparison.Ordinal)).ToList();
            if (OperatingSystem.IsMacOS())
            {
                pkg.Split('\n').Where(l => l.Contains("latest.version", StringComparison.Ordinal)).Should().ContainSingle().Which.Should().Contain("/Sdk/10.0/latest.version");
                channels.Should().ContainSingle().Which.Should().Contain("--channel 9.0");
            }
            else
            {
                pkg.Trim().Should().BeEmpty("the .pkg is for macOS only");
                channels.Should().HaveCount(2);
                channels[0].Should().Contain("--channel 10.0", "dotnet, which names no installer, gets Linux's default");
                channels[1].Should().Contain("--channel 9.0");
            }

            File.WriteAllText(Path.Combine(dir.FullName, "hermitcrab.yaml"), "items:\n  - id: signin\n    kind: manual\n");
            Render("").Trim().Should().BeEmpty("with no toolchain for it here the script renders empty, which chezmoi skips");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
