#!/usr/bin/env pwsh
# Windows Server VM smoke test of reg.exe with the same RunAs verb and registry view as WindowsMachineRegistry.
# An already elevated test account exercises the writes without an interactive consent dialog.
#Requires -Version 7
#Requires -RunAsAdministrator
param([switch] $DisposableVM)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not $DisposableVM) { throw 'Run only on a disposable Windows VM with -DisposableVM.' }

function Set-MachineValue($key, $name, $value) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path ([Environment]::SystemDirectory) 'reg.exe'))
    $start.WorkingDirectory = [Environment]::SystemDirectory
    $start.UseShellExecute = $true
    $start.Verb = 'runas'
    $arguments = if ($null -eq $value) {
        'delete', "HKLM\$key", '/v', $name, '/f', '/reg:64'
    } else {
        'add', "HKLM\$key", '/v', $name, '/t', 'REG_DWORD', '/d', "$value", '/f', '/reg:64'
    }
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Failed to change $name, exit $($process.ExitCode)" }
    } finally {
        $process.Dispose()
    }
}

function Test-MachineSetting($key, $name, $on) {
    $path = "HKLM:\$key"
    $original = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
    $before = if ($original) { $original.GetValue($name) }
    if ($null -ne $before -and ($before -notin 0, 1 -or $original.GetValueKind($name) -ne 'DWord')) {
        throw "Unexpected initial value of $name"
    }
    try {
        foreach ($value in @($on, (1 - $on))) {
            Set-MachineValue $key $name $value
            $actual = Get-Item -LiteralPath $path
            if ($actual.GetValueKind($name) -ne 'DWord' -or $actual.GetValue($name) -ne $value) {
                throw "Unexpected result for $name"
            }
            & pwsh -NoProfile -NonInteractive -Command "exit [int](-not ((Get-ItemProperty '$path' -ErrorAction SilentlyContinue).'$name' -eq $value))"
            if ($LASTEXITCODE -ne 0) { throw "Read failed for $name" }
        }
    } finally {
        if ((Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue).$name -ne $before) {
            Set-MachineValue $key $name $before
        }
        if ((Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue).$name -ne $before) {
            throw "Restore failed for $name"
        }
    }
    "PASS $name on, off and restore"
}

Test-MachineSetting 'SYSTEM\CurrentControlSet\Control\FileSystem' 'LongPathsEnabled' 1
Test-MachineSetting 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'VerboseStatus' 1
Test-MachineSetting 'SOFTWARE\Policies\Microsoft\Windows\System' 'DisableAcrylicBackgroundOnLogon' 0
