using System.Diagnostics;
using HermitCrab.Engine.Folders;

namespace HermitCrab.Engine.Tests.Folders;

/// <summary>The chezmoi script that moves Windows' folders: rendered by the real chezmoi from a spec, when it's installed,
/// and the result read by pwsh's own parser, when that is. Neither runs anything; the Windows VM run in docs/how-it-works.md
/// is what moves real folders.</summary>
[TestClass]
public sealed class WindowsFoldersScriptTests
{
    private const string Spec = """
        items:
          - id: documents
            kind: folder
            folder: documents
            path: C:\Data\Documents
          - id: downloads
            kind: folder
            folder: downloads
            path: C:\Data\John's Downloads
          - id: work-pictures
            kind: folder
            folder: pictures
            path: D:\Pictures
            profiles: work
          - id: dropbox
            kind: folder
            folder: dropbox
            path: C:\Data\Dropbox
          - id: signin
            kind: manual
        """;

    [TestMethod]
    public void The_known_folders_carry_the_ids_and_registry_values_windows_uses()
    {
        WindowsFolders.Find("documents").Should().Be(new KnownFolder("documents", "Documents", "Personal", new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7")));
        WindowsFolders.Find("downloads")!.RegistryValue.Should().Be("{374DE290-123F-4565-9164-39C4925E467B}");
        WindowsFolders.Find("dropbox").Should().BeNull("Dropbox isn't one of Windows' known folders");
        WindowsFolders.Names.Should().Equal("desktop", "documents", "downloads", "music", "pictures", "videos", "dropbox");
        WindowsFolders.SamePath(@"C:\Data\Documents\", "c:/data/documents").Should().BeTrue();
        WindowsFolders.SamePath(@"C:\Data\Documents", @"C:\Data\Documents2").Should().BeFalse();
        WindowsFolders.Normalize(@"D:\").Should().Be(@"D:\");
    }

    [TestMethod]
    public void Chezmoi_renders_the_folders_for_this_profile_and_nothing_off_windows()
    {
        var chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }.FirstOrDefault(File.Exists);
        if (chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("chezmoi isn't installed here, so the script isn't rendered.");
        }

        var dir = Directory.CreateTempSubdirectory("hermitcrab-folders-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "hermitcrab.yaml"), Spec);
            string Render(string data, string template)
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
                process.StandardInput.Write(template);
                process.StandardInput.Close();
                var (output, error) = Finish(process, TimeSpan.FromSeconds(20));
                process.ExitCode.Should().Be(0, error);
                return output;
            }

            Render("", WindowsFolders.Script()).Trim().Should().BeEmpty("off Windows the script renders empty, which chezmoi skips");

            // As Windows would render it: the OS test is the only thing that differs there.
            var onWindows = WindowsFolders.Script().Replace("{{ if eq .chezmoi.os \"windows\" -}}", "{{ if true -}}", StringComparison.Ordinal);
            onWindows.Should().NotBe(WindowsFolders.Script());
            static string[] Moves(string output) => [.. output.Split('\n').Where(l => l.StartsWith("Set-HermitCrabFolder ", StringComparison.Ordinal))];

            Moves(Render("", onWindows)).Should().Equal(
                @"Set-HermitCrabFolder 'documents' 'C:\Data\Documents'",
                @"Set-HermitCrabFolder 'downloads' 'C:\Data\John''s Downloads'");
            Moves(Render("profile = \"work\"\n", onWindows)).Should().Equal(
                @"Set-HermitCrabFolder 'documents' 'C:\Data\Documents'",
                @"Set-HermitCrabFolder 'downloads' 'C:\Data\John''s Downloads'",
                @"Set-HermitCrabFolder 'pictures' 'D:\Pictures'");

            var rendered = Render("profile = \"work\"\n", onWindows);
            rendered.Should().StartWith("# Windows' folders where hermitcrab.yaml puts them on this machine.");
            Parse(rendered);

            File.WriteAllText(Path.Combine(dir.FullName, "hermitcrab.yaml"), "items:\n  - id: d\n    kind: folder\n    folder: dropbox\n    path: C:\\Data\\Dropbox\n");
            Render("", onWindows).Trim().Should().BeEmpty("Dropbox alone gives the script nothing to do");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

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

    // pwsh's own parser over the rendered script: it has to be PowerShell that runs at all. Nothing is run.
    private static void Parse(string script)
    {
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh")).FirstOrDefault(File.Exists);
        if (pwsh is null)
        {
            return;
        }

        var file = Path.Combine(Path.GetTempPath(), $"hermitcrab-folders-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(file, script);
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
            var (stdout, stderr) = Finish(process, TimeSpan.FromSeconds(30));
            process.ExitCode.Should().Be(0, stdout + stderr);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
