# End-to-end test of the Windows one-line installer (install/install.ps1), from a win-x64 or win-arm64 publish folder.
# It packs the folder as the release workflow does (hermitcrab-<rid>.zip with LICENSE, and SHA256SUMS), then installs
# it from a file: release base into throwaway folders, and checks:
#   1. Through iex, as `irm | iex` runs it, in each PowerShell there is (Windows PowerShell 5.1, PowerShell 7):
#      exit 0, exactly the release's files, the version, the user's PATH gaining the folder once with the
#      %VARIABLE% already in it left unexpanded.
#   2. Again while that hermitcrab.exe is running: the upgrade goes through, the running file is moved aside to .old;
#      a second upgrade, the .old still in use, goes through too; and the next run, once it has stopped, removes
#      every .old.
#   3. As a file with HERMITCRAB_NO_MODIFY_PATH=1: exit 0 and the user's PATH untouched.
#   4. Failures: a checksum that doesn't match and a release with no archive for this PC exit 1 and install nothing;
#      through iex, the session goes on (no `exit`) with $LASTEXITCODE 1.
#   5. Parameters, in each PowerShell: the -Preview line, & ([scriptblock]::Create(...)) -Preview, installs and leaves
#      nothing in the session; -File install.ps1 -Version 1.2.3 runs. -Bogus, and -Preview with -Version, are refused
#      both ways (exit 1, or $LASTEXITCODE 1 with the session going on), and -Version with no value as a file, with
#      nothing installed. Through iex (1), nothing is left in the session either.
#   6. This window's PATH after setup, in each PowerShell, with a stand-in hermitcrab.exe whose `setup` adds a folder to
#      the user's PATH in the registry, as WinGet does, and exits 3: through iex the window has the folder afterwards,
#      once, after its own entries, which are all still there in the same order, and the exit code is still 3. As a file
#      it exits 3 too. With HERMITCRAB_SETUP=0, hermitcrab isn't run and the window doesn't take what the registry has.
# It changes the user's PATH in the registry while it runs and puts it back, kind and all, at the end.
#
# Needs: Windows, a publish folder (dotnet publish src/HermitCrab.Cli -c Release -r win-x64).
# Usage: pwsh tests/e2e/install-windows.ps1 -Publish <publish folder> [-Installer install/install.ps1]
#        (exit 0 pass, 1 fail)
param(
    [Parameter(Mandatory)] [string] $Publish,
    [string] $Installer = (Join-Path $PSScriptRoot '..\..\install\install.ps1')
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$failures = 0
function Pass([string] $text) { Write-Host "PASS: $text" }
function Fail([string] $text) { Write-Host "FAIL: $text" -ForegroundColor Red; $script:failures++ }
function Check([bool] $ok, [string] $text) { if ($ok) { Pass $text } else { Fail $text } }

$Publish = (Resolve-Path -LiteralPath $Publish).ProviderPath
$Installer = (Resolve-Path -LiteralPath $Installer).ProviderPath
$license = Join-Path $PSScriptRoot '..\..\LICENSE'
$arch = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
$rid = @{ AMD64 = 'win-x64'; ARM64 = 'win-arm64' }[$arch]
if (-not $rid) { throw "No release for a $arch PC." }

# The installer picks the archive by this PC's processor, so the publish must be built for it: a win-x64 exe packed as
# win-arm64 would still run on an Arm64 PC, under emulation, and pass every check while testing the wrong archive.
function Get-PeMachine([string] $path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $reader = New-Object IO.BinaryReader $stream
        $stream.Position = 0x3C
        $stream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550) { return 'not a PE file' }
        switch ($reader.ReadUInt16()) { 0x8664 { 'x64' } 0xAA64 { 'arm64' } default { '0x{0:X4}' -f $_ } }
    } finally { $stream.Dispose() }
}
$built = Get-PeMachine (Join-Path $Publish 'hermitcrab.exe')
if ("win-$built" -ne $rid) { throw "$Publish holds a $built hermitcrab.exe, but this PC installs ${rid}: publish -r $rid." }
$expectedVersion = "$(& (Join-Path $Publish 'hermitcrab.exe') --version)"
Write-Host "Publish: $Publish ($expectedVersion), packed as $rid"

$root = Join-Path ([IO.Path]::GetTempPath()) "hc-install-test-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
$release = Join-Path $root 'release'
New-Item -ItemType Directory -Path $release | Out-Null
$base = ([Uri] $release).AbsoluteUri

# The archive, as release.yml's build-windows job makes it.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$stage = Join-Path $root 'stage'
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -Recurse (Join-Path $Publish '*') $stage
Copy-Item -LiteralPath $license $stage
$zip = Join-Path $release "hermitcrab-$rid.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
$sums = "$((Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant())  hermitcrab-$rid.zip`n"
[IO.File]::WriteAllText((Join-Path $release 'SHA256SUMS'), $sums)
$released = @('arm64\OpenConsole.exe', 'conpty.dll', 'hermitcrab.exe', 'LICENSE', 'x64\OpenConsole.exe') | Sort-Object

# The user's PATH as the registry holds it, to put back at the end; a %VARIABLE% entry is added to see it survives.
$envKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
$hadPath = $envKey.GetValueNames() -contains 'Path'
$savedPath = $envKey.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
$savedKind = if ($hadPath) { $envKey.GetValueKind('Path') } else { $null }
$sentinel = '%HERMITCRAB_TEST_SENTINEL%\bin'
$startPath = if ($savedPath) { "$($savedPath.TrimEnd(';'));$sentinel" } else { $sentinel }
$envKey.SetValue('Path', $startPath, [Microsoft.Win32.RegistryValueKind]::ExpandString)
function Get-UserPath { $envKey.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }

$shells = @('powershell') + @(if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' })

# Runs the installer in a new PowerShell with these environment variables: through iex (as `irm | iex` does), as a
# script block with arguments (as the -Preview line does) or as a file with arguments. Returns its exit code and output.
function Invoke-Installer([string] $shell, [hashtable] $vars, [switch] $AsFile, [switch] $ScriptBlock, [string[]] $Arguments = @(), [string] $PathFile) {
    $all = @{
        HERMITCRAB_RELEASE_BASE = $base; HERMITCRAB_SETUP = '0'; HERMITCRAB_INSTALL_DIR = $null
        HERMITCRAB_NO_MODIFY_PATH = $null; HERMITCRAB_VERSION = $null; HERMITCRAB_SETUP_ARGS = $null; HERMITCRAB_TEST_ADD_PATH = $null
    }
    foreach ($k in $vars.Keys) { $all[$k] = $vars[$k] }
    $saved = @{}
    foreach ($k in $all.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $all[$k]) }
    try {
        # Windows PowerShell makes a child's stderr, with 2>&1, a terminating error under Stop.
        $ErrorActionPreference = 'Continue'
        if ($AsFile) {
            $out = & $shell -NoProfile -ExecutionPolicy Bypass -File $Installer @Arguments 2>&1
        } else {
            # "alive" shows the session went on past the installer, which must never `exit` under iex; "left", what the
            # session has of the parameters' variables, and its own $Version. No double quotes: Windows PowerShell
            # doesn't escape them for the new PowerShell's command line.
            $run = if ($ScriptBlock) { "& ([scriptblock]::Create((Get-Content -Raw -LiteralPath '$Installer'))) $($Arguments -join ' ')" }
            else { "Get-Content -Raw -LiteralPath '$Installer' | Invoke-Expression" }
            $left = "'left=[' + (@(Get-Variable -Name HermitCrabPreview, HermitCrabVersion -ErrorAction Ignore | ForEach-Object Name) -join ',') + '] version=[' + `$Version + ']'"
            # With -PathFile, the window's PATH before and after, written to <PathFile>.before and <PathFile>.after.
            if ($PathFile) { $run = "[IO.File]::WriteAllText('$PathFile.before', `$env:Path); $run; [IO.File]::WriteAllText('$PathFile.after', `$env:Path)" }
            $command = "`$Version = 'mine'; $run; 'session alive'; $left; exit `$LASTEXITCODE"
            $out = & $shell -NoProfile -ExecutionPolicy Bypass -Command $command 2>&1
        }
        return @{ Code = $LASTEXITCODE; Out = ($out | Out-String) }
    } finally {
        $ErrorActionPreference = 'Stop'
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
    }
}

function Get-Installed([string] $dir) {
    @(Get-ChildItem -LiteralPath $dir -Recurse -File -Name | Where-Object { $_ -notlike '*.old*' } | Sort-Object)
}

try {
    foreach ($shell in $shells) {
        $dir = Join-Path $root "install-$shell"
        $envKey.SetValue('Path', $startPath, [Microsoft.Win32.RegistryValueKind]::ExpandString)

        Write-Host "== 1. $shell, through iex"
        $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir }
        Write-Host $r.Out
        Check ($r.Code -eq 0) "$shell installer exited 0 (got $($r.Code))"
        Check ($r.Out -match 'session alive') "$shell session went on after iex"
        Check ($r.Out -match 'left=\[\] version=\[mine\]') "$shell, iex: nothing left in the session, its own `$Version untouched"
        $files = Get-Installed $dir
        Check (($files -join ',') -eq ($released -join ',')) "installed exactly the release's files ($($files -join ', '))"
        $bin = Join-Path $dir 'hermitcrab.exe'
        $version = "$(& $bin --version 2>&1)"
        Check ($version -eq $expectedVersion) "installed hermitcrab says $version"
        $userPath = Get-UserPath
        $entries = @($userPath -split ';' | Where-Object { $_.TrimEnd('\') -eq $dir })
        Check ($entries.Count -eq 1) "user PATH has $dir once (has it $($entries.Count) times)"
        Check ($userPath.Contains($sentinel)) "user PATH kept $sentinel unexpanded"
        Check ($envKey.GetValueKind('Path') -eq [Microsoft.Win32.RegistryValueKind]::ExpandString) "user PATH is still REG_EXPAND_SZ"

        Write-Host "== 2. $shell, again while hermitcrab.exe runs"
        # The TUI in a console of its own keeps the exe running. Should it quit at once, an open handle stands in for
        # it, which only goes part of the way: renaming needs it to share delete access, and with that a delete goes
        # through too, where a running image's can't. So the check that a .old in use stays is skipped then.
        $running = Start-Process -FilePath $bin -WindowStyle Hidden -PassThru
        Start-Sleep -Seconds 2
        # hermitcrab.exe runs its screen in a second hermitcrab.exe, which holds the file too: every one from $bin,
        # found before an upgrade moves it aside, is stopped at the end.
        $fromBin = @(Get-Process -Name hermitcrab -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $bin })
        $lock = $null
        if ($running.HasExited) {
            Write-Host "hermitcrab.exe exited with $($running.ExitCode) in its own console; holding its file instead."
            $lock = [IO.File]::Open($bin, 'Open', 'Read', [IO.FileShare]::Read -bor [IO.FileShare]::Delete)
        }
        try {
            $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir }
            Write-Host $r.Out
            Check ($r.Code -eq 0) "upgrade over a running hermitcrab.exe exited 0 (got $($r.Code))"
            Check ("$(& $bin --version 2>&1)" -eq $expectedVersion) "the new hermitcrab.exe runs"
            Check (Test-Path -LiteralPath "$bin.old") "the running file was moved aside to hermitcrab.exe.old"
            $entries = @((Get-UserPath) -split ';' | Where-Object { $_.TrimEnd('\') -eq $dir })
            Check ($entries.Count -eq 1) "user PATH still has $dir once"
            # The same hermitcrab still running, so its .old is in use and can't be replaced.
            $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir }
            Write-Host $r.Out
            Check ($r.Code -eq 0) "a second upgrade, hermitcrab.exe.old still in use, exited 0 (got $($r.Code))"
            Check ("$(& $bin --version 2>&1)" -eq $expectedVersion) "the newest hermitcrab.exe runs"
            if ($lock) {
                Write-Host 'SKIP: hermitcrab.exe.old, still in use, is still there (an open handle can be deleted through)'
            } else {
                Check (Test-Path -LiteralPath "$bin.old") "hermitcrab.exe.old, still in use, is still there"
            }
        } finally {
            if ($lock) { $lock.Dispose() }
            foreach ($p in @($running) + $fromBin) {
                if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
            }
            foreach ($p in @($running) + $fromBin) { $p.WaitForExit() }
        }
        $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir }
        Check ($r.Code -eq 0) "a run once it has stopped exited 0"
        $left = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Name | Where-Object { $_ -like '*.old*' })
        Check ($left.Count -eq 0) "and removed every .old, none in use now (left: $($left -join ', '))"
        Check (((Get-Installed $dir) -join ',') -eq ($released -join ',')) "the folder holds exactly the release's files"
    }

    $shell = $shells[-1]
    Write-Host "== 3. $shell, as a file, HERMITCRAB_NO_MODIFY_PATH=1"
    $envKey.SetValue('Path', $startPath, [Microsoft.Win32.RegistryValueKind]::ExpandString)
    $dir = Join-Path $root 'install-no-path'
    $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_NO_MODIFY_PATH = '1' } -AsFile
    Write-Host $r.Out
    Check ($r.Code -eq 0) "exited 0 (got $($r.Code))"
    Check ((Get-UserPath) -eq $startPath) "user PATH untouched"
    Check (Test-Path -LiteralPath (Join-Path $dir 'hermitcrab.exe')) "hermitcrab.exe installed"

    Write-Host "== 4. Failures"
    $bad = Join-Path $root 'release-bad'
    New-Item -ItemType Directory -Path $bad | Out-Null
    Copy-Item -LiteralPath $zip $bad
    [IO.File]::WriteAllText((Join-Path $bad 'SHA256SUMS'), "$('0' * 64)  hermitcrab-$rid.zip`n")
    $badBase = ([Uri] $bad).AbsoluteUri
    $dir = Join-Path $root 'install-bad'
    foreach ($s in $shells) {
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_RELEASE_BASE = $badBase }
        Check ($r.Code -eq 1 -and $r.Out -match "doesn't match the release's SHA256SUMS") "$s, iex: a bad checksum exits 1 and says so (got $($r.Code))"
        Check ($r.Out -match 'session alive') "$s, iex: the session went on after the failure"
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_RELEASE_BASE = $badBase } -AsFile
        Check ($r.Code -eq 1) "$s, as a file: a bad checksum exits 1 (got $($r.Code))"
    }
    Check (-not (Test-Path -LiteralPath $dir)) "nothing was installed from a bad checksum"
    Remove-Item -LiteralPath (Join-Path $bad "hermitcrab-$rid.zip")
    $r = Invoke-Installer $shell @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_RELEASE_BASE = $badBase } -AsFile
    Check ($r.Code -eq 1 -and $r.Out -match "there's no hermitcrab-$rid.zip") "a release without this PC's archive exits 1 and says so (got $($r.Code))"

    # The release base wins over -Preview and -Version, so these install the publish: what they show is that the
    # parameters reach the installer each way, and that the -Preview line leaves the session as it found it.
    Write-Host "== 5. Parameters"
    foreach ($s in $shells) {
        $dir = Join-Path $root "install-params-$s"
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_NO_MODIFY_PATH = '1' } -ScriptBlock -Arguments '-Preview'
        Write-Host $r.Out
        Check ($r.Code -eq 0 -and $r.Out -match 'session alive') "$s, the -Preview line: exits 0, the session goes on (got $($r.Code))"
        Check ($r.Out -match 'left=\[\] version=\[mine\]') "$s, the -Preview line: nothing left in the session, its own `$Version untouched"
        Check (((Get-Installed $dir) -join ',') -eq ($released -join ',')) "$s, the -Preview line: installed the release's files"
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_NO_MODIFY_PATH = '1'; HERMITCRAB_VERSION = 'preview' } -AsFile -Arguments '-Version', '1.2.3'
        Check ($r.Code -eq 0) "$s, -File install.ps1 -Version 1.2.3: exits 0 (got $($r.Code))"

        $dir = Join-Path $root "install-refused-$s"
        foreach ($case in @(
                @{ Arguments = @('-Bogus'); Says = 'hermitcrab install: unknown parameter -Bogus. The parameters are -Preview and -Version VERSION.' },
                @{ Arguments = @('-Preview', '-Version', '1.2.3'); Says = "hermitcrab install: -Preview and -Version can't be used together." })) {
            $what = $case.Arguments -join ' '
            $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir } -AsFile -Arguments $case.Arguments
            Check ($r.Code -eq 1 -and $r.Out.Contains($case.Says)) "$s, -File install.ps1 ${what}: exits 1 and says so (got $($r.Code))"
            $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir } -ScriptBlock -Arguments $case.Arguments
            Check ($r.Code -eq 1 -and $r.Out.Contains($case.Says) -and $r.Out -match 'session alive') "$s, the line with ${what}: `$LASTEXITCODE 1, says so, the session goes on (got $($r.Code))"
        }
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir } -AsFile -Arguments '-Version'
        Check ($r.Code -ne 0 -and $r.Out -match "Missing an argument for parameter 'HermitCrabVersion'") "$s, -File install.ps1 -Version: refused (got $($r.Code))"
        Check (-not (Test-Path -LiteralPath $dir)) "$s, refused parameters: nothing installed"
    }

    Write-Host "== 6. This window's PATH after setup"
    # The release's files with a stand-in hermitcrab.exe, built by Windows PowerShell's Add-Type (PowerShell 7's can't
    # make an exe): --version answers, anything else adds HERMITCRAB_TEST_ADD_PATH to the user's PATH and exits 3.
    $standIn = Join-Path $root 'stand-in'
    $standInRelease = Join-Path $root 'release-stand-in'
    New-Item -ItemType Directory -Path $standIn, $standInRelease | Out-Null
    Copy-Item -Recurse (Join-Path $Publish '*') $standIn
    Remove-Item -LiteralPath (Join-Path $standIn 'hermitcrab.exe')
    $source = Join-Path $root 'stand-in.cs'
    [IO.File]::WriteAllText($source, @'
using System;
using Microsoft.Win32;

public static class StandIn
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--version")
        {
            Console.WriteLine("hermitcrab 0.0.0-stand-in");
            return 0;
        }

        using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment", true))
        {
            string path = (string)key.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames);
            key.SetValue("Path", path.TrimEnd(';') + ";" + Environment.GetEnvironmentVariable("HERMITCRAB_TEST_ADD_PATH"), RegistryValueKind.ExpandString);
        }

        return 3;
    }
}
'@)
    & powershell -NoProfile -Command "Add-Type -Path '$source' -OutputAssembly '$(Join-Path $standIn 'hermitcrab.exe')' -OutputType ConsoleApplication"
    if (-not (Test-Path -LiteralPath (Join-Path $standIn 'hermitcrab.exe'))) { throw "The stand-in hermitcrab.exe wasn't built." }
    $standInZip = Join-Path $standInRelease "hermitcrab-$rid.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($standIn, $standInZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    [IO.File]::WriteAllText((Join-Path $standInRelease 'SHA256SUMS'), "$((Get-FileHash -Algorithm SHA256 $standInZip).Hash.ToLowerInvariant())  hermitcrab-$rid.zip`n")
    $standInBase = ([Uri] $standInRelease).AbsoluteUri
    $added = Join-Path $root 'added-by-setup'

    function Get-Entries([string] $file) { @((Get-Content -Raw -LiteralPath $file) -split ';' | Where-Object { $_ }) }

    foreach ($s in $shells) {
        $envKey.SetValue('Path', $startPath, [Microsoft.Win32.RegistryValueKind]::ExpandString)
        $dir = Join-Path $root "install-window-$s"
        $pathFile = Join-Path $root "window-$s"
        $vars = @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_RELEASE_BASE = $standInBase; HERMITCRAB_SETUP = '1'; HERMITCRAB_TEST_ADD_PATH = $added }
        $r = Invoke-Installer $s $vars -PathFile $pathFile
        Write-Host $r.Out
        Check ($r.Code -eq 3 -and $r.Out -match 'session alive') "$s, iex: setup's exit code 3 is kept, the session goes on (got $($r.Code))"
        Check ((Get-UserPath).Contains($added)) "${s}: the stand-in added $added to the user's PATH"
        $before = Get-Entries "$pathFile.before"
        $after = Get-Entries "$pathFile.after"
        $times = @($after | Where-Object { $_.TrimEnd('\') -eq $added }).Count
        Check ($times -eq 1) "$s, iex: the window has $added once afterwards (has it $times times)"
        $kept = @($after | Where-Object { $before -contains $_ })
        Check (($kept -join ';') -eq ($before -join ';')) "$s, iex: the window's own entries are all there, in the same order"
        $last = [Array]::LastIndexOf($after, ($before | Select-Object -Last 1))
        Check ([Array]::IndexOf($after, $added) -gt $last) "$s, iex: $added comes after the window's own entries"

        # The registry already has the folder; hermitcrab isn't run, so the window doesn't take it.
        $r = Invoke-Installer $s @{ HERMITCRAB_INSTALL_DIR = $dir; HERMITCRAB_RELEASE_BASE = $standInBase; HERMITCRAB_SETUP = '0' } -PathFile $pathFile
        Check ($r.Code -eq 0) "$s, HERMITCRAB_SETUP=0: exits 0 (got $($r.Code))"
        Check (@(Get-Entries "$pathFile.after" | Where-Object { $_.TrimEnd('\') -eq $added }).Count -eq 0) "$s, HERMITCRAB_SETUP=0: the window doesn't take $added"

        $envKey.SetValue('Path', $startPath, [Microsoft.Win32.RegistryValueKind]::ExpandString)
        $r = Invoke-Installer $s $vars -AsFile
        Check ($r.Code -eq 3) "$s, as a file: setup's exit code 3 is kept (got $($r.Code))"
    }
} finally {
    if ($hadPath) { $envKey.SetValue('Path', $savedPath, $savedKind) } else { $envKey.DeleteValue('Path', $false) }
    $envKey.Dispose()
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures) { Write-Host "$failures check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.'
