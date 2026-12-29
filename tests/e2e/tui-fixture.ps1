#!/usr/bin/env pwsh
# Builds a throwaway spec repo with something in every state, for running the TUI against on Windows: the
# twin of tui-fixture.sh. Everything lives under the folder it prints (a fake USERPROFILE): your real profile
# and dotfiles are never read or written, and the install scripts only print.
#
# Needs chezmoi and winget, with Git.Git installed through winget (it's the item that checks ok).
# Usage: $home_ = pwsh tests/e2e/tui-fixture.ps1; then run `hermitcrab` with USERPROFILE and HOME set to it.
#Requires -Version 7
$ErrorActionPreference = 'Stop'

$home_ = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-tui-$([guid]::NewGuid().ToString('N').Substring(0, 8))\home"
$src = Join-Path $home_ '.local\share\chezmoi'
New-Item -ItemType Directory -Force -Path (Join-Path $src '.chezmoiscripts'), (Join-Path $src 'dot_config\wezterm') | Out-Null

# LF line endings and no BOM, as chezmoi writes files.
function Write-Text($path, $text) { [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false)) }

Write-Text (Join-Path $src 'dot_gitconfig') "[user]`n  name = Fixture`n"
Write-Text (Join-Path $src 'dot_testrc') "export EDITOR=nvim`nalias ll='eza -la --git'`n"
Write-Text (Join-Path $src 'dot_config\wezterm\wezterm.lua') "return { font_size = 13 }`n"
Write-Text (Join-Path $src '.chezmoiignore') "hermitcrab.yaml`nBrewfile`nconfiguration.dsc.yaml`nfleet/**`n"
Write-Text (Join-Path $src '.chezmoiscripts\run_onchange_install-packages.ps1') "Write-Output '(fixture) would run: winget configure -f configuration.dsc.yaml'`n"
Write-Text (Join-Path $src '.chezmoiscripts\run_onchange_caps-to-escape.ps1') "New-Item -ItemType File -Force -Path (Join-Path `$env:USERPROFILE 'caps-done') | Out-Null`n"
Write-Text (Join-Path $src 'Brewfile') "brew `"ghostty`"`n"
Write-Text (Join-Path $src 'configuration.dsc.yaml') @"
properties:
  configurationVersion: 0.2.0
  resources:
    - resource: Microsoft.WinGet.DSC/WinGetPackage
      id: git
      settings:
        id: Git.Git
        source: winget
    - resource: Microsoft.WinGet.DSC/WinGetPackage
      id: jq
      settings:
        id: jqlang.jq
        source: winget
"@
Write-Text (Join-Path $src 'hermitcrab.yaml') @'
items:
  - id: .testrc
    kind: dotfile
    path: ~/.testrc
    note: Shell aliases shared with the Macs.
  - id: caps-to-escape
    kind: setting
    check: if (Test-Path (Join-Path $env:USERPROFILE 'caps-done')) { exit 0 } else { exit 1 }
    apply: .chezmoiscripts/run_onchange_caps-to-escape.ps1
    note: Caps Lock sends Escape, for vim.
  - id: jqlang.jq
    kind: package
    backend: winget
    note: JSON on the command line.
  - id: 1password-signin
    kind: manual
    note: Sign in to 1Password and turn on the SSH agent.
'@

$saved = @{ USERPROFILE = $env:USERPROFILE; HOME = $env:HOME }
try {
    $env:USERPROFILE = $home_
    $env:HOME = $home_
    & chezmoi --no-tty apply | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'chezmoi apply failed' }
}
finally {
    $env:USERPROFILE = $saved.USERPROFILE
    $env:HOME = $saved.HOME
}

# Drift: edit one dotfile, delete another, and leave the setting's marker missing.
Write-Text (Join-Path $home_ '.testrc') "export EDITOR=nvim`nalias ll='ls -la'`n"
Remove-Item (Join-Path $home_ '.config\wezterm\wezterm.lua')

$home_
