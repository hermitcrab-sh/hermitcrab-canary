# Tests which release install/install.ps1 downloads for each parameter and HERMITCRAB_VERSION, the preview build above
# all, without GitHub, in each PowerShell there is (Windows PowerShell 5.1, PowerShell 7). In a new PowerShell per run,
# a function named Invoke-WebRequest (which PowerShell calls before the cmdlet of that name) serves
# https://github.com/hermitcrab-sh/hermitcrab/releases/... from a local folder, failing with a 404 for what isn't there
# as the cmdlet does, and records each URL. Everything after the download (the checksum check, unpacking, installing,
# --version) is the installer's own. The archives hold a stand-in hermitcrab.exe, compiled here with the .NET
# Framework's csc.exe, that prints its version: tests/e2e/install-windows.ps1 covers a real publish.
#
#   1. No preview there: $LASTEXITCODE 1, says there's no preview build and how to install the release; nothing
#      installed; the session goes on.
#   2. The preview line from before -Preview, still in release notes,
#      try { $env:HERMITCRAB_VERSION = 'preview'; ... | iex } finally { ... = $null }: downloads from
#      releases/download/preview, installs that build, says how to go back, and leaves the variable unset.
#   3. Going back: the plain line in the same window installs the latest release.
#   4. A preview whose archive doesn't match SHA256SUMS (as one being replaced can): exit 1, nothing changed.
#   5. 1.2.3 and v1.2.3: releases/download/v1.2.3.
#   6. HERMITCRAB_RELEASE_BASE with HERMITCRAB_VERSION=preview: the base wins, as documented.
#   7. The install page's line, & ([scriptblock]::Create(...)) -Preview: the preview, as 2, saying to go back with the
#      plain line; nothing left in the session (no $HermitCrabPreview or $HermitCrabVersion, the session's own $Version
#      untouched); the plain line then installs the release. -Preview wins over HERMITCRAB_VERSION=1.2.3, and the line
#      to go back then clears the variable. As a script file, -Preview and -Version 1.2.3; -Version wins over the
#      variable. The plain line run by a script or a function that was given arguments of its own (-Preview among
#      them) still installs the release, and those arguments are still there afterwards.
#   8. An unknown parameter, -Preview with -Version, -Version '' or $undefined, and -Version with no value:
#      $LASTEXITCODE 1 (or PowerShell's own refusal), says why, downloads nothing; the session goes on.
# Every run checks the session's own $Version is untouched afterwards.
# Into throwaway folders with HERMITCRAB_NO_MODIFY_PATH=1, so the user's PATH isn't touched.
#
# Needs: Windows. Usage: powershell -ExecutionPolicy Bypass -File tests/e2e/install-preview-windows.ps1  (exit 0 pass)
param([string] $Installer = (Join-Path $PSScriptRoot '..\..\install\install.ps1'))

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$failures = 0
function Pass([string] $text) { Write-Host "PASS: $text" }
function Fail([string] $text) { Write-Host "FAIL: $text" -ForegroundColor Red; $script:failures++ }
function Check([bool] $ok, [string] $text) { if ($ok) { Pass $text } else { Fail $text } }

$Installer = (Resolve-Path -LiteralPath $Installer).ProviderPath
$arch = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
$rid = @{ AMD64 = 'win-x64'; ARM64 = 'win-arm64' }[$arch]
if (-not $rid) { throw "No release for a $arch PC." }
$asset = "hermitcrab-$rid.zip"
$releases = 'https://github.com/hermitcrab-sh/hermitcrab/releases'

$root = Join-Path ([IO.Path]::GetTempPath()) "hc-preview-test-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$github = Join-Path $root 'github'
New-Item -ItemType Directory -Path $github | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "No $csc to build the stand-in hermitcrab.exe." }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

# Pack <folder> <version>: hermitcrab-<rid>.zip, as the release has it, around a stand-in exe that says <version>, and
# its SHA256SUMS.
function Pack([string] $folder, [string] $version) {
    $stage = Join-Path $root "stage-$version"
    New-Item -ItemType Directory -Force -Path $folder, $stage, (Join-Path $stage 'x64'), (Join-Path $stage 'arm64') | Out-Null
    $source = Join-Path $root "stand-in-$version.cs"
    Set-Content -LiteralPath $source -Value "class P { static void Main() { System.Console.WriteLine(`"hermitcrab $version`"); } }"
    & $csc /nologo "/out:$(Join-Path $stage 'hermitcrab.exe')" $source | Out-Null
    if ($LASTEXITCODE) { throw "csc failed for $version" }
    foreach ($name in 'conpty.dll', 'x64\OpenConsole.exe', 'arm64\OpenConsole.exe', 'LICENSE') {
        Set-Content -LiteralPath (Join-Path $stage $name) -Value 'stand-in'
    }
    $zip = Join-Path $folder $asset
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText((Join-Path $folder 'SHA256SUMS'), "$hash  $asset`n")
}

# The fake Invoke-WebRequest, put first in each new PowerShell. It answers as the cmdlet does: the file and a response
# whose final address is https (ResponseUri, as Windows PowerShell gives it), or an exception carrying a 404 Response.
$fake = @'
function global:Invoke-WebRequest {
    param([string] $Uri, [string] $OutFile, [switch] $PassThru, [switch] $UseBasicParsing, [int] $TimeoutSec)
    Add-Content -LiteralPath $env:FAKE_LOG -Value $Uri
    $prefix = 'https://github.com/hermitcrab-sh/hermitcrab/releases/'
    if (-not $Uri.StartsWith($prefix)) { throw "fake Invoke-WebRequest: unexpected $Uri" }
    $path = Join-Path $env:FAKE_ROOT ($Uri.Substring($prefix.Length).Replace('/', '\'))
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        Copy-Item -LiteralPath $path -Destination $OutFile
        return [pscustomobject] @{ BaseResponse = [pscustomobject] @{ ResponseUri = [Uri] $Uri } }
    }
    $e = New-Object System.Exception 'The remote server returned an error: (404) Not Found.'
    $e | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject] @{ StatusCode = 404 })
    throw $e
}
'@

$shells = @('powershell') + @(if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' })
$log = Join-Path $root 'requests.log'

# Run <shell> <lines>: a new PowerShell with the fake, the test's variables, and <lines>, where INSTALL stands for
# `irm https://hermitcrab.sh/install.ps1 | iex`, SCRIPTBLOCK for `& ([scriptblock]::Create((irm .../install.ps1)))`
# (the installer read from disk instead), and FILE for the script file run in this session. Returns the output, the
# requests it made, and what it printed as its last lines: $LASTEXITCODE, HERMITCRAB_VERSION after it ran, and what
# the session has of the parameters' variables and of its own $Version.
function Run([string] $shell, [string] $dir, [string] $lines) {
    $stands = @{
        INSTALL = "(Get-Content -Raw -LiteralPath '$Installer') | iex"
        SCRIPTBLOCK = "& ([scriptblock]::Create((Get-Content -Raw -LiteralPath '$Installer')))"
        FILE = "& '$Installer'"
    }
    # In one pass, so a word in the installer's path isn't replaced in turn.
    $expanded = [regex]::Replace($lines, '\b(INSTALL|SCRIPTBLOCK|FILE)\b', [Text.RegularExpressions.MatchEvaluator] { param($m) $stands[$m.Value] })
    $script = @"
$fake
`$env:HERMITCRAB_INSTALL_DIR = '$dir'; `$env:HERMITCRAB_SETUP = '0'; `$env:HERMITCRAB_NO_MODIFY_PATH = '1'
`$env:HERMITCRAB_VERSION = `$null; `$env:HERMITCRAB_RELEASE_BASE = `$null
`$Version = 'mine'
$expanded
"code=`$LASTEXITCODE"
"after=[`$env:HERMITCRAB_VERSION]"
"left=[`$(@(Get-Variable -Name HermitCrabPreview, HermitCrabVersion -ErrorAction Ignore | ForEach-Object Name) -join ',')] version=[`$Version]"
"@
    $file = Join-Path $root 'run.ps1'
    Set-Content -LiteralPath $file -Value $script -Encoding UTF8
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    $env:FAKE_ROOT = $github; $env:FAKE_LOG = $log
    # Windows PowerShell makes a child's stderr, with 2>&1, a terminating error under Stop.
    $ErrorActionPreference = 'Continue'
    try { $out = (& $shell -NoProfile -ExecutionPolicy Bypass -File $file 2>&1 | Out-String) }
    finally { $ErrorActionPreference = 'Stop' }
    $requests = @(if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log })
    Check ($out.Contains('left=[] version=[mine]')) "$shell, ${lines}: nothing left in the session, its own `$Version untouched"
    @{ Out = $out; Requests = $requests; Code = if ($out -match 'code=(\d+)') { [int] $Matches[1] } else { -1 } }
}
function Installed([string] $dir) {
    $exe = Join-Path $dir 'hermitcrab.exe'
    if (Test-Path -LiteralPath $exe) { "$(& $exe)" } else { '' }
}

try {
    Pack (Join-Path $github 'latest\download') '0.2.1'
    Pack (Join-Path $github 'download\v1.2.3') '1.2.3'
    # The preview line from before -Preview, word for word but for INSTALL: release notes and people's notes have it.
    $previewLine = "try { `$env:HERMITCRAB_VERSION = 'preview'; INSTALL } finally { `$env:HERMITCRAB_VERSION = `$null }"

    foreach ($shell in $shells) {
        $dir = Join-Path $root "install-$shell"
        $previewDir = Join-Path $github 'download\preview'
        if (Test-Path -LiteralPath $previewDir) { Remove-Item -LiteralPath $previewDir -Recurse }

        Write-Host "== $shell 1. no preview"
        $r = Run $shell $dir $previewLine
        Write-Host $r.Out
        Check ($r.Code -eq 1) "$shell, no preview: `$LASTEXITCODE 1 (got $($r.Code))"
        Check ($r.Out -match "there's no preview build to install right now" -and $r.Out.Contains('irm https://hermitcrab.sh/install.ps1 | iex')) "$shell, no preview: says so, with the line for the release"
        Check (-not (Test-Path -LiteralPath $dir)) "$shell, no preview: nothing installed"

        Write-Host "== $shell 2. the install page's preview line"
        Pack $previewDir '0.2.2-preview.57'
        $r = Run $shell $dir $previewLine
        Write-Host $r.Out
        Check ($r.Code -eq 0) "$shell, preview: `$LASTEXITCODE 0 (got $($r.Code))"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.2-preview.57') "$shell, preview: installs the preview ($(Installed $dir))"
        Check (($r.Requests -join ' ') -eq "$releases/download/preview/SHA256SUMS $releases/download/preview/$asset") "$shell, preview: downloads from releases/download/preview ($($r.Requests -join ' '))"
        Check ($r.Out -match 'This is a preview build, not a release') "$shell, preview: says it's a preview and how to go back"
        Check ($r.Out -match 'after=\[\]') "$shell, preview: HERMITCRAB_VERSION is unset afterwards"

        Write-Host "== $shell 3. going back, and the variable left set"
        $r = Run $shell $dir "$previewLine; INSTALL"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.1') "$shell, going back: the plain line after the preview line installs the release ($(Installed $dir))"
        Check ($r.Requests[-1] -eq "$releases/latest/download/$asset") "$shell, going back: from releases/latest"
        $r = Run $shell $dir "`$env:HERMITCRAB_VERSION = 'preview'; INSTALL; `$env:HERMITCRAB_VERSION = `$null; INSTALL"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.1') "$shell, going back: clearing a variable left set, as the installer says, installs the release"

        Write-Host "== $shell 4. a preview being replaced"
        $old = Join-Path $root 'preview-old'
        Pack $old '0.2.0'
        Copy-Item -LiteralPath (Join-Path $old $asset) -Destination (Join-Path $previewDir $asset) -Force
        $r = Run $shell $dir $previewLine
        Write-Host $r.Out
        Check ($r.Code -eq 1 -and $r.Out -match "doesn't match the release's SHA256SUMS" -and $r.Out -match 'try again in a minute') "$shell, checksum mismatch: exit 1, says why and to try again (got $($r.Code))"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.1') "$shell, checksum mismatch: the installed release is untouched"

        Write-Host "== $shell 5. a version"
        foreach ($v in '1.2.3', 'v1.2.3') {
            $r = Run $shell $dir "`$env:HERMITCRAB_VERSION = '$v'; INSTALL"
            Check ((Installed $dir) -eq 'hermitcrab 1.2.3' -and $r.Requests[0] -eq "$releases/download/v1.2.3/SHA256SUMS") "$shell, HERMITCRAB_VERSION=${v}: from releases/download/v1.2.3"
            Check ($r.Out -notmatch 'preview build') "$shell, HERMITCRAB_VERSION=${v}: no preview note"
        }

        Write-Host "== $shell 6. a release base for testing"
        $local = Join-Path $root 'local'
        Pack $local '9.9.9'
        $r = Run $shell $dir "`$env:HERMITCRAB_RELEASE_BASE = '$(([Uri] $local).AbsoluteUri)'; `$env:HERMITCRAB_VERSION = 'preview'; INSTALL"
        Check ((Installed $dir) -eq 'hermitcrab 9.9.9' -and $r.Requests.Count -eq 0) "$shell, HERMITCRAB_RELEASE_BASE with HERMITCRAB_VERSION=preview: the base is used"

        Write-Host "== $shell 7. the parameters"
        # 4 left a mismatched archive there.
        Pack $previewDir '0.2.2-preview.57'
        $plainBack = 'To go back to the latest release: irm https://hermitcrab.sh/install.ps1 | iex'
        $r = Run $shell $dir 'SCRIPTBLOCK -Preview'
        Write-Host $r.Out
        Check ($r.Code -eq 0) "$shell, -Preview: `$LASTEXITCODE 0 (got $($r.Code))"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.2-preview.57') "$shell, -Preview: installs the preview ($(Installed $dir))"
        Check (($r.Requests -join ' ') -eq "$releases/download/preview/SHA256SUMS $releases/download/preview/$asset") "$shell, -Preview: downloads from releases/download/preview ($($r.Requests -join ' '))"
        Check ($r.Out.Contains($plainBack)) "$shell, -Preview: says to go back with the plain line"
        Check ($r.Out -match 'after=\[\]') "$shell, -Preview: HERMITCRAB_VERSION is still unset"
        $r = Run $shell $dir 'SCRIPTBLOCK -Preview; INSTALL'
        Check ((Installed $dir) -eq 'hermitcrab 0.2.1' -and $r.Requests[-1] -eq "$releases/latest/download/$asset") "$shell, the plain line after -Preview installs the release ($(Installed $dir))"
        $r = Run $shell $dir "`$env:HERMITCRAB_VERSION = '1.2.3'; SCRIPTBLOCK -Preview"
        Check ((Installed $dir) -eq 'hermitcrab 0.2.2-preview.57' -and -not ($r.Requests -match 'v1\.2\.3')) "$shell, -Preview wins over HERMITCRAB_VERSION=1.2.3"
        Check ($r.Out.Contains('To go back to the latest release: $env:HERMITCRAB_VERSION = $null; irm https://hermitcrab.sh/install.ps1 | iex')) "$shell, -Preview with the variable set: the line to go back clears it"
        $r = Run $shell $dir 'FILE -Preview'
        Check ($r.Code -eq 0 -and (Installed $dir) -eq 'hermitcrab 0.2.2-preview.57' -and $r.Out.Contains($plainBack)) "$shell, as a file, -Preview: installs the preview (got $($r.Code))"
        $r = Run $shell $dir "`$env:HERMITCRAB_VERSION = 'preview'; FILE -Version 1.2.3"
        Check ($r.Code -eq 0 -and (Installed $dir) -eq 'hermitcrab 1.2.3' -and $r.Requests[0] -eq "$releases/download/v1.2.3/SHA256SUMS") "$shell, as a file, -Version 1.2.3 wins over HERMITCRAB_VERSION=preview (got $($r.Code))"
        # iex can't pass arguments: those of the script or function running the plain line must not reach the
        # installer, and must still be there after it.
        $withArgs = Join-Path $root 'with-args.ps1'
        Set-Content -LiteralPath $withArgs -Value @"
param([string] `$Version)
(Get-Content -Raw -LiteralPath '$Installer') | iex
"script still has version=[`$Version] args=[`$(`$args -join ' ')]"
"@
        foreach ($case in @(
                @{ Name = 'a script'; Line = "& '$withArgs' -Version 9 -Preview extra"; Kept = 'script still has version=[9] args=[-Preview extra]' },
                @{ Name = 'a function'; Line = 'function Test-It { INSTALL; "function still has args=[$($args -join '' '')]" }; Test-It -Preview -Version 1.2.3'; Kept = 'function still has args=[-Preview -Version 1.2.3]' })) {
            # From the preview, so installing the release shows.
            $r = Run $shell $dir 'SCRIPTBLOCK -Preview'
            $r = Run $shell $dir $case.Line
            Write-Host $r.Out
            Check ($r.Code -eq 0 -and (Installed $dir) -eq 'hermitcrab 0.2.1' -and $r.Requests[-1] -eq "$releases/latest/download/$asset") "$shell, the plain line in $($case.Name) given arguments of its own: installs the release (got $($r.Code))"
            Check ($r.Out -notmatch 'unknown parameter') "$shell, the plain line in $($case.Name) given arguments of its own: not refused"
            Check ($r.Out.Contains($case.Kept)) "$shell, the plain line in $($case.Name) given arguments of its own: they are still there"
        }

        Write-Host "== $shell 8. refused"
        foreach ($case in @(
                @{ Line = 'SCRIPTBLOCK -Bogus'; Says = 'hermitcrab install: unknown parameter -Bogus. The parameters are -Preview and -Version VERSION.' },
                @{ Line = 'SCRIPTBLOCK -Preview -Version 1.2.3'; Says = "hermitcrab install: -Preview and -Version can't be used together." },
                @{ Line = 'FILE -Preview -Version 1.2.3'; Says = "hermitcrab install: -Preview and -Version can't be used together." },
                @{ Line = "SCRIPTBLOCK -Version ''"; Says = 'hermitcrab install: -Version needs a version, e.g. -Version 1.2.3.' },
                @{ Line = 'SCRIPTBLOCK -Version $undefined'; Says = 'hermitcrab install: -Version needs a version, e.g. -Version 1.2.3.' },
                @{ Line = "FILE -Version ''"; Says = 'hermitcrab install: -Version needs a version, e.g. -Version 1.2.3.' })) {
            $r = Run $shell $dir "$($case.Line); 'session alive'"
            Check ($r.Code -eq 1 -and $r.Out.Contains($case.Says) -and $r.Out -match 'session alive') "$shell, $($case.Line): `$LASTEXITCODE 1, says so, the session goes on (got $($r.Code)): $($case.Says)"
            Check ($r.Requests.Count -eq 0 -and (Installed $dir) -eq 'hermitcrab 0.2.1') "$shell, $($case.Line): downloads nothing, installs nothing"
        }
        # PowerShell's own binder refuses a missing value, before the installer runs.
        $r = Run $shell $dir "SCRIPTBLOCK -Version; 'session alive'"
        Check ($r.Out -match "Missing an argument for parameter 'HermitCrabVersion'" -and $r.Out -match 'session alive') "$shell, -Version with no version: refused, the session goes on"
        Check ($r.Requests.Count -eq 0 -and (Installed $dir) -eq 'hermitcrab 0.2.1') "$shell, -Version with no version: downloads nothing, installs nothing"
    }
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures) { Write-Host "$failures check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.'
