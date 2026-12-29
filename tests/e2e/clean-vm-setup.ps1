<#
End-to-end test of `hermitcrab setup` on a CLEAN Windows VM: the OS, WinGet and PowerShell 7. It installs for real
(git, chezmoi, jq, mise, fnm, the .NET SDK, rustup, the Python install manager, Node and Python), so run it only on a
throwaway VM, never on a machine you use. The Windows counterpart of clean-vm-setup.sh.

What it does:
  1. Builds HermitCrab from HERMITCRAB_SOURCE, or from a tarball of HERMITCRAB_REF, with the .NET SDK on PATH or, when
     there's none, one dotnet-install.ps1 puts in a temp directory.
  2. Without HERMITCRAB_E2E_REPO: runs `hermitcrab setup --yes` with no repo, which installs the prerequisites through
     WinGet and stops at the repo (exit 2), then builds the fixture repo below with that git.
  3. Runs `hermitcrab setup <repo> --profile e2e --yes`, which clones the repo and applies it: the WinGet configuration
     (before_), the setting that needs jq, mise's install, and the toolchain scripts the engine drafts.
  4. Asserts: setup exited 0; `hermitcrab status --json` has nothing drifted, missing or failed; the setting that needs
     jq ran; mise installed shfmt; each toolchain is ok; the manual step is still manual; and `hermitcrab validate`
     refuses Node through the official installer on Windows with a spec error that says so.

WinGet: Windows Server has none until App Installer is installed. Microsoft's way where there's no Store:
  Install-PSResource Microsoft.WinGet.Client -TrustRepository; Repair-WinGetPackageManager -AllUsers -Latest
HermitCrab itself only reports it missing.

Env:   HERMITCRAB_REF, HERMITCRAB_SOURCE, HERMITCRAB_E2E_REPO as for clean-vm-setup.sh
Usage: pwsh tests/e2e/clean-vm-setup.ps1
       pwsh tests/e2e/clean-vm-setup.ps1 -PrintFixture DIR
#>
param([string]$PrintFixture)
$ErrorActionPreference = 'Continue'
$here = $PSScriptRoot

# The test repo: a WinGet configuration with the tools the toolchains need, and one toolchain of each kind Windows has.
function Write-Fixture([string]$dir) {
    New-Item -ItemType Directory -Force "$dir\.chezmoiscripts", "$dir\dot_config\mise" | Out-Null
    Set-Content "$dir\.chezmoi.toml.tmpl" @'
{{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "e2e" "other") -}}
[data]
    profile = {{ $profile | quote }}
'@
    Set-Content "$dir\.chezmoiignore" "hermitcrab.yaml`nBrewfile`nconfiguration.dsc.yaml`nBrewfile.*`nconfiguration.*.dsc.yaml`nfleet/**`n"
    # What Add item writes for these: fnm, which the Node toolchain needs, and the official .NET and Rust, which are
    # WinGet packages on Windows. mise and the Python install manager aren't units: mise's install script installs mise
    # with a plain winget install (as a unit it failed on its Visual C++ dependency), and the install manager's script
    # installs its MSI, which needs an administrator once, then runs pymanager install as this user.
    $packages = @(
        @('jqlang.jq', 'winget'), @('Schniz.fnm', 'winget'), @('Microsoft.DotNet.SDK.9', 'winget'), @('Rustlang.Rustup', 'winget'))
    $config = "properties:`n  configurationVersion: 0.2.0`n  resources:`n"
    foreach ($p in $packages) {
        $config += "    - resource: Microsoft.WinGet.DSC/WinGetPackage`n      id: $($p[0])`n      settings:`n        id: $($p[0])`n        source: $($p[1])`n"
    }
    Set-Content "$dir\configuration.dsc.yaml" $config -NoNewline
    # Sorts before install-packages, and needs jq: it only works if the packages were installed first.
    Set-Content "$dir\.chezmoiscripts\run_onchange_a-setting.ps1.tmpl" @'
{{ if eq .chezmoi.os "windows" -}}
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
# No double quotes in jq's argument: without pwsh, chezmoi runs this under Windows PowerShell 5.1, which strips them.
jq -n --arg v set '$v' | Set-Content "$HOME\.hermitcrab-e2e-setting"
if ($LASTEXITCODE -ne 0) { exit 1 }
{{ end -}}
'@
    Set-Content "$dir\dot_config\mise\config.toml" "[tools]`nshfmt = `"3`"`n"
    Set-Content "$dir\hermitcrab.yaml" @'
items:
  - id: a-setting
    kind: setting
    note: Needs jq, so it proves the packages were installed first.
    check: if (-not (Test-Path "$HOME\.hermitcrab-e2e-setting")) { exit 1 }
    apply: .chezmoiscripts/run_onchange_a-setting.ps1.tmpl
  - id: sign-in
    kind: manual
    note: A manual step, which setup leaves for a person and doesn't count as left undone.
  - id: dotnet
    kind: toolchain
    runtime: dotnet
    via: official
    version: "9"
  - id: python
    kind: toolchain
    runtime: python
    via: official
    version: "3.13"
  - id: node
    kind: toolchain
    runtime: node
    via: fnm
    version: "22"
    default: true
  - id: rust
    kind: toolchain
    runtime: rust
    via: official
    version: "stable"
'@
    $dotnet = if ($script:dotnet) { $script:dotnet } else { 'dotnet' }   # -PrintFixture runs before the build sets it
    & $dotnet run "$here\write-toolchain-scripts.cs" -- $dir --packages | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "writing the drafted scripts failed" }
}

if ($PrintFixture) {
    Write-Fixture $PrintFixture
    "Wrote the fixture to $PrintFixture. git init it, commit, push it, and set HERMITCRAB_E2E_REPO to its URL."
    exit 0
}

if (-not $IsWindows) { "SKIP: this is the Windows test; clean-vm-setup.sh is macOS's and Linux's"; exit 0 }

$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-e2e-$PID"
New-Item -ItemType Directory -Force $work | Out-Null
$script:failures = 0
function Check([string]$description, [scriptblock]$condition) {
    if (& $condition) { "ok    $description" } else { "FAIL  $description"; $script:failures++ }
}
# A new process's PATH: installers write it to the registry, so read it back as a new shell would.
function Update-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User') `
        + ";$env:LOCALAPPDATA\Microsoft\WindowsApps;$env:LOCALAPPDATA\Microsoft\WinGet\Links"
}

"== Building HermitCrab"
if ($env:HERMITCRAB_SOURCE) {
    $src = $env:HERMITCRAB_SOURCE
} else {
    $ref = if ($env:HERMITCRAB_REF) { $env:HERMITCRAB_REF } else { 'main' }
    Invoke-WebRequest "https://github.com/hermitcrab-sh/hermitcrab/archive/$ref.zip" -OutFile "$work\hermitcrab.zip"
    Expand-Archive "$work\hermitcrab.zip" "$work\src-zip"
    $src = (Get-ChildItem "$work\src-zip" -Directory | Select-Object -First 1).FullName
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
# HermitCrab targets net10.0, so an older SDK on PATH isn't enough. One this script installs is run by its full path
# and never put on PATH, or the .NET toolchain's overlap check would find it as a second install; DOTNET_ROOT is set
# so hermitcrab.exe finds its runtime there.
$script:dotnet = 'dotnet'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or -not ((dotnet --list-sdks) -match '^10\.')) {
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile "$work\dotnet-install.ps1"
    & "$work\dotnet-install.ps1" -Channel 10.0 -InstallDir "$work\dotnet" *> "$work\dotnet-install.log"
    $script:dotnet = "$work\dotnet\dotnet.exe"
    $env:DOTNET_ROOT = "$work\dotnet"
}
# Framework-dependent, not the Native AOT binary the release ships: AOT links with the Visual C++ build tools, which a
# clean Windows box doesn't have.
& $script:dotnet publish "$src\src\HermitCrab.Cli" -c Release -p:PublishAot=false -o "$work\bin" *> "$work\build.log"
if ($LASTEXITCODE -ne 0) { Get-Content "$work\build.log" -Tail 40; "FAIL: build"; exit 1 }
$hc = "$work\bin\hermitcrab.exe"
# This script runs under PowerShell 7, which on a clean VM may be a portable copy that isn't on PATH. Then chezmoi runs
# HermitCrab's .ps1 scripts with Windows PowerShell 5.1, which would inherit PowerShell 7's module path through
# hermitcrab and chezmoi, load PowerShell 7's Microsoft.PowerShell.Utility and lose Get-FileHash. A user's own shell
# doesn't pass that on, so HermitCrab runs with the machine's module path.
function Invoke-Hc {
    $saved = $env:PSModulePath
    $env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')
    try { & $hc @args } finally { $env:PSModulePath = $saved }
}
if (-not (Test-Path $hc)) { "FAIL: no hermitcrab.exe in $work\bin"; exit 1 }

$repo = $env:HERMITCRAB_E2E_REPO
if (-not $repo) {
    "== No HERMITCRAB_E2E_REPO: installing the prerequisites first, to build the test repo with git"
    Invoke-Hc setup --yes --source "$work\not-a-repo" *>&1 | Tee-Object "$work\prereqs.log"
    $code = $LASTEXITCODE
    Check "setup with no repo installs the prerequisites, then stops at the repo (exit 2, was $code)" { $code -eq 2 }
    Update-Path
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { "FAIL: git still isn't here after the prerequisites"; exit 1 }
    Write-Fixture "$work\fixture"
    git -C "$work\fixture" init -q -b main; git -C "$work\fixture" add -A
    git -C "$work\fixture" -c user.name=e2e -c user.email=e2e@example.invalid commit -q -m fixture
    if ($LASTEXITCODE -ne 0) { "FAIL: couldn't make the fixture repo"; exit 1 }
    $repo = "$work\fixture"
}

"== hermitcrab setup $repo --profile e2e --yes"
Invoke-Hc setup $repo --profile e2e --yes *>&1 | Tee-Object "$work\setup.log"
$code = $LASTEXITCODE
$setupCode = $code
Check "setup said what it installed or found" { Select-String -Quiet 'Set up\.' "$work\setup.log" }

Update-Path
Check "WinGet is here" { Get-Command winget -ErrorAction SilentlyContinue }
Check "chezmoi is installed" { Get-Command chezmoi -ErrorAction SilentlyContinue }
Check "git is installed" { Get-Command git -ErrorAction SilentlyContinue }
Check "the setting that needs jq ran, so packages installed first" { Test-Path "$HOME\.hermitcrab-e2e-setting" }
Check "mise installed shfmt" { & mise which shfmt *> $null; $LASTEXITCODE -eq 0 }
Check "mise came from its own script's winget install, not the configuration" {
    (Select-String -Quiet 'jdx.mise' "$work\setup.log") -and -not (Select-String -Quiet 'WinGetPackage \[jdx.mise\]' "$work\setup.log")
}

Invoke-Hc status *>&1 | Tee-Object "$work\status.txt"
$json = (Invoke-Hc status --json 2> "$work\status.err") -join "`n"
Set-Content "$work\status.json" $json
$items = @(($json | ConvertFrom-Json).items)
if (-not $items) { $items = @($json | ConvertFrom-Json) }
function StateOf([string]$id) { ($items | Where-Object id -eq $id | Select-Object -First 1).state }
# The install manager's MSI needs an administrator once. The script installs it when this session is elevated, or asks
# through UAC at a console; anywhere else it prints an administrator's commands and leaves Python missing, waiting on
# an administrator, which setup doesn't count against its exit code. The same test the script makes:
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$console = ($identity.Groups.Value -contains 'S-1-5-4') -and -not ($env:SSH_CONNECTION -or $env:SSH_CLIENT -or $env:SSH_TTY) `
    -and (Get-Process -Id $PID).SessionId -ne 0 -and [Environment]::UserInteractive
$pythonHere = $elevated -or $console
Check "setup exits 0: everything but the manual step$(if (-not $pythonHere) { ' and Python, waiting on an administrator,' }) is set up (was $setupCode)" { $setupCode -eq 0 }
if (-not $pythonHere) {
    Check "setup's summary names Python as needing an administrator, with the commands" {
        (Select-String -Quiet 'needs an administrator: python' "$work\setup.log") -and (Select-String -Quiet 'msiexec' "$work\setup.log")
    }
}
Check "status --json has nothing drifted, missing or failed$(if (-not $pythonHere) { ' but Python' })" {
    -not ($items | Where-Object { $_.state -in 'drifted', 'missing', 'check-failed' -and ($pythonHere -or $_.id -ne 'python') })
}
Check "the manual step is still manual" { (StateOf 'sign-in') -eq 'manual' }
foreach ($id in 'dotnet', 'node', 'rust') {
    $state = StateOf $id
    Check "toolchain $id is ok (is $state)" { $state -eq 'ok' }
}
$python = $items | Where-Object id -eq 'python' | Select-Object -First 1
if ($pythonHere) {
    Check "toolchain python is ok (is $($python.state))" { $python.state -eq 'ok' }
    Check "py runs Python 3.13" { (& 'C:\Program Files\PyManager\py.exe' -V:3.13 -V 2>&1) -match '^Python 3\.13' }
} else {
    Check "unelevated, python is missing and says an administrator installs the MSI (is $($python.state))" {
        $python.state -eq 'missing' -and $python.summary -match 'administrator'
    }
}

"== Node through the official installer isn't offered on Windows"
New-Item -ItemType Directory -Force "$work\node-official" | Out-Null
Set-Content "$work\node-official\hermitcrab.yaml" @'
items:
  - id: node
    kind: toolchain
    runtime: node
    via: official
    version: "24"
    os: windows
'@
Invoke-Hc validate "$work\node-official\hermitcrab.yaml" *>&1 | Tee-Object "$work\validate.log"
$code = $LASTEXITCODE
Check "validate refuses it (exit $code)" { $code -ne 0 }
Check "the error says it isn't offered on Windows" { Select-String -Quiet "isn't offered on Windows" "$work\validate.log" }

""
"Logs and the status are in $work."
if ($script:failures -eq 0) { "PASS" } else { "$($script:failures) check(s) failed."; exit 1 }
