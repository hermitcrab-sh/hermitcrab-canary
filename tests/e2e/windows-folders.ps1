#!/usr/bin/env pwsh
# End-to-end: `folder` items on a real Windows account, through the real `hermitcrab` CLI and real chezmoi.
#
# THIS MOVES THE ACCOUNT'S REAL DOCUMENTS AND DOWNLOADS FOLDERS (to C:\HermitCrabE2E\…) and puts them back at the end.
# Known folders live in the account's own registry hive, so no throwaway home can stand in for them: run it only on a
# throwaway VM. It refuses to run without HERMITCRAB_E2E_MOVES_FOLDERS=1.
#
# What it proves, end to end: status reads each folder where Windows records it; a fix on a repo without the folders
# script writes it, chezmoi renders it from the spec and runs it, and Windows then has Documents and Downloads there
# (registry and shell API both); Documents\PowerShell is a junction back to ~\Documents\PowerShell, so PowerShell loads
# the profile chezmoi writes under the home folder; a second fix has nothing to do; Dropbox is missing, then ok once
# its info.json names the folder, and its fix is refused with the steps.
#
# Needs: Windows with PowerShell 7, chezmoi and the .NET 10 SDK.
# Usage: $env:HERMITCRAB_E2E_MOVES_FOLDERS = '1'; pwsh tests/e2e/windows-folders.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($env:HERMITCRAB_E2E_MOVES_FOLDERS -ne '1') { "SKIP: this moves the account's real folders; set HERMITCRAB_E2E_MOVES_FOLDERS=1 on a throwaway VM"; exit 0 }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
foreach ($tool in 'chezmoi', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { "SKIP: $tool isn't installed"; exit 0 }
}

$root = 'C:\HermitCrabE2E'
$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-folders-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$src = Join-Path $work 'source'
$homeDocuments = Join-Path $env:USERPROFILE 'Documents'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders'
$downloadsValue = '{374DE290-123F-4565-9164-39C4925E467B}'
# Dropbox's info.json is the account's own if Dropbox is set up here: it's kept aside and put back, never deleted.
$dropboxDir = Join-Path $env:LOCALAPPDATA 'Dropbox'
$dropboxInfo = Join-Path $dropboxDir 'info.json'
$dropboxSaved = "$dropboxInfo.hermitcrab-e2e"
$hadDropboxDir = Test-Path -LiteralPath $dropboxDir
if (Test-Path -LiteralPath $dropboxInfo) { Move-Item -LiteralPath $dropboxInfo -Destination $dropboxSaved -Force }
New-Item -ItemType Directory -Force -Path $src | Out-Null

function Write-Text($path, $text) {
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false))
}
function Recorded($value) { [Environment]::ExpandEnvironmentVariables([string](Get-ItemProperty -LiteralPath $key).$value) }

Add-Type -Namespace E2E -Name Folders -MemberDefinition @'
[DllImport("shell32.dll")]
public static extern int SHSetKnownFolderPath(ref Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] string path);
'@
$before = @{ Personal = (Recorded 'Personal'); $downloadsValue = (Recorded $downloadsValue) }
$ids = @{ Personal = [Guid]'FDD39AD0-238F-46AF-ADB4-6C85480369C7'; $downloadsValue = [Guid]'374DE290-123F-4565-9164-39C4925E467B' }
"Before: Documents is $($before.Personal), Downloads is $($before[$downloadsValue])"

Write-Text (Join-Path $src '.chezmoiignore') "hermitcrab.yaml`nfleet/**`n"
Write-Text (Join-Path $src 'Documents\PowerShell\Microsoft.PowerShell_profile.ps1') "`$env:HERMITCRAB_E2E_PROFILE = 'loaded from chezmoi''s copy'`n"
Write-Text (Join-Path $src 'hermitcrab.yaml') @"
items:
  - id: documents
    kind: folder
    folder: documents
    path: $root\Documents
  - id: downloads
    kind: folder
    folder: downloads
    path: $root\Downloads
  - id: dropbox
    kind: folder
    folder: dropbox
    path: $root\Dropbox
"@

$failures = 0
try {
    & dotnet build (Join-Path $repo 'src\HermitCrab.Cli') -c Debug -nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
    $hc = Join-Path $repo 'src\HermitCrab.Cli\bin\Debug\net10.0\hermitcrab.dll'

    # Every run gets an empty, redirected stdin: like a script, never a terminal.
    function Run { $script:out = ($null | & dotnet $hc @args --source $src 2>&1 | Out-String); $script:code = $LASTEXITCODE }
    function Check($description, [scriptblock] $condition) {
        if (& $condition) { "ok    $description" }
        else { "FAIL  $description"; ($script:out -split "`n" | ForEach-Object { "      | $_" }); $script:failures++ }
    }
    function State($id) { (($script:out | ConvertFrom-Json).items | Where-Object id -eq $id).state }

    & chezmoi --source $src --no-tty apply --force | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'initial chezmoi apply failed' }

    Run status --json
    Check 'status: Documents and Downloads are drifted, Dropbox is missing' {
        (State documents) -eq 'drifted' -and (State downloads) -eq 'drifted' -and (State dropbox) -eq 'missing'
    }

    Run fix documents downloads --dry-run
    Check 'dry run: says it adds the folders script, and changes nothing' {
        $out -match 'run_onchange_after_windows-folders\.ps1\.tmpl' -and -not (Test-Path (Join-Path $src '.chezmoiscripts')) -and
            (Recorded 'Personal') -eq $before.Personal
    }

    Run fix documents downloads --yes
    Check 'fix: exit 0' { $code -eq 0 }
    Check 'fix: wrote the folders script into the repo' { Test-Path (Join-Path $src '.chezmoiscripts\run_onchange_after_windows-folders.ps1.tmpl') }
    Check 'fix: Windows records Documents and Downloads on C:\HermitCrabE2E' {
        (Recorded 'Personal') -eq "$root\Documents" -and (Recorded $downloadsValue) -eq "$root\Downloads"
    }
    Check 'fix: the shell API agrees about Documents' { [Environment]::GetFolderPath('MyDocuments') -eq "$root\Documents" }
    Check 'fix: the script said to sign out' { $out -match 'Sign out and back in' }
    $link = Get-Item -LiteralPath "$root\Documents\PowerShell" -Force -ErrorAction SilentlyContinue
    Check 'fix: Documents\PowerShell is a junction to ~\Documents\PowerShell' {
        $link.LinkType -eq 'Junction' -and "$($link.Target)" -eq (Join-Path $homeDocuments 'PowerShell')
    }
    Check 'fix: Documents\WindowsPowerShell is one too' { (Get-Item -LiteralPath "$root\Documents\WindowsPowerShell" -Force).LinkType -eq 'Junction' }

    # A new PowerShell looks for its profile under the moved Documents, and finds chezmoi's copy through the junction.
    $profileSays = & pwsh -NoLogo -Command '"$PROFILE|$env:HERMITCRAB_E2E_PROFILE"'
    Check "pwsh: `$PROFILE is under the new Documents and loads chezmoi's file ($profileSays)" {
        $profileSays -eq "$root\Documents\PowerShell\Microsoft.PowerShell_profile.ps1|loaded from chezmoi's copy"
    }

    # The same query ShellSetup runs (src/HermitCrab.Engine/Setup/ShellSetup.cs) sees the junction.
    $query = & pwsh -NoProfile -NonInteractive -Command "`$d = [Environment]::GetFolderPath('MyDocuments'); `$d; `$l = Get-Item -LiteralPath (Join-Path `$d 'PowerShell') -Force -ErrorAction SilentlyContinue; if (`$l -and `$l.LinkType) { `"`$(`$l.Target)`".Replace('\??\', '') } elseif (`$l) { '<folder>' } else { '' }"
    Check "ShellSetup's query: Documents, then where its PowerShell folder leads ($($query -join ' | '))" {
        $query[0] -eq "$root\Documents" -and $query[1] -eq (Join-Path $homeDocuments 'PowerShell')
    }

    Run status --json
    Check 'after: Documents and Downloads are ok' { (State documents) -eq 'ok' -and (State downloads) -eq 'ok' }

    Run fix documents downloads --yes
    Check 'again: nothing to fix' { $code -eq 0 -and (Recorded 'Personal') -eq "$root\Documents" }

    Run fix dropbox --yes
    Check 'dropbox: the fix is refused with the steps' { $out -match 'Only Dropbox moves its folder' -and $out -match [regex]::Escape("choose $root") }

    Write-Text $dropboxInfo ('{"personal": {"path": "' + "$root\Dropbox".Replace('\', '\\') + '", "host": 1}}')
    Run status --json
    Check "dropbox: ok once info.json names the spec's folder" { (State dropbox) -eq 'ok' }
}
finally {
    foreach ($value in $before.Keys) {
        $id = $ids[$value]
        [void][E2E.Folders]::SHSetKnownFolderPath([ref]$id, 0, [IntPtr]::Zero, $before[$value])
    }
    "Restored: Documents is $(Recorded 'Personal'), Downloads is $(Recorded $downloadsValue)"
    & chezmoi --source $src state reset --force 2>$null | Out-Null
    Remove-Item -Force -LiteralPath $dropboxInfo -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $dropboxSaved) { Move-Item -LiteralPath $dropboxSaved -Destination $dropboxInfo -Force }
    elseif (-not $hadDropboxDir) { Remove-Item -Force -LiteralPath $dropboxDir -ErrorAction SilentlyContinue }
    Remove-Item -Recurse -Force -Path $root, $work -ErrorAction SilentlyContinue
}

''
if ($failures -eq 0) { 'e2e: all checks passed' } else { "e2e: $failures check(s) failed"; exit 1 }
