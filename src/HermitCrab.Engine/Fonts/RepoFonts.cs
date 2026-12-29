using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Fonts;

/// <summary>
/// The fonts kept in the spec repo's <c>fonts/</c> folder, and the chezmoi scripts that install them for this user.
///
/// <para>The folder is the list, as the Brewfile is for packages: each folder in it is one item, with every font file
/// inside however deep (<c>fonts/JetBrains Mono/</c>), and so is each font file directly in it (<c>fonts/Hack.ttf</c>).
/// The spec names one, by <c>path</c>, only to give it a note, an <c>os</c> or <c>profiles</c>.</para>
///
/// <para>Every file is installed under its own name, in one folder: <c>~/Library/Fonts</c> on macOS, and Windows' per-user
/// fonts folder, where each also needs a value in the registry. Neither needs an administrator. The scripts read
/// <c>fonts/</c> and the spec when chezmoi renders them, with each file's hash, so a <c>run_onchange_</c> script runs again
/// when a font is added or changed.</para>
/// </summary>
public static class RepoFonts
{
    /// <summary>The folder in the spec repo.</summary>
    public const string DirectoryName = "fonts";

    /// <summary>Its <c>.chezmoiignore</c> pattern: without it chezmoi copies the folder into the home directory.</summary>
    public const string IgnorePattern = DirectoryName + "/**";

    /// <summary>Where macOS keeps a user's fonts, under the home folder.</summary>
    public const string MacFolder = "Library/Fonts";

    /// <summary>Where Windows keeps a user's fonts, under <c>%LOCALAPPDATA%</c> (Windows 10 1809 and later).</summary>
    public const string WindowsFolder = "Microsoft/Windows/Fonts";

    /// <summary>Where Windows records a user's fonts, under HKEY_CURRENT_USER: a value for each, holding its path.</summary>
    public const string RegistryKey = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";

    private const string ScriptName = "install-fonts";

    /// <summary>The OSes with a script.</summary>
    public static IReadOnlyList<TargetOs> Oses { get; } = [TargetOs.MacOS, TargetOs.Windows];

    /// <summary>The OS's script in the source repo: <c>after_</c>, so in a whole apply it runs once chezmoi has written the files.</summary>
    public static string SourcePath(TargetOs os) => $".chezmoiscripts/run_onchange_after_{ScriptName}.{Extension(os)}.tmpl";

    /// <summary>The name chezmoi tracks it by, which a fix finds it by.</summary>
    public static string TargetName(TargetOs os) => $".chezmoiscripts/{ScriptName}.{Extension(os)}";

    /// <summary>The OS's chezmoi script. It renders empty on any other OS, or with no font for this machine.</summary>
    public static string Script(TargetOs os) => RepoSetup.Lf(os == TargetOs.Windows ? WindowsScript : MacScript);

    private static string Extension(TargetOs os) => os == TargetOs.Windows ? "ps1" : "sh";

    /// <summary>A font file both OSes install: TrueType, OpenType or a collection. A name starting with a dot isn't one
    /// (<c>._Hack.ttf</c> is what macOS leaves beside a copy on another disk).</summary>
    public static bool IsFontFile(string name) =>
        !name.StartsWith('.')
        && (name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase));

    /// <summary>A repo-relative path that names one font item: <c>fonts/&lt;name&gt;</c>, and nothing deeper. The scripts
    /// compare it as it's written, so it has one spelling.</summary>
    public static bool IsItemPath(string path) =>
        path.StartsWith(DirectoryName + "/", StringComparison.Ordinal)
        && path[(DirectoryName.Length + 1)..] is { Length: > 0 } name
        && !name.StartsWith('.') && !name.Contains('/') && !name.Contains('\\');

    /// <summary>The last part of a path in either OS's form.</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>What <c>fonts/</c> holds, or null when the repo has no such folder.</summary>
    public static async Task<NativeSource?> ReadAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        var root = BackendResults.Combine(sourceDirectory, DirectoryName, target);
        IReadOnlyList<string>? names;
        try
        {
            names = await transport.ListDirectoryAsync(root, ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return null;
        }

        if (names is null)
        {
            return null;
        }

        var entries = new List<NativeEntry>();
        foreach (var name in names.Where(n => !n.StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase))
        {
            var path = BackendResults.Combine(root, name, target);
            IReadOnlyList<string> files = await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) == PathKind.Directory
                ? await FilesUnderAsync(transport, target, path, ct).ConfigureAwait(false)
                : IsFontFile(name) ? [""] : [];
            if (files.Count > 0)
            {
                var id = $"{DirectoryName}/{name}";
                entries.Add(new NativeEntry(id) { Files = [.. files.Select(f => f.Length == 0 ? id : $"{id}/{f}")], Os = Oses });
            }
        }

        return new NativeSource(NativeSourceKind.Fonts, $"{DirectoryName}/", entries);
    }

    /// <summary>The font files in <paramref name="directory"/>, however deep, relative to it with forward slashes. A folder
    /// that's a link isn't followed, nor is one whose name starts with a dot.</summary>
    internal static async Task<IReadOnlyList<string>> FilesUnderAsync(ITransport transport, TargetInfo target, string directory, CancellationToken ct)
    {
        var found = new List<string>();
        foreach (var name in (await transport.ListDirectoryAsync(directory, ct).ConfigureAwait(false) ?? []).Where(n => !n.StartsWith('.')).Order(StringComparer.Ordinal))
        {
            var path = BackendResults.Combine(directory, name, target);
            if (await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) == PathKind.Directory)
            {
                found.AddRange((await FilesUnderAsync(transport, target, path, ct).ConfigureAwait(false)).Select(f => $"{name}/{f}"));
            }
            else if (IsFontFile(name))
            {
                found.Add(name);
            }
        }

        return found;
    }

    /// <summary>A warning for each file name that more than one file in <c>fonts/</c> has: they're all installed into one
    /// folder, so only one of them would be there.</summary>
    internal static IEnumerable<SpecDiagnostic> Clashes(NativeSource fonts) =>
        fonts.Entries.SelectMany(e => e.Files)
            .GroupBy(FileName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => new SpecDiagnostic(DiagnosticSeverity.Warning,
                $"{string.Join(" and ", g)} have the same file name, and fonts are installed into one folder, so only one would be there. Keep one of them.", null));

    // What both scripts start with: $files, the font files for this machine as repo-relative paths. The files are found as
    // FilesUnderAsync finds them, less the items the spec keeps to another OS or profile. chezmoi's templates stop at a
    // key a map lacks, so `get`; `os` and `profiles` may be a bare name or a list, as the spec allows.
    private static string Files(string chezmoiOs, string specOs) => $$$"""
        {{ if eq .chezmoi.os "{{{chezmoiOs}}}" -}}
        {{- $profile := "" -}}{{- if hasKey . "profile" -}}{{- $profile = .profile -}}{{- end -}}
        {{- $skip := list -}}
        {{- if stat (joinPath .chezmoi.sourceDir "{{{SpecLoader.FileName}}}") -}}
        {{- range get (include "{{{SpecLoader.FileName}}}" | fromYaml) "items" -}}
        {{- if eq (toString (get . "kind")) "font" -}}
        {{- $oses := get . "os" -}}{{- if and $oses (kindIs "string" $oses) -}}{{- $oses = list $oses -}}{{- end -}}
        {{- $profiles := get . "profiles" -}}{{- if and $profiles (kindIs "string" $profiles) -}}{{- $profiles = list $profiles -}}{{- end -}}
        {{- if or (and $oses (not (has "{{{specOs}}}" $oses))) (and $profiles (not (has $profile $profiles))) -}}
        {{- $skip = append $skip (lower (toString (get . "path"))) -}}
        {{- end -}}
        {{- end -}}
        {{- end -}}
        {{- end -}}
        {{- $source := .chezmoi.sourceDir | replace "\\" "/" -}}
        {{- $files := list -}}
        {{- range glob (printf "%s/{{{DirectoryName}}}/**" $source) -}}
        {{- $file := . | replace "\\" "/" | trimPrefix (printf "%s/" $source) -}}
        {{- if and (regexMatch "(?i)\\.(ttf|otf|ttc)$" $file) (not (contains "/." $file)) -}}
        {{- $parts := splitList "/" $file -}}
        {{- if not (has (lower (printf "%s/%s" (index $parts 0) (index $parts 1))) $skip) -}}
        {{- $info := stat (joinPath $source $file) -}}
        {{- if $info -}}{{- if not $info.isDir -}}{{- $files = append $files $file -}}{{- end -}}{{- end -}}
        {{- end -}}
        {{- end -}}
        {{- end -}}
        {{- if $files -}}

        """;

    // A font an app has open is replaced by a rename, never written over, so what the app has stays whole.
    private static string MacScript => Files("darwin", "macos") + $$$"""
        #!/bin/sh
        # Installs the spec repo's {{{DirectoryName}}}/ for this user. Written by HermitCrab.
        # chezmoi runs it again whenever what it renders changes, as a new or changed font does.
        # It removes nothing: a font taken out of the repo stays installed.
        set -eu
        source='{{ $source | replace "'" "'\\''" }}'
        fonts="$HOME/{{{MacFolder}}}"
        mkdir -p "$fonts"
        install_font() {
          name=${1##*/}
          if cmp -s "$source/$1" "$fonts/$name"; then return 0; fi
          cp -f "$source/$1" "$fonts/.$name.new"
          mv -f "$fonts/.$name.new" "$fonts/$name"
          echo "Installed $name in $fonts."
        }

        {{ range $files -}}
        # {{ include . | sha256sum }}
        install_font '{{ . | replace "'" "'\\''" }}'
        {{ end -}}
        {{ end -}}
        {{ end -}}

        """;

    // Windows PowerShell 5.1 runs it as well as PowerShell 7, so nothing newer than 5.1 has. 5.1 reads a script without a
    // byte order mark in the PC's own code page, so every path is passed as base64, with the name in a comment. The registry
    // is written through .NET, since PowerShell's own commands take the brackets of a variable font's name
    // (JetBrainsMono[wght].ttf) as a wildcard.
    private static string WindowsScript => Files("windows", "windows")
        + "# Installs the spec repo's " + DirectoryName + "/ for this user, without an administrator. Written by HermitCrab.\n"
        + "# chezmoi runs it again whenever what it renders changes, as a new or changed font does.\n"
        + "# It removes nothing: a font taken out of the repo stays installed.\n"
        + "$ErrorActionPreference = 'Stop'\n"
        + "$failed = 0\n"
        + "$installed = 0\n"
        + "function Text([string]$base64) { return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($base64)) }\n"
        + "$source = Text '{{ $source | b64enc }}'\n"
        + "$fonts = Join-Path $env:LOCALAPPDATA '" + WindowsFolder.Replace('/', '\\') + "'\n"
        + "$key = '" + RegistryKey + "'\n"
        + "New-Item -ItemType Directory -Force -Path $fonts | Out-Null\n"
        + "Add-Type -Namespace HermitCrab -Name Fonts -MemberDefinition @'\n"
        + "[DllImport(\"gdi32.dll\", CharSet = CharSet.Unicode)]\n"
        + "public static extern int AddFontResourceW(string path);\n"
        + "[DllImport(\"gdi32.dll\", CharSet = CharSet.Unicode)]\n"
        + "public static extern bool RemoveFontResourceW(string path);\n"
        + "[DllImport(\"user32.dll\", CharSet = CharSet.Unicode)]\n"
        + "public static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr wide, IntPtr narrow, uint flags, uint timeout, out IntPtr result);\n"
        + "'@\n"
        + "\n"
        + "function Test-Registered([string]$path) {\n"
        + "  $values = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($key)\n"
        + "  if (-not $values) { return $false }\n"
        + "  try {\n"
        + "    foreach ($value in $values.GetValueNames()) { if ([string]$values.GetValue($value) -ieq $path) { return $true } }\n"
        + "    return $false\n"
        + "  } finally { $values.Close() }\n"
        + "}\n"
        + "\n"
        + "function Install-HermitCrabFont([string]$relative) {\n"
        + "  $from = [IO.Path]::Combine($source, $relative).Replace('/', '\\')\n"
        + "  $name = [IO.Path]::GetFileName($from)\n"
        + "  $to = Join-Path $fonts $name\n"
        + "  $there = Test-Path -LiteralPath $to\n"
        + "  $same = $there -and (Get-FileHash -LiteralPath $to).Hash -eq (Get-FileHash -LiteralPath $from).Hash\n"
        + "  if ($same -and (Test-Registered $to)) { return }\n"
        + "  if (-not $same) {\n"
        + "    if ($there) { for ($i = 0; $i -lt 10 -and [HermitCrab.Fonts]::RemoveFontResourceW($to); $i++) { } }\n"
        + "    try {\n"
        + "      Copy-Item -LiteralPath $from -Destination $to -Force\n"
        + "    } catch {\n"
        + "      [Console]::Error.WriteLine(\"Couldn't write ${to}: $($_.Exception.Message) If an app has the font open, sign out and back in, then run this again.\")\n"
        + "      $script:failed++\n"
        + "      return\n"
        + "    }\n"
        + "  }\n"
        + "  if (-not (Test-Registered $to)) {\n"
        + "    $type = if ($name -like '*.otf') { 'OpenType' } else { 'TrueType' }\n"
        + "    [Microsoft.Win32.Registry]::SetValue(\"HKEY_CURRENT_USER\\$key\", \"$([IO.Path]::GetFileNameWithoutExtension($name)) ($type)\", $to)\n"
        + "  }\n"
        + "  [void][HermitCrab.Fonts]::AddFontResourceW($to)\n"
        + "  Write-Host \"Installed $name in $fonts.\"\n"
        + "  $script:installed++\n"
        + "}\n"
        + "\n"
        + """
        {{ range $files -}}
        # {{ . }} {{ include . | sha256sum }}
        Install-HermitCrabFont (Text '{{ . | b64enc }}')
        {{ end -}}

        """
        + "# Tell the apps already open that the fonts changed (WM_FONTCHANGE to every window).\n"
        + "$ignored = [IntPtr]::Zero\n"
        + "if ($installed) { [void][HermitCrab.Fonts]::SendMessageTimeoutW([IntPtr]0xffff, 0x1D, [IntPtr]::Zero, [IntPtr]::Zero, 2, 1000, [ref]$ignored) }\n"
        + "if ($failed) { exit 1 }\n"
        + "{{ end -}}\n"
        + "{{ end -}}\n";
}
