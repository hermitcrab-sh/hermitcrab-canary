#!/usr/bin/env pwsh
# End-to-end: fonts in the repo's fonts/ on a real Windows account, through the real `hermitcrab` CLI and real chezmoi.
#
# THIS INSTALLS TWO FONTS FOR THE ACCOUNT (copies of one Windows has, as HermitCrabE2E*.ttf) and takes them out again at the
# end. A user's fonts live in the account's own registry hive, so no throwaway home can stand in for them: run it only on
# a throwaway VM. It refuses to run without HERMITCRAB_E2E_INSTALLS_FONTS=1.
#
# What it proves, end to end: status sees fonts that aren't installed; a fix on a repo without the script writes it,
# chezmoi runs it (in Windows PowerShell, as chezmoi does), and each file is in the user's fonts folder, registered and
# known to Windows, a name with brackets and an accent included; a changed file, and one no longer registered, are
# drifted and put right; a font the spec keeps to macOS is left alone.
#
# Needs: Windows with PowerShell 7, chezmoi and the .NET 10 SDK.
# Usage: $env:HERMITCRAB_E2E_INSTALLS_FONTS = '1'; pwsh tests/e2e/windows-fonts.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($env:HERMITCRAB_E2E_INSTALLS_FONTS -ne '1') { "SKIP: this installs fonts for the account; set HERMITCRAB_E2E_INSTALLS_FONTS=1 on a throwaway VM"; exit 0 }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
foreach ($tool in 'chezmoi', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { "SKIP: $tool isn't installed"; exit 0 }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-fonts-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$src = Join-Path $work 'source'
$fonts = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Fonts'
$key = 'Software\Microsoft\Windows NT\CurrentVersion\Fonts'
$plain = 'HermitCrabE2E.ttf'
$odd = "HermitCrabE2E-é[wght].ttf"
$sample = Get-ChildItem 'C:\Windows\Fonts\*.ttf' | Sort-Object Length | Select-Object -First 1
New-Item -ItemType Directory -Force -Path (Join-Path $src 'fonts\E2E Mono') | Out-Null

function Write-Text($path, $text) { [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false)) }
function Names-For($file) {
    $values = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($key)
    if ($values) { $values.GetValueNames() | Where-Object { $values.GetValue($_) -ieq (Join-Path $fonts $file) } }
}
function Unregister($file) {
    $values = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($key, $true)
    Names-For $file | ForEach-Object { $values.DeleteValue($_) }
}
Add-Type -Namespace E2E -Name Fonts -MemberDefinition @'
[DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
public static extern bool RemoveFontResourceW(string path);
'@

Copy-Item -LiteralPath $sample.FullName -Destination (Join-Path $src "fonts\$plain")
Copy-Item -LiteralPath $sample.FullName -Destination (Join-Path $src "fonts\E2E Mono\$odd")
Copy-Item -LiteralPath $sample.FullName -Destination (Join-Path $src 'fonts\HermitCrabE2E-Mac.ttf')
Write-Text (Join-Path $src '.chezmoiignore') "hermitcrab.yaml`nfleet/**`nfonts/**`n"
Write-Text (Join-Path $src 'hermitcrab.yaml') @"
items:
  - id: plain
    kind: font
    path: fonts/$plain
    note: No os and no profiles
  - id: mac
    kind: font
    path: fonts/HermitCrabE2E-Mac.ttf
    os: macos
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
    $mono = 'fonts/E2E Mono'

    Run status --json
    Check 'status: both fonts are missing, and the Mac one is for another OS' {
        (State plain) -eq 'missing' -and (State $mono) -eq 'missing' -and (State mac) -notin 'missing', 'ok'
    }

    Run fix --all --yes
    Check 'fix: exit 0' { $code -eq 0 }
    Check 'fix: wrote the script into the repo' { Test-Path (Join-Path $src '.chezmoiscripts\run_onchange_after_install-fonts.ps1.tmpl') }
    Check 'fix: both files are in the user''s fonts folder' { (Test-Path -LiteralPath (Join-Path $fonts $plain)) -and (Test-Path -LiteralPath (Join-Path $fonts $odd)) }
    Check 'fix: both are registered, once each' { @(Names-For $plain).Count -eq 1 -and @(Names-For $odd).Count -eq 1 }
    Check 'fix: the Mac font isn''t installed' { -not (Test-Path -LiteralPath (Join-Path $fonts 'HermitCrabE2E-Mac.ttf')) }
    Check 'fix: chezmoi copied no fonts folder home' { -not (Test-Path (Join-Path $env:USERPROFILE 'fonts')) }

    Run status --json
    Check 'after: both are ok' { (State plain) -eq 'ok' -and (State $mono) -eq 'ok' }

    [void][E2E.Fonts]::RemoveFontResourceW((Join-Path $fonts $plain))
    [IO.File]::WriteAllText((Join-Path $fonts $plain), 'not a font')
    Unregister $odd
    Run status --json
    Check 'drift: a changed file and an unregistered one are drifted' { (State plain) -eq 'drifted' -and (State $mono) -eq 'drifted' }

    Run fix --all --yes
    Check 'drift: the fix puts both right' {
        $code -eq 0 -and @(Names-For $plain).Count -eq 1 -and @(Names-For $odd).Count -eq 1 -and
            (Get-FileHash -LiteralPath (Join-Path $fonts $plain)).Hash -eq (Get-FileHash -LiteralPath $sample.FullName).Hash
    }

    # The script again with nothing to do, straight in Windows PowerShell.
    $script:out = Get-Content -Raw (Join-Path $src '.chezmoiscripts\run_onchange_after_install-fonts.ps1.tmpl') | & chezmoi --source $src execute-template | Out-String
    $rendered = Join-Path $work 'fonts.ps1'
    Write-Text $rendered $out
    $script:out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $rendered 2>&1 | Out-String
    $again = $LASTEXITCODE
    Check 'again: Windows PowerShell runs it and it changes nothing' { $again -eq 0 -and $out.Trim() -eq '' }
}
finally {
    foreach ($file in $plain, $odd) {
        $path = Join-Path $fonts $file
        for ($i = 0; $i -lt 10 -and [E2E.Fonts]::RemoveFontResourceW($path); $i++) { }
        Unregister $file
        Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    }
    & chezmoi --source $src state reset --force 2>$null | Out-Null
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

''
if ($failures -eq 0) { 'e2e: all checks passed' } else { "e2e: $failures check(s) failed"; exit 1 }
