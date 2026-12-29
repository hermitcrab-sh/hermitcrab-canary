using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Toolchains;

namespace HermitCrab.Engine.Tests.Toolchains;

[TestClass]
public sealed class GoToolchainScriptsTests
{
    [TestMethod]
    [DataRow("Darwin", "darwin-arm64.pkg")]
    [DataRow("Linux", "linux-arm64.tar.gz")]
    public void Unix_checks_the_requested_download_before_running_the_installer(string os, string suffix)
    {
        if (OperatingSystem.IsWindows() || !OnPath("jq") || !OnPath(os == "Darwin" ? "shasum" : "sha256sum"))
        {
            Assert.Inconclusive("The Go installer's jq and checksum tools aren't available.");
        }

        var lines = string.Join('\n', RuntimeCatalog.Scripts["install-go-official"].Sh)
            .Replace("/usr/local/", "$work/", StringComparison.Ordinal);
        var script = $$"""
            set -eu
            work=$PWD
            mkdir -p go/bin
            touch go/bin/go go/previous
            chmod +x go/bin/go
            uname() { if [ "$1" = -s ]; then echo {{os}}; else echo aarch64; fi; }
            curl() {
              case "$2" in
                *mode=json*) cp feed "$4";;
                "https://go.dev/dl/go1.27.2.{{suffix}}") cp served "$4";;
                *) exit 2;;
              esac
            }
            as_admin() {
              case "$1" in
                /usr/sbin/installer) touch installed;;
                mktemp) mkdir stage; echo "$work/stage";;
                tar) mkdir -p stage/go/bin; touch stage/go/bin/go; chmod +x stage/go/bin/go;;
                test) "$@";;
                mv)
                  if [ "$3" = "$work/stage/go" ]; then
                    if [ -f fail-move ]; then return 1; fi
                    touch installed
                  fi
                  mv "$3" "$4";;
                rmdir) return 1;;
                *) exit 3;;
              esac
            }
            {{lines}}
            """;

        CheckDownloads("/bin/sh", ["-c"], script, suffix);
    }

    [TestMethod]
    public void Windows_checks_the_requested_msi_before_running_msiexec()
    {
        var pwsh = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        if (!OnPath(pwsh))
        {
            Assert.Inconclusive("No PowerShell on PATH.");
        }

        var script = """
            $ErrorActionPreference = 'Stop'
            $admin = $true
            $env:TEMP = $PWD.Path
            $env:ProgramFiles = $PWD.Path
            $env:PROCESSOR_ARCHITEW6432 = 'AMD64'
            function Invoke-RestMethod { Get-Content feed -Raw | ConvertFrom-Json }
            function Invoke-WebRequest {
                param([switch] $UseBasicParsing, $Uri, $OutFile)
                if ($Uri -ne 'https://go.dev/dl/go1.27.2.windows-amd64.msi') { throw 'Wrong download' }
                Copy-Item served $OutFile
            }
            function Start-Process {
                param($FilePath, $ArgumentList, $Wait, $PassThru)
                if ($FilePath -ne 'msiexec.exe') { throw 'Wrong installer' }
                if (-not (Test-Path skip-executable)) {
                    New-Item 'Go/bin/go.exe' -ItemType File -Force | Out-Null
                }
                New-Item installed -ItemType File | Out-Null
                @{ ExitCode = 0 }
            }
            """ + "\n" + string.Join('\n', RuntimeCatalog.Scripts["install-go-msi"].Ps1);

        CheckDownloads(pwsh, ["-NoProfile", "-NonInteractive", "-Command"], script, "windows-amd64.msi");
    }

    private static bool OnPath(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Any(dir => File.Exists(Path.Combine(dir, name)));

    private static void CheckDownloads(string command, string[] args, string script, string suffix)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("official")));
        var feed = JsonSerializer.Serialize(new[] { "go1.270.1", "go1.27.2", "go1.27.1" }.Select(version =>
            new { version, stable = true, files = new[] { new { version, filename = $"{version}.{suffix}", sha256 = hash } } }));

        void Run(string version, string payload, bool accepted, bool failMove = false, bool missingExe = false)
        {
            var dir = Directory.CreateTempSubdirectory("hermitcrab-go-");
            try
            {
                if (failMove)
                {
                    File.WriteAllText(Path.Combine(dir.FullName, "fail-move"), "");
                }

                if (missingExe)
                {
                    File.WriteAllText(Path.Combine(dir.FullName, "skip-executable"), "");
                }

                File.WriteAllText(Path.Combine(dir.FullName, "feed"), feed);
                File.WriteAllText(Path.Combine(dir.FullName, "served"), payload);
                var start = new ProcessStartInfo(command, [.. args, script.Replace("{version}", version, StringComparison.Ordinal)])
                {
                    WorkingDirectory = dir.FullName,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit(20_000).Should().BeTrue();
                (process.ExitCode == 0).Should().Be(accepted, output);
                File.Exists(Path.Combine(dir.FullName, "installed")).Should().Be(accepted || missingExe, output);
                if (suffix.StartsWith("linux", StringComparison.Ordinal))
                {
                    File.Exists(Path.Combine(dir.FullName, "go", "previous")).Should().Be(!accepted, "the old tree stays in place on failure");
                    File.Exists(Path.Combine(dir.FullName, "stage", "previous", "previous")).Should().Be(accepted, "an upgrade keeps a backup");
                }
            }
            finally
            {
                dir.Delete(recursive: true);
            }
        }

        Run("1.27", "official", true);
        Run("1.27.2", "official", true);
        Run("1.27", "changed", false);
        Run("1.28", "official", false);
        if (suffix.StartsWith("linux", StringComparison.Ordinal))
        {
            Run("1.27", "official", false, failMove: true);
        }
        else if (suffix.EndsWith(".msi", StringComparison.Ordinal))
        {
            Run("1.27", "official", false, missingExe: true);
        }
    }
}
