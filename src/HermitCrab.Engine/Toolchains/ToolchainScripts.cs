using System.Text;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Toolchains;

/// <summary>
/// The chezmoi scripts that install toolchains. A script doesn't carry versions of its own: it reads
/// <c>hermitcrab.yaml</c> when chezmoi renders it (<c>include … | fromYaml</c>) and installs every toolchain there for its
/// runtime and installer that applies to this machine's OS and profile. So the spec stays the one place a version is
/// written, and since a <c>run_onchange_</c> script runs again when what it renders changes, a new version in the spec
/// runs it again. On a machine with none it renders empty, which chezmoi skips.
///
/// <para>An installer that needs an administrator password asks through <c>as_admin</c>: <c>sudo</c> when the script
/// has a terminal, <c>sudo -n</c> when it doesn't, which fails at once rather than waiting for a password nobody can
/// type. A fix from HermitCrab has no terminal, so it never hangs there.</para>
/// </summary>
public static class ToolchainScripts
{
    /// <summary>Where the scripts go: <c>after_</c>, so in a whole apply a package script has installed fnm first.</summary>
    public const string Prefix = ".chezmoiscripts/run_onchange_after_";

    /// <summary>The source path of <paramref name="name"/>'s script for <paramref name="os"/>.</summary>
    public static string SourcePath(string name, TargetOs os) => $"{Prefix}{name}.{(os == TargetOs.Windows ? "ps1" : "sh")}.tmpl";

    /// <summary>The name chezmoi tracks it by, which a fix finds it by.</summary>
    public static string TargetName(string name, TargetOs os) => $".chezmoiscripts/{name}.{(os == TargetOs.Windows ? "ps1" : "sh")}";

    /// <summary>The script files <paramref name="install"/>'s script needs, by source path: one per shell its lines
    /// are written for, each limited to the OSes <paramref name="runtime"/>'s installs with that script run on.</summary>
    public static IReadOnlyList<(string Path, string Text)> For(Runtime runtime, RuntimeInstall install)
    {
        if (install.Script is not { } name || !RuntimeCatalog.Scripts.TryGetValue(name, out var script))
        {
            return [];
        }

        var oses = runtime.Installs.Where(i => i.Script == name).SelectMany(i => i.Os).Distinct().ToList();
        var files = new List<(string, string)>();
        if (script.Sh.Count > 0 && oses.Any(o => o != "windows"))
        {
            files.Add((SourcePath(name, TargetOs.MacOS), Sh(runtime, install, script, [.. oses.Where(o => o != "windows")])));
        }

        if (script.Ps1.Count > 0 && oses.Contains("windows"))
        {
            files.Add((SourcePath(name, TargetOs.Windows), Ps1(runtime, install, script)));
        }

        return files;
    }

    // Every toolchain in the spec for this runtime and installer that applies here: its `os` and `profiles` as the spec
    // means them, a bare name or a list, none meaning all, and its `installer` this one's, or none on an OS where this one
    // is the default. chezmoi's templates stop at a key a map lacks, so `get`. $default is the version marked
    // `default: true`, or the only one there is.
    private static string Versions(Runtime runtime, RuntimeInstall install)
    {
        var mine = install.Variant is not { } variant ? "true"
            : $"(or (eq $installer \"{variant}\") (and (eq $installer \"\") (has $os (list {string.Join(" ", DefaultOn(runtime, install).Select(o => $"\"{o}\""))}))))";
        return $$$"""
            {{- $os := .chezmoi.os | replace "darwin" "macos" -}}
            {{- $profile := "" -}}{{- if hasKey . "profile" -}}{{- $profile = .profile -}}{{- end -}}
            {{- $versions := list -}}
            {{- $default := "" -}}
            {{- if stat (joinPath .chezmoi.sourceDir "{{{SpecLoader.FileName}}}") -}}
            {{- range get (include "{{{SpecLoader.FileName}}}" | fromYaml) "items" -}}
            {{- if and (eq (toString (get . "kind")) "toolchain") (eq (toString (get . "runtime")) "{{{runtime.Id}}}") (eq (toString (get . "via")) "{{{install.Via}}}") -}}
            {{- $oses := get . "os" -}}{{- if kindIs "string" $oses -}}{{- if $oses -}}{{- $oses = list $oses -}}{{- else -}}{{- $oses = list -}}{{- end -}}{{- end -}}
            {{- $profiles := get . "profiles" -}}{{- if kindIs "string" $profiles -}}{{- if $profiles -}}{{- $profiles = list $profiles -}}{{- else -}}{{- $profiles = list -}}{{- end -}}{{- end -}}
            {{- $installer := toString (get . "installer") -}}
            {{- if and (or (not $oses) (has $os $oses)) (or (not $profiles) (has $profile $profiles)) {{{mine}}} -}}
            {{- $versions = append $versions (toString (get . "version")) -}}
            {{- if eq (toString (get . "default")) "true" -}}{{- $default = toString (get . "version") -}}{{- end -}}
            {{- end -}}
            {{- end -}}
            {{- end -}}
            {{- end -}}
            {{- if and (not $default) (eq (len $versions) 1) -}}{{- $default = index $versions 0 -}}{{- end -}}
            """;
    }

    // The OSes where an item that names no installer gets this one.
    private static IEnumerable<string> DefaultOn(Runtime runtime, RuntimeInstall install) =>
        Enum.GetValues<TargetOs>()
            .Where(os => install.Via is { } via && ReferenceEquals(runtime.Installer(Enum.Parse<ToolchainInstaller>(via, ignoreCase: true), os), install))
            .Select(RuntimeCatalog.OsName);

    private static string Sh(Runtime runtime, RuntimeInstall install, InstallScript script, IReadOnlyList<string> oses)
    {
        var text = new StringBuilder();
        var guard = string.Join(" ", oses.Select(o => $"(eq .chezmoi.os \"{(o == "macos" ? "darwin" : o)}\")"));
        text.Append(oses.Count == 1 ? $"{{{{ if {guard[1..^1]} -}}}}\n" : $"{{{{ if or {guard} -}}}}\n");
        text.Append(Versions(runtime, install)).Append('\n');
        text.Append("{{ if $versions -}}\n");
        text.Append("#!/bin/sh\n");
        text.Append($"# {runtime.Name} through {install.Owner}, for each toolchain {SpecLoader.FileName} gives it on this machine.\n");
        text.Append("# Written by HermitCrab. chezmoi runs it again whenever what it renders changes, as a new version does.\n");
        text.Append("set -eu\n");
        if (script.Needs is { } needs)
        {
            if (script.SearchPath.Count > 0)
            {
                var dirs = string.Join(":", script.SearchPath.Select(d => d.Replace("{home}", "$HOME", StringComparison.Ordinal)));
                text.Append($"command -v {needs} >/dev/null 2>&1 || PATH=\"{dirs}:$PATH\"\n");
            }

            text.Append($"command -v {needs} >/dev/null 2>&1 || {{ echo \"{needs} isn't installed, so {runtime.Name} can't be installed through it.\" >&2; exit 1; }}\n");
        }

        text.Append("work=$(mktemp -d)\n");
        text.Append("trap 'rm -rf \"$work\"' EXIT\n");
        if (install.Sudo)
        {
            // A terminal can be asked for the password; without one, sudo -n fails straight away instead of waiting.
            text.Append("as_admin() {\n");
            text.Append("  if [ -t 0 ]; then sudo \"$@\"; return; fi\n");
            text.Append($"  sudo -n \"$@\" || {{ echo \"{install.Owner} needs your password: run chezmoi apply in a terminal.\" >&2; return 1; }}\n");
            text.Append("}\n");
        }

        text.Append("{{ range $versions -}}\n");
        text.Append($"# {runtime.Name} {{{{ . }}}}\n");
        foreach (var line in script.Sh)
        {
            text.Append(Fill(line)).Append('\n');
        }

        text.Append("{{ end -}}\n");
        if (script.ShDefault.Count > 0)
        {
            text.Append("{{ with $default -}}\n");
            text.Append($"# The default: {runtime.Name} {{{{ . }}}}\n");
            foreach (var line in script.ShDefault)
            {
                text.Append(Fill(line)).Append('\n');
            }

            text.Append("{{ end -}}\n");
        }

        text.Append("{{ end -}}\n");
        text.Append("{{ end -}}\n");
        return text.ToString();
    }

    // chezmoi starts a .ps1 with Windows PowerShell, so it hands itself to pwsh when that's installed, as a setting's
    // script does. A native command's failure doesn't stop PowerShell, so each line is followed by a check.
    private static string Ps1(Runtime runtime, RuntimeInstall install, InstallScript script)
    {
        var text = new StringBuilder();
        text.Append("{{ if eq .chezmoi.os \"windows\" -}}\n");
        text.Append(Versions(runtime, install)).Append('\n');
        text.Append("{{ if $versions -}}\n");
        text.Append($"# {runtime.Name} through {install.Owner}, for each toolchain {SpecLoader.FileName} gives it on this machine.\n");
        text.Append("# Written by HermitCrab. chezmoi runs it again whenever what it renders changes, as a new version does.\n");
        text.Append("$ErrorActionPreference = 'Stop'\n");
        text.Append("if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {\n");
        text.Append("    & pwsh -NoProfile -File $PSCommandPath\n");
        text.Append("    exit $LASTEXITCODE\n");
        text.Append("}\n");
        if (script.Needs is { } needs)
        {
            // A tool WinGet installs as a portable package (fnm) is in its Links folder only where WinGet could link it
            // there; elsewhere its package folder is on the registry's PATH, which this script, started before, lacks.
            var portable = script.SearchPathWindows.Contains(WingetLinks);
            if (portable)
            {
                text.Append(WindowsScriptPath.Function).Append('\n');
            }

            void Search()
            {
                foreach (var dir in script.SearchPathWindows)
                {
                    var path = dir.Replace("{localappdata}", "$env:LOCALAPPDATA", StringComparison.Ordinal)
                        .Replace("{programfiles}", "$env:ProgramFiles", StringComparison.Ordinal)
                        .Replace("{home}", "$HOME", StringComparison.Ordinal);
                    text.Append($"if (-not (Get-Command {needs} -ErrorAction SilentlyContinue)) {{ $env:PATH = \"{path};$env:PATH\" }}\n");
                }

                if (portable)
                {
                    text.Append($"if (-not (Get-Command {needs} -ErrorAction SilentlyContinue)) {{ Add-RegistryPath }}\n");
                }
            }

            Search();
            if (script.Msi is { } msi)
            {
                text.Append(MsiInstall(runtime, install, needs, msi));
                Search();
            }

            text.Append($"if (-not (Get-Command {needs} -ErrorAction SilentlyContinue)) {{ Write-Error \"{needs} isn't installed, so {runtime.Name} can't be installed through it.\"; exit 1 }}\n");
        }

        if (install.Sudo)
        {
            text.Append(WindowsSession).Append('\n');
            text.Append("if (-not $admin -and -not $console) { throw 'Run chezmoi apply in an elevated terminal to install ")
                .Append(runtime.Name).Append(".' }\n");
        }

        text.Append("{{ range $versions -}}\n");
        text.Append($"# {runtime.Name} {{{{ . }}}}\n");
        foreach (var line in script.Ps1)
        {
            text.Append(Fill(line)).Append('\n');
            if (!script.Ps1Block)
            {
                text.Append("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\n");
            }
        }

        text.Append("{{ end -}}\n");
        if (script.Ps1Default.Count > 0)
        {
            text.Append("{{ with $default -}}\n");
            text.Append($"# The default: {runtime.Name} {{{{ . }}}}\n");
            foreach (var line in script.Ps1Default)
            {
                text.Append(Fill(line)).Append('\n');
                text.Append("if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }\n");
            }

            text.Append("{{ end -}}\n");
        }

        text.Append("{{ end -}}\n");
        text.Append("{{ end -}}\n");
        return text.ToString();
    }

    private const string WindowsSession = """
                $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
                $admin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
                $interactive = @($identity.Groups | Where-Object { $_.Value -eq 'S-1-5-4' }).Count -gt 0
                $console = $interactive -and -not ($env:SSH_CONNECTION -or $env:SSH_CLIENT -or $env:SSH_TTY) -and (Get-Process -Id $PID).SessionId -ne 0 -and [Environment]::UserInteractive -and -not [Console]::IsInputRedirected
            """;

    /// <summary>
    /// Installs <paramref name="needs"/> from <paramref name="msi"/> when it isn't there (<see cref="InstallScript.Msi"/>):
    /// downloaded into <c>%TEMP%</c>, checked against its SHA-256, and run by <c>msiexec</c> quietly, logging beside it.
    /// It's per machine, so it needs an administrator. Elevated, the script runs it. Otherwise it asks through UAC, but
    /// only with someone at a console to answer: not SSH, not session 0, a window station, an interactive logon (the
    /// INTERACTIVE group, S-1-5-4) and a console of its own, which a fix from HermitCrab, whose input is redirected,
    /// doesn't have. Anywhere else it says what an administrator runs and stops without failing, so the rest of
    /// <c>chezmoi apply</c> goes on.
    /// </summary>
    internal static string MsiInstall(Runtime runtime, RuntimeInstall install, string needs, InstallMsi msi)
    {
        var commands = string.Concat(msi.AdminCommands.Select(c => $"        Write-Host {Literal("    " + c)}\n"));
        return $$"""
            if (-not (Get-Command {{needs}} -ErrorAction SilentlyContinue)) {
            {{WindowsSession}}
                if (-not $admin -and -not $console) {
                    Write-Host "Skipped {{runtime.Name}} through {{install.Owner}}: it comes from an MSI an administrator installs once, and this session isn't elevated or at a console to ask through UAC. Nothing else waits on it. As an administrator, run in PowerShell:"
            {{commands}}        Write-Host "Then run chezmoi apply again as you."
                    exit 0
                }
                $ProgressPreference = 'SilentlyContinue'
                $msi = "$env:TEMP\{{msi.File}}"
                Invoke-WebRequest -UseBasicParsing -Uri {{Literal(msi.Url)}} -OutFile $msi
                if ((Get-FileHash -Algorithm SHA256 $msi).Hash -ne {{Literal(msi.Sha256)}}) {
                    Remove-Item $msi
                    Write-Error "{{msi.File}} isn't the MSI HermitCrab expects: its SHA-256 doesn't match."
                    exit 1
                }
                $msiexec = @{ FilePath = 'msiexec.exe'; ArgumentList = "/i `"$msi`" /qn /l*v `"$msi.log`""; Wait = $true; PassThru = $true }
                if (-not $admin) { $msiexec.Verb = 'RunAs' }
                try { $installed = Start-Process @msiexec } catch { Write-Error "{{install.Owner}} wasn't installed: $($_.Exception.Message)"; exit 1 }
                if ($installed.ExitCode -notin 0, 3010) { Write-Error "msiexec exited $($installed.ExitCode) installing {{install.Owner}}; its log is $msi.log"; exit $installed.ExitCode }
            }

            """;
    }

    private const string WingetLinks = "{localappdata}\\Microsoft\\WinGet\\Links";

    // A PowerShell string that means exactly text.
    private static string Literal(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    // A line's own braces stay literal; then {version} is the range's version and {channel} it with .0 when it's a bare major.
    private static string Fill(string line) => line
        .Replace("{{", "{{ \"{{\" }}", StringComparison.Ordinal)
        .Replace("{version}", "{{ . }}", StringComparison.Ordinal)
        .Replace("{channel}", "{{ if contains \".\" . }}{{ . }}{{ else }}{{ . }}.0{{ end }}", StringComparison.Ordinal);
}
