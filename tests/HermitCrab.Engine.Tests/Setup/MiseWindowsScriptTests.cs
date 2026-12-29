using System.Diagnostics;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>
/// The Windows mise script, and fnm's, on a machine where WinGet couldn't link the tool into its Links folder (no
/// administrator, no Developer Mode) and put the package's own folder on the registry's PATH instead. The script reads
/// that PATH before deciding to install and again after; winget's "installed already" is no failure once mise is found.
/// The shared function is run by pwsh here, where the registry has no PATH at all; the rest is checked as text, and on a
/// Windows VM as docs/how-it-works.md says.
/// </summary>
[TestClass]
public sealed class MiseWindowsScriptTests
{
    private static readonly string Script = RepoSetup.Lf(RepoSetup.MiseWindowsScript);

    private static int At(string text, string line, int from = 0)
    {
        var at = text.IndexOf(line, from, StringComparison.Ordinal);
        at.Should().BeGreaterThanOrEqualTo(0, $"the script has `{line}`");
        return at;
    }

    [TestMethod]
    public void Before_installing_and_again_after_the_script_reads_the_registrys_path()
    {
        var function = At(Script, "function Add-RegistryPath([string[]]$First) {");
        At(Script, "foreach ($scope in 'Machine', 'User') {", function);
        At(Script, "[Environment]::ExpandEnvironmentVariables($value) -split ';'", function);

        var before = At(Script, "if (-not (Get-Command mise -ErrorAction SilentlyContinue)) { Add-RegistryPath \"$HOME\\.local\\bin\", \"$env:LOCALAPPDATA\\Microsoft\\WinGet\\Links\" }\n");
        var install = At(Script, "    winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements\n");
        var after = At(Script, "    Add-RegistryPath\n", install);
        function.Should().BeLessThan(before);
        before.Should().BeLessThan(install, "mise WinGet installed in an earlier window is found without installing it again");
        Script[install..after].Should().Be(
            "    winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements\n    $winget = $LASTEXITCODE\n",
            "winget's exit code decides nothing until mise has been looked for");
    }

    [TestMethod]
    public void Only_a_real_winget_failure_fails_with_its_code_and_installed_but_not_found_says_where_it_looked()
    {
        var after = At(Script, "    Add-RegistryPath\n");
        var stillMissing = At(Script, "    if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {\n", after);
        var real = At(Script, "        if ($winget -notin 0, -1978335135, -1978335189) { exit $winget }\n", stillMissing);
        var said = At(Script, "        [Console]::Error.WriteLine(\"WinGet says mise is installed, but mise.exe isn't in any folder on PATH, with the registry's Machine and User PATH read again. It looked in:\")\n", real);
        var listed = At(Script, "        foreach ($dir in $env:PATH -split ';') { [Console]::Error.WriteLine(\"  $dir\") }\n", said);
        At(Script, "        exit 1\n", listed);
        unchecked((int)0x8A15002B).Should().Be(-1978335189, "no newer version available");
        unchecked((int)0x8A150061).Should().Be(-1978335135, "package already installed");

        Script.Should().NotContain("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }", "a second run's winget says mise is installed already, and that's no failure");
        Script.Split('\n').Count(l => l == "mise install").Should().Be(1, "the fixer finds the script by its `mise install`");
        Script.Should().EndWith("mise install\nexit $LASTEXITCODE\n{{ end -}}\n{{ end -}}\n");
    }

    /// <summary>fnm comes from WinGet as a portable package too, and its script found it only in Links. The Python install
    /// manager is an MSI, which puts itself on the machine's PATH where the script already looks, so its script is as it was.</summary>
    [TestMethod]
    public void Fnms_script_reads_the_registrys_path_with_the_same_function_and_pythons_doesnt()
    {
        var fnm = Toolchain("node", ToolchainInstaller.Fnm);
        var links = At(fnm, "if (-not (Get-Command fnm -ErrorAction SilentlyContinue)) { $env:PATH = \"$env:LOCALAPPDATA\\Microsoft\\WinGet\\Links;$env:PATH\" }\n");
        var reread = At(fnm, "if (-not (Get-Command fnm -ErrorAction SilentlyContinue)) { Add-RegistryPath }\n", links);
        At(fnm, "if (-not (Get-Command fnm -ErrorAction SilentlyContinue)) { Write-Error \"fnm isn't installed", reread);
        fnm.Should().Contain(RepoSetup.Lf(WindowsScriptPath.Function), "one function, not a copy of it");
        At(fnm, "function Add-RegistryPath").Should().BeLessThan(links);

        Toolchain("python", ToolchainInstaller.Official).Should().NotContain("Add-RegistryPath");
    }

    /// <summary>The function under pwsh with <c>$ErrorActionPreference = 'Stop'</c>, as the scripts run it: the folders it's
    /// given, then the script's own, each once whatever its case. Off Windows the registry has no Machine or User PATH,
    /// which is a new user's User PATH, and it mustn't stop the script.</summary>
    [TestMethod]
    public void The_function_keeps_the_given_folders_then_the_scripts_own_once_each_and_a_missing_registry_path_stops_nothing()
    {
        var output = RunPwsh($$"""
            $ErrorActionPreference = 'Stop'
            {{RepoSetup.Lf(WindowsScriptPath.Function)}}
            $env:PATH = 'C:\a;C:\B;;c:\b'
            Add-RegistryPath 'C:\first', 'C:\A'
            Write-Output "given: $env:PATH"
            Add-RegistryPath
            Write-Output "none: $env:PATH"
            """);

        output.Should().Be("given: C:\\first;C:\\A;C:\\B\nnone: C:\\first;C:\\A;C:\\B\n");
    }

    /// <summary>pwsh's own parser over the PowerShell in each script: chezmoi's template lines are left out, and its
    /// actions inside a line (fnm's <c>{{ . }}</c>) stand for a word, as a version renders. Nothing runs.</summary>
    [TestMethod]
    public void The_scripts_parse_as_powershell()
    {
        foreach (var script in new[] { Script, Toolchain("node", ToolchainInstaller.Fnm) })
        {
            var powershell = Regex.Replace(string.Join('\n', script.Split('\n').Where(l => !l.StartsWith("{{", StringComparison.Ordinal))), @"\{\{.*?\}\}", "24");
            RunPwsh("$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseInput($env:HC_SCRIPT, [ref]$t, [ref]$e); $e | ForEach-Object { $_.Message }",
                powershell).Should().BeEmpty();
        }
    }

    private static string Toolchain(string runtime, ToolchainInstaller via)
    {
        var known = RuntimeCatalog.Find(runtime)!;
        return RepoSetup.Lf(ToolchainScripts.For(known, known.Installer(via, TargetOs.Windows)!)
            .Single(s => s.Path.EndsWith(".ps1.tmpl", StringComparison.Ordinal)).Text);
    }

    // pwsh, when it's installed: the command's output, or a failed test with what it said.
    private static string RunPwsh(string command, string? script = null)
    {
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")).FirstOrDefault(File.Exists);
        if (pwsh is null)
        {
            Assert.Inconclusive("pwsh isn't installed here.");
        }

        var start = new ProcessStartInfo(pwsh, ["-NoProfile", "-NonInteractive", "-Command", command])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["HC_SCRIPT"] = script ?? "";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("pwsh didn't finish in 30s.");
        }

        process.ExitCode.Should().Be(0, stdout.Result + stderr.Result);
        return stdout.Result.Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
