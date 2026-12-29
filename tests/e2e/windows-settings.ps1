#!/usr/bin/env pwsh
# Only on a disposable Windows VM. This changes the real signed-in account's registry.
# Usage: pwsh tests/e2e/windows-settings.ps1 -DisposableVM
#Requires -Version 7
param([switch] $DisposableVM)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not $DisposableVM) { throw 'Run only on a disposable Windows VM with -DisposableVM.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Use a standard user.' }

$catalog = Get-Content -Raw (Join-Path $PSScriptRoot '..\..\src\HermitCrab.Engine\Library\library.json') | ConvertFrom-Json
$windows = @($catalog.settings | Where-Object os -eq windows)
$pairs = @($windows | Where-Object { $_.defaultChoice -and -not $_.byHand } | Group-Object { $_.undo.slot })
if ($pairs.Count -ne 28) { throw "Expected 28 settings, found $($pairs.Count)" }

# Exercise the same single PowerShell invocation as the picker, including the Windows command-line limit.
$batch = ($windows | ForEach-Object {
    if (-not $_.check.StartsWith('exit ')) { throw "Unexpected check for $($_.id)" }
    "if (0 -eq $($_.check.Substring(5))) { '$($_.id)' }"
}) -join [Environment]::NewLine

$checked = 0
foreach ($pair in $pairs) {
    $items = $pair.Group
    $entry = $items[0].undo.registry[0]
    $path = $entry.path
    $name = $entry.name
    if ($items.Count -notin (2, 3) -or $path -notlike 'HKCU:\Software\Microsoft\Windows\*') { throw "Unexpected setting $name" }
    $key = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
    $created = -not $key
    $before = if ($key) { $key.GetValue($name) }
    if ($null -ne $before -and $key.GetValueKind($name) -ne 'DWord') { throw "Unexpected existing type for $name" }
    try {
        foreach ($item in $items) {
            & ([scriptblock]::Create($item.set))
            $key = Get-Item -LiteralPath $path
            if ($key.GetValueKind($name) -ne 'DWord') { throw "Bad type for $name" }
            if ($item.choice -eq $item.defaultChoice -and $key.GetValue($name) -ne [int]$entry.original) {
                throw "Wrong fallback for $name"
            }
            & pwsh -NoProfile -NonInteractive -Command $item.check
            if ($LASTEXITCODE -ne 0) { throw "Check failed for $($item.id)" }
            $active = @(& pwsh -NoProfile -NonInteractive -OutputFormat Text -Command $batch)
            if ($LASTEXITCODE -ne 0 -or $item.id -notin $active -or @($items | Where-Object id -in $active).Count -ne 1) {
                throw "Picker failed for $($item.id)"
            }
            $checked++
        }
    } finally {
        if ($null -eq $before) {
            if ($null -ne (Get-ItemProperty -LiteralPath $path -Name $name -ErrorAction SilentlyContinue)) {
                Remove-ItemProperty -LiteralPath $path -Name $name
            }
        } else {
            Set-ItemProperty -LiteralPath $path -Name $name -Type DWord -Value $before
        }
        if ((Get-Item -LiteralPath $path).GetValue($name) -ne $before) { throw "Restore failed for $name" }
        # A key the set had to create, such as TaskbarDeveloperSettings on a fresh account, goes too once it's empty.
        $key = Get-Item -LiteralPath $path
        if ($created -and $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0) { Remove-Item -LiteralPath $path }
    }
    "PASS $name ($($items.choice -join ', ')), restored"
}
"PASS $checked choices, $($pairs.Count) settings as $($principal.Identity.Name)"
