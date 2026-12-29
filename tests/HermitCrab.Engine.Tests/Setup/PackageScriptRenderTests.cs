using System.Diagnostics;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>
/// The package scripts rendered by the real chezmoi, when it's installed, for a repo with the shared file only, a
/// profile's file only, both, or neither: each runs exactly the files the repo has, and with none does nothing and
/// succeeds. chezmoi can't be told it's on Windows, so the WinGet script's OS test is replaced with true, as
/// WindowsFoldersScriptTests does; everything inside it renders as Windows would. Nothing installs anything: only the
/// script with no files is run, and it runs no package manager.
/// </summary>
[TestClass]
public sealed class PackageScriptRenderTests
{
    private static readonly string? Chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }.FirstOrDefault(File.Exists);

    [TestMethod]
    [DataRow(true, false, new[] { "/Brewfile\"" })]
    [DataRow(false, true, new[] { "/Brewfile.standard\"" })]
    [DataRow(true, true, new[] { "/Brewfile\"", "/Brewfile.standard\"" })]
    [DataRow(false, false, new string[0])]
    public void The_brew_script_runs_the_files_the_repo_has(bool shared, bool profile, string[] runs)
    {
        var files = new Dictionary<string, string>();
        if (shared)
        {
            files["Brewfile"] = "brew \"git\"\n";
        }

        if (profile)
        {
            files["Brewfile.standard"] = "cask \"firefox\"\n";
        }

        var rendered = Render(RepoSetup.BrewScript, files);

        rendered.Should().StartWith("#!/bin/sh\n");
        var bundles = rendered.Split('\n').Where(l => l.StartsWith("brew bundle --file=", StringComparison.Ordinal)).ToList();
        bundles.Should().HaveCount(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            bundles[i].Should().Contain(runs[i] + " --no-upgrade || status=1");
        }

        rendered.Split('\n').Count(l => l.StartsWith('#') && l.Contains(": ", StringComparison.Ordinal) && l.Length > 64).Should().Be(runs.Length, "each file's hash, so a change to it runs the script again");
        if (runs.Length == 0)
        {
            Run("/bin/sh", rendered, ".sh").Should().Be(0, "with no file the script does nothing and succeeds");
        }
    }

    [TestMethod]
    [DataRow(true, false, new[] { "\\configuration.dsc.yaml\"" })]
    [DataRow(false, true, new[] { "\\configuration.standard.dsc.yaml\"" })]
    [DataRow(true, true, new[] { "\\configuration.dsc.yaml\"", "\\configuration.standard.dsc.yaml\"" })]
    [DataRow(false, false, new string[0])]
    public void The_winget_script_runs_the_files_the_repo_has(bool shared, bool profile, string[] runs)
    {
        var files = new Dictionary<string, string>();
        if (shared)
        {
            files["configuration.dsc.yaml"] = "properties:\n  configurationVersion: 0.2.0\n  resources: []\n";
        }

        if (profile)
        {
            files["configuration.standard.dsc.yaml"] = "properties:\n  configurationVersion: 0.2.0\n  resources: []\n";
        }

        var onWindows = RepoSetup.WingetScript.Replace("{{ if eq .chezmoi.os \"windows\" -}}", "{{ if true -}}", StringComparison.Ordinal);
        onWindows.Should().NotBe(RepoSetup.WingetScript);
        var rendered = Render(onWindows, files);

        var configures = rendered.Split('\n').Where(l => l.StartsWith("winget configure -f ", StringComparison.Ordinal)).ToList();
        configures.Should().HaveCount(runs.Length);
        for (var i = 0; i < runs.Length; i++)
        {
            configures[i].Should().Contain(runs[i] + " --accept-configuration-agreements");
        }

        rendered.Split("if ($LASTEXITCODE -ne 0) { $failed = $true }").Should().HaveCount(runs.Length + 1, "each run is checked");
        rendered.Should().Contain("if ($failed) { exit 1 }");
        Render(RepoSetup.WingetScript, files).Trim().Should().BeEmpty("off Windows it renders empty, which chezmoi skips");
        if (runs.Length == 0 && Pwsh() is { } pwsh)
        {
            Run(pwsh, rendered, ".ps1").Should().Be(0, "with no file the script does nothing and succeeds");
        }
    }

    // template as chezmoi renders it from a source holding files, for a machine whose profile is standard.
    private static string Render(string template, IReadOnlyDictionary<string, string> files)
    {
        if (Chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("chezmoi isn't installed here, so the script isn't rendered.");
        }

        var dir = Directory.CreateTempSubdirectory("hermitcrab-package-script-");
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(dir.FullName, "source")).FullName;
            foreach (var (name, text) in files)
            {
                File.WriteAllText(Path.Combine(source, name), text);
            }

            var config = Path.Combine(dir.FullName, "chezmoi.toml");
            File.WriteAllText(config, "[data]\nprofile = \"standard\"\n");
            var start = new ProcessStartInfo(Chezmoi, ["--source", source, "--config", config,
                "--persistent-state", Path.Combine(dir.FullName, "state.boltdb"), "--no-tty", "execute-template"])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            process.StandardInput.Write(template);
            process.StandardInput.Close();
            var (output, error) = Finish(process, TimeSpan.FromSeconds(20));
            process.ExitCode.Should().Be(0, error);
            return output;
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // Runs a rendered script that calls no package manager, and gives its exit code.
    private static int Run(string shell, string script, string extension)
    {
        var file = Path.Combine(Path.GetTempPath(), $"hermitcrab-package-script-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(file, script);
        try
        {
            string[] arguments = extension == ".ps1" ? ["-NoProfile", "-NonInteractive", "-File", file] : [file];
            using var process = Process.Start(new ProcessStartInfo(shell, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var (stdout, stderr) = Finish(process, TimeSpan.FromSeconds(30));
            (stdout + stderr).Should().NotContain("brew bundle").And.NotContain("winget configure");
            return process.ExitCode;
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string? Pwsh() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")).FirstOrDefault(File.Exists);

    // The process's output once it exits, read as it comes so a full pipe can't stall it; one that runs past the timeout is
    // killed and fails the test rather than hanging it.
    private static (string Stdout, string Stderr) Finish(Process process, TimeSpan timeout)
    {
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{process.StartInfo.FileName} didn't finish in {timeout.TotalSeconds}s.");
        }

        return (stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
