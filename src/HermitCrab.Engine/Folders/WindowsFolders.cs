using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Folders;

/// <summary>One of Windows' own folders a <see cref="ItemKind.Folder"/> item can move.</summary>
/// <param name="Name">How the spec names it: <c>documents</c>.</param>
/// <param name="Display">How a person names it: <c>Documents</c>.</param>
/// <param name="RegistryValue">Its value under <c>User Shell Folders</c>, where Windows records it (Documents is
/// <c>Personal</c>, an old name).</param>
/// <param name="Id">Its <c>FOLDERID_</c>, which <c>SHSetKnownFolderPath</c> takes.</param>
public sealed record KnownFolder(string Name, string Display, string RegistryValue, Guid Id);

/// <summary>
/// The folders a <see cref="ItemKind.Folder"/> item can put somewhere other than the home folder, on Windows: its own
/// known folders, and Dropbox's.
///
/// <para>A known folder is checked by reading where Windows records it, <c>HKCU\…\Explorer\User Shell Folders</c>, and
/// moved through <c>SHSetKnownFolderPath</c>, the API Explorer's own Location tab uses, by a chezmoi script
/// (<see cref="Script"/>) that reads <c>hermitcrab.yaml</c> when chezmoi renders it, as the toolchain scripts do. The
/// script makes the new folder and moves no files: what was in the old one stays there, and the script says so.</para>
///
/// <para>Dropbox keeps its folder's path in <c>%LOCALAPPDATA%\Dropbox\info.json</c> and has no supported way to set it
/// from outside the app, so a Dropbox item is checked from that file and only a person fixes it, in Dropbox.</para>
/// </summary>
public static partial class WindowsFolders
{
    /// <summary>The <c>folder:</c> name for Dropbox's folder.</summary>
    public const string Dropbox = "dropbox";

    /// <summary>The script's name, as chezmoi tracks it once its attributes are gone.</summary>
    public const string ScriptName = "windows-folders";

    /// <summary>Its source path: <c>after_</c>, so in a whole apply it runs once chezmoi has written the files.</summary>
    public const string SourcePath = ".chezmoiscripts/run_onchange_after_" + ScriptName + ".ps1.tmpl";

    /// <summary>The name chezmoi tracks it by, which a fix finds it by.</summary>
    public const string TargetName = ".chezmoiscripts/" + ScriptName + ".ps1";

    /// <summary>Where Windows records each known folder's path, under HKEY_CURRENT_USER.</summary>
    public const string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    /// <summary>The known folders, in the order Explorer lists them.</summary>
    public static IReadOnlyList<KnownFolder> Known { get; } =
    [
        new("desktop", "Desktop", "Desktop", new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")),
        new("documents", "Documents", "Personal", new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
        new("downloads", "Downloads", "{374DE290-123F-4565-9164-39C4925E467B}", new Guid("374DE290-123F-4565-9164-39C4925E467B")),
        new("music", "Music", "My Music", new Guid("4BD8D571-6D19-48D3-BE97-422220080E43")),
        new("pictures", "Pictures", "My Pictures", new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB")),
        new("videos", "Videos", "My Video", new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC")),
    ];

    /// <summary>Every name <c>folder:</c> takes.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Known.Select(f => f.Name), Dropbox];

    /// <summary>The known folder <paramref name="name"/> names, or null (for Dropbox, or a name that isn't one).</summary>
    public static KnownFolder? Find(string? name) => Known.FirstOrDefault(f => f.Name == name);

    /// <summary>How a person names the folder: <c>Documents</c>, <c>Dropbox</c>.</summary>
    public static string Display(string? name) => Find(name)?.Display ?? (name == Dropbox ? "Dropbox" : name ?? "");

    /// <summary>A path a folder can be put at: absolute, on a drive (<c>C:\Data\Documents</c>) or a share
    /// (<c>\\server\share\Documents</c>), and nothing a Windows path can't hold. The path lands in a PowerShell
    /// string, which the script quotes.</summary>
    public static bool IsValidPath(string path) => PathText().IsMatch(path);

    /// <summary>Whether two Windows paths are the same folder, as Windows compares them: case aside, either slash,
    /// a trailing separator or not.</summary>
    public static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="path"/> with backslashes and no trailing one, except a drive's root (<c>C:\</c>).</summary>
    public static string Normalize(string path)
    {
        var text = path.Trim().Replace('/', '\\');
        while (text.Length > 3 && text.EndsWith('\\'))
        {
            text = text[..^1];
        }

        return text;
    }

    /// <summary>Whether <paramref name="path"/>'s last part is one Dropbox would name its folder: <c>Dropbox</c>, or an
    /// account's beside another's, <c>Dropbox (Personal)</c>. Dropbox names its folder itself, inside the one chosen in
    /// the app, so no other path is ever where it is.</summary>
    public static bool EndsInDropbox(string path)
    {
        var text = Normalize(path);
        return DropboxName().IsMatch(text[(text.LastIndexOf('\\') + 1)..]);
    }

    /// <summary>The folder <paramref name="path"/> is in (<c>C:\Data</c> for <c>C:\Data\Documents</c>, <c>C:\</c> for
    /// <c>C:\Documents</c>, <c>\\server\share</c> for <c>\\server\share\Documents</c>), or null when it's a root: a
    /// drive's, or a share's (<c>\\server\share</c>), whose parent is no folder at all.</summary>
    public static string? Parent(string path)
    {
        var text = Normalize(path);
        var at = text.LastIndexOf('\\');
        if (text.StartsWith(@"\\", StringComparison.Ordinal) && text[2..].Count(c => c == '\\') < 2)
        {
            return null;   // \\server\share, or less
        }

        return at < 0 || at == text.Length - 1 ? null
            : at == 2 && text[1] == ':' ? text[..3]
            : text[..at];
    }

    /// <summary>What a check runs, in PowerShell: one <c>name=path</c> line per known folder, as Windows records it
    /// (expanded: a fresh profile writes <c>%USERPROFILE%\Documents</c>), then <c>LOCALAPPDATA=</c>, where Dropbox keeps
    /// its <c>info.json</c>. A folder Windows has no record of prints an empty path.</summary>
    public static string CheckScript()
    {
        var text = new StringBuilder();
        text.Append($"$k = Get-ItemProperty -LiteralPath 'HKCU:\\{RegistryKey}' -ErrorAction SilentlyContinue; ");
        foreach (var folder in Known)
        {
            text.Append($"'{folder.Name}=' + $(if ($k) {{ [Environment]::ExpandEnvironmentVariables([string]$k.'{folder.RegistryValue}') }}); ");
        }

        text.Append("'LOCALAPPDATA=' + $env:LOCALAPPDATA");
        return text.ToString();
    }

    /// <summary>The paths a check's output gives, by folder name, with <c>LOCALAPPDATA</c> among them.</summary>
    public static IReadOnlyDictionary<string, string> ParseCheck(string output)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var at = line.IndexOf('=', StringComparison.Ordinal);
            if (at > 0)
            {
                paths[line[..at].Trim()] = line[(at + 1)..].Trim();
            }
        }

        return paths;
    }

    /// <summary>The chezmoi script that puts Windows' folders where the spec says. It carries no paths of its own: it
    /// reads every <c>folder</c> item but Dropbox from <c>hermitcrab.yaml</c> when chezmoi renders it, those for this
    /// machine's profile, so the spec stays the one place a path is written, and a <c>run_onchange_</c> script runs again
    /// when what it renders changes. Off Windows, or with no such item, it renders empty, which chezmoi skips.
    ///
    /// <para>Moving Documents moves PowerShell's profiles, which it reads from <c>Documents\PowerShell</c> and
    /// <c>Documents\WindowsPowerShell</c>. chezmoi writes only inside the home folder, so it keeps them under
    /// <c>~\Documents</c> whatever Documents is, and the script makes each of those folders in the new Documents a
    /// junction to its place there. A junction needs no administrator. One that's already a folder of its own is left
    /// alone, and the script says why.</para></summary>
    public static string Script()
    {
        var text = new StringBuilder();
        text.Append(Folders());
        text.Append("{{ if $folders -}}\n");
        text.Append("# Windows' folders where hermitcrab.yaml puts them on this machine. Written by HermitCrab.\n");
        text.Append("# chezmoi runs it again whenever what it renders changes, as a folder's new path does.\n");
        text.Append("# It moves no files: what was in a folder's old place stays there.\n");
        text.Append(Body);
        text.Append("{{ range $folders -}}\n");
        text.Append("Set-HermitCrabFolder '{{ index . 0 }}' '{{ index . 1 | replace \"'\" \"''\" }}'\n");
        text.Append("{{ end -}}\n");
        text.Append(Ending);
        text.Append("{{ end -}}\n");
        text.Append("{{ end -}}\n");
        return RepoSetup.Lf(text.ToString());
    }

    // Every folder item but Dropbox, for this machine's profile, as [name path] pairs. chezmoi's templates stop at a
    // key a map lacks, so `get`; `profiles` may be a bare name or a list, as the spec allows.
    private static string Folders() => $$$"""
        {{ if eq .chezmoi.os "windows" -}}
        {{- $profile := "" -}}{{- if hasKey . "profile" -}}{{- $profile = .profile -}}{{- end -}}
        {{- $folders := list -}}
        {{- if stat (joinPath .chezmoi.sourceDir "{{{SpecLoader.FileName}}}") -}}
        {{- range get (include "{{{SpecLoader.FileName}}}" | fromYaml) "items" -}}
        {{- if and (eq (toString (get . "kind")) "folder") (ne (toString (get . "folder")) "{{{Dropbox}}}") -}}
        {{- $profiles := get . "profiles" -}}{{- if kindIs "string" $profiles -}}{{- if $profiles -}}{{- $profiles = list $profiles -}}{{- else -}}{{- $profiles = list -}}{{- end -}}{{- end -}}
        {{- if or (not $profiles) (has $profile $profiles) -}}
        {{- $folders = append $folders (list (toString (get . "folder")) (toString (get . "path"))) -}}
        {{- end -}}
        {{- end -}}
        {{- end -}}
        {{- end -}}
        """;

    // Windows PowerShell 5.1 runs it as well as PowerShell 7, so nothing newer than 5.1 has: no &&, no ternaries.
    private static string Body =>
        "$ErrorActionPreference = 'Stop'\n"
        + "$failed = 0\n"
        + "Add-Type -Namespace HermitCrab -Name KnownFolders -MemberDefinition @'\n"
        + "[DllImport(\"shell32.dll\")]\n"
        + "public static extern int SHSetKnownFolderPath(ref Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] string path);\n"
        + "'@\n"
        + "$ids = @{ " + string.Join("; ", Known.Select(f => $"'{f.Name}' = '{f.Id:D}'")) + " }\n"
        + "$names = @{ " + string.Join("; ", Known.Select(f => $"'{f.Name}' = '{f.Display}'")) + " }\n"
        + "$values = @{ " + string.Join("; ", Known.Select(f => $"'{f.Name}' = '{f.RegistryValue}'")) + " }\n"
        + "$key = 'HKCU:\\" + RegistryKey + "'\n"
        + "$homeDocuments = Join-Path $env:USERPROFILE 'Documents'\n"
        + "function Same([string]$a, [string]$b) { return $a.TrimEnd('\\', '/').Replace('/', '\\') -ieq $b.TrimEnd('\\', '/').Replace('/', '\\') }\n"
        + "\n"
        + "# PowerShell reads its profiles from Documents; chezmoi keeps them under ~\\Documents, so each one links there.\n"
        + "function Join-PowerShellProfiles([string]$documents) {\n"
        + "  if (Same $documents $homeDocuments) { return }\n"
        + "  foreach ($name in 'PowerShell', 'WindowsPowerShell') {\n"
        + "    $link = Join-Path $documents $name\n"
        + "    $target = Join-Path $homeDocuments $name\n"
        + "    $item = Get-Item -LiteralPath $link -Force -ErrorAction SilentlyContinue\n"
        + "    if ($item -and $item.LinkType) {\n"
        + "      $to = \"$($item.Target)\".Replace('\\??\\', '')\n"
        + "      if (-not (Same $to $target)) { [Console]::Error.WriteLine(\"$link already leads to $to, so it's left alone: PowerShell reads its profile there, not from $target where chezmoi writes it.\") }\n"
        + "      continue\n"
        + "    }\n"
        + "    if ($item) {\n"
        + "      [Console]::Error.WriteLine(\"$link is a folder of its own, so it's left alone: PowerShell reads its profile there, not from $target where chezmoi writes it. Move what's in it to $target and delete it, then run this again.\")\n"
        + "      continue\n"
        + "    }\n"
        + "    New-Item -ItemType Directory -Force -Path $target | Out-Null\n"
        + "    New-Item -ItemType Junction -Path $link -Target $target | Out-Null\n"
        + "    Write-Host \"$link now leads to $target, where chezmoi keeps PowerShell's profile.\"\n"
        + "  }\n"
        + "}\n"
        + "\n"
        + "function Set-HermitCrabFolder([string]$folder, [string]$path) {\n"
        + "  $display = $names[$folder]\n"
        + "  $record = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue\n"
        + "  $now = ''\n"
        + "  if ($record) { $now = [Environment]::ExpandEnvironmentVariables([string]$record.($values[$folder])) }\n"
        + "  if ($now -and (Same $now $path)) {\n"
        + "    Write-Host \"$display is already $path.\"\n"
        + "  } else {\n"
        + "    New-Item -ItemType Directory -Force -Path $path | Out-Null\n"
        + "    $id = [Guid]$ids[$folder]\n"
        + "    $result = [HermitCrab.KnownFolders]::SHSetKnownFolderPath([ref]$id, 0, [IntPtr]::Zero, $path)\n"
        + "    if ($result -ne 0) {\n"
        + "      [Console]::Error.WriteLine((\"Windows wouldn't move {0} to {1}: error 0x{2:X8}.\" -f $display, $path, $result))\n"
        + "      $script:failed++\n"
        + "      return\n"
        + "    }\n"
        + "    Write-Host \"$display is now $path; it was $now.\"\n"
        + "    if ($now -and (Test-Path -LiteralPath $now) -and (Get-ChildItem -LiteralPath $now -Force | Select-Object -First 1)) {\n"
        + "      Write-Host \"  What was in $now is still there: move it to $path yourself if you want it there.\"\n"
        + "    }\n"
        + "    $script:moved++\n"
        + "  }\n"
        + "  if ($folder -eq 'documents') { Join-PowerShellProfiles $path }\n"
        + "}\n"
        + "\n"
        + "$moved = 0\n";

    private static string Ending =>
        "if ($failed) { exit 1 }\n"
        + "if ($moved) { Write-Host 'Sign out and back in, so every app sees the new folders.' }\n";

    [GeneratedRegex(@"^(?:[A-Za-z]:[\\/]|\\\\[^\\/""<>|?*\x00-\x1F]+\\[^\\/""<>|?*\x00-\x1F]+)[^""<>|?*\x00-\x1F]*$")]
    private static partial Regex PathText();

    [GeneratedRegex(@"^Dropbox(?: \(.+\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex DropboxName();
}
