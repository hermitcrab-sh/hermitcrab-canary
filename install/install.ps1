# Installs HermitCrab on Windows, with nothing but what Windows has (Windows PowerShell 5.1 or PowerShell 7):
#
#   irm https://hermitcrab.sh/install.ps1 | iex
#
# or, for the newest preview build, an untested build from before a release:
#
#   irm https://hermitcrab.sh/preview.ps1 | iex
#
# which runs the longer form, `& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Preview`.
#
# It downloads the archive for this PC (hermitcrab-win-x64.zip or hermitcrab-win-arm64.zip) from HermitCrab's GitHub
# Releases, checks it against the release's SHA256SUMS, puts hermitcrab.exe and the ConPTY files beside it in
# %LOCALAPPDATA%\Programs\HermitCrab, adds that folder to the user's PATH if it isn't on it, and offers to set the PC up
# (opening HermitCrab, or `hermitcrab setup` with HERMITCRAB_SETUP_ARGS). Running it again upgrades in place, even
# while hermitcrab is running. See docs/installing.md.
#
# Parameters, given as above or after -File install.ps1:
#   -Preview                   install the newest preview build instead of the latest release
#   -Version VERSION           install this version (1.2.3, or v1.2.3) instead of the latest release
#
# Environment:
#   HERMITCRAB_VERSION         a version to install, as -Version, or preview, as -Preview; a parameter wins over it. A
#                              variable set in the session stays set; the installer says how to clear it when it
#                              installs a preview
#   HERMITCRAB_INSTALL_DIR     the folder for hermitcrab.exe and its files (default %LOCALAPPDATA%\Programs\HermitCrab)
#   HERMITCRAB_SETUP           1: run `hermitcrab setup` without asking; 0: don't offer to set the PC up
#   HERMITCRAB_SETUP_ARGS      arguments for `hermitcrab setup`, e.g. the spec repo to clone; without them, a yes
#                              opens HermitCrab, whose first run asks for the repo
#   HERMITCRAB_NO_MODIFY_PATH  1: don't change the user's PATH
#   HERMITCRAB_RELEASE_BASE    for testing: a folder URL (http:, https: or file:) holding the archives and SHA256SUMS
#                              directly, used instead of GitHub; -Preview, -Version and HERMITCRAB_VERSION are then
#                              ignored
#
# Everything is inside one script block, run on the last line: `iex` and [scriptblock]::Create parse the whole download
# first, so one cut short runs nothing, and nothing it defines is left behind in the session. It never calls `exit`
# when run from a prompt, through `iex` or the -Preview line, which would close the window; run as a file
# (powershell -ExecutionPolicy Bypass -File install.ps1) it exits non-zero on failure.

# `iex` runs this in the session's own scope, where a parameter's variable would replace the user's variable of that
# name: so these have names of their own, and the block below removes them before anything else.
param([Alias('Preview')] [switch] $HermitCrabPreview, [Alias('Version')] [string] $HermitCrabVersion)

& {
    Set-StrictMode -Version 3.0
    $ErrorActionPreference = 'Stop'
    # Windows PowerShell's progress bar makes Invoke-WebRequest and Expand-Archive many times slower.
    $ProgressPreference = 'SilentlyContinue'

    # The parameters, and whatever else was given (which is refused), from the scope this script was run in. -Version
    # given an empty value is refused too, so it's told apart from no -Version.
    $bound = Get-Variable -Name PSBoundParameters -Scope 1 -ValueOnly -ErrorAction Ignore
    $option = @{
        Preview = [bool] (Get-Variable -Name HermitCrabPreview -Scope 1 -ValueOnly -ErrorAction Ignore)
        Version = "$(Get-Variable -Name HermitCrabVersion -Scope 1 -ValueOnly -ErrorAction Ignore)"
        VersionGiven = $bound -is [Collections.IDictionary] -and @($bound.Keys) -contains 'HermitCrabVersion'
        Unknown = @(foreach ($given in (Get-Variable -Name args -Scope 1 -ValueOnly -ErrorAction Ignore)) { $given })
    }
    Remove-Variable -Name HermitCrabPreview, HermitCrabVersion -Scope 1 -ErrorAction Ignore

    $releases = 'https://github.com/hermitcrab-sh/hermitcrab/releases'
    # Empty when iex or the -Preview line runs it from a prompt; the script's path when it runs as a file (or the
    # calling script's, when a script runs it one of those ways, which then stops that script on a failure too).
    $runAsFile = [bool] $PSCommandPath
    # The exit code, kept here rather than returned: a function's output is captured by whatever assigns it, and that
    # would capture hermitcrab's own screen too.
    $state = @{ Code = 0 }
    $prefix = 'hermitcrab install: '

    function Say([string] $text) { Write-Host $text }

    # A failure the user can act on; caught at the bottom, which prints it and stops.
    function Fail([string] $text) { throw "$prefix$text" }

    function Get-HostOf([string] $url) { ([Uri] $url).Authority }

    # Downloads $url to $file. Returns $false when it isn't there; fails saying why otherwise.
    function Get-Download([string] $url, [string] $file, [string[]] $schemes) {
        $uri = [Uri] $url
        if ($schemes -notcontains $uri.Scheme) { Fail "won't download ${url}: only $($schemes -join ', ') is allowed." }
        if ($uri.Scheme -eq 'file') {
            if (-not (Test-Path -LiteralPath $uri.LocalPath -PathType Leaf)) { return $false }
            try { Copy-Item -LiteralPath $uri.LocalPath -Destination $file }
            catch { Fail "couldn't read ${url}: $($_.Exception.Message)" }
            return $true
        }
        try {
            $response = Invoke-WebRequest -Uri $url -OutFile $file -PassThru -UseBasicParsing -TimeoutSec 120
        } catch {
            $status = $null
            $err = $_.Exception
            if ($err.PSObject.Properties['Response'] -and $err.Response) { $status = [int] $err.Response.StatusCode }
            if ($status -eq 404) { return $false }
            if ($status) { Fail "$(Get-HostOf $url) answered HTTP $status for $url." }
            Fail "couldn't reach $(Get-HostOf $url): $($err.Message) Check the network connection."
        }
        # GitHub redirects a download to its storage; it must not have been redirected off https. Windows PowerShell
        # gives the final address as ResponseUri, PowerShell 7 as the request it ended with.
        $base = $response.BaseResponse
        $final = $null
        if ($base.PSObject.Properties['ResponseUri']) { $final = $base.ResponseUri }
        elseif ($base.PSObject.Properties['RequestMessage']) { $final = $base.RequestMessage.RequestUri }
        if ($final -and $schemes -notcontains $final.Scheme) { Fail "$url was redirected to $final, which isn't allowed." }
        return $true
    }

    # The processor Windows itself runs on. The process's own PROCESSOR_ARCHITECTURE says AMD64 in an x64 PowerShell
    # emulated on Arm64; the system's value in the registry doesn't.
    function Get-Rid {
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
            Fail "this installer is for Windows. On a Mac: curl -fsSL https://hermitcrab.sh/install.sh | sh"
        }
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        $arch = (Get-ItemProperty -LiteralPath $key -Name PROCESSOR_ARCHITECTURE).PROCESSOR_ARCHITECTURE
        switch ($arch) {
            'AMD64' { 'win-x64' }
            'ARM64' { 'win-arm64' }
            default { Fail "this PC's $arch processor isn't supported; HermitCrab needs 64-bit Windows (x64 or Arm64)." }
        }
    }

    function Get-PathEntries([string] $value) {
        @($value -split ';' | Where-Object { $_ } | ForEach-Object {
                [Environment]::ExpandEnvironmentVariables($_).TrimEnd('\')
            })
    }

    # Adds $dir to the user's PATH, as Windows keeps it in the registry: the value is read and written unexpanded, so
    # the user's own %VARIABLES% in it stay as they are, and with its own kind (REG_EXPAND_SZ or REG_SZ).
    function Add-ToPath([string] $dir) {
        $here = $dir.TrimEnd('\')
        if ((Get-PathEntries $env:Path) -notcontains $here) { $env:Path = "$dir;$env:Path" }
        $environment = Get-Item -LiteralPath 'HKCU:\Environment'
        $current = $environment.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ((Get-PathEntries $current) -contains $here) {
            Say "$dir is on PATH already."
            return
        }
        if ($env:HERMITCRAB_NO_MODIFY_PATH -eq '1') {
            Say "$dir isn't on the user's PATH. To use hermitcrab by name in a new terminal, add it in Settings > System > About > Advanced system settings > Environment Variables."
            return
        }
        $kind = [Microsoft.Win32.RegistryValueKind]::ExpandString
        if ($environment.GetValueNames() -contains 'Path') { $kind = $environment.GetValueKind('Path') }
        $value = if ($current) { "$($current.TrimEnd(';'));$dir" } else { $dir }
        try {
            $writable = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
            try { $writable.SetValue('Path', $value, $kind) } finally { $writable.Dispose() }
        } catch { Fail "hermitcrab is installed, but the user's PATH couldn't be changed to add ${dir}: $($_.Exception.Message)" }
        # Setting a variable through .NET tells Explorer the environment changed, so terminals opened from now on see
        # the new PATH. This one is set and removed only for that.
        [Environment]::SetEnvironmentVariable('HERMITCRAB_INSTALLER', '1', 'User')
        [Environment]::SetEnvironmentVariable('HERMITCRAB_INSTALLER', $null, 'User')
        Say "Added $dir to the user's PATH. This window has it now; so will new terminals."
    }

    # What hermitcrab installed (git, chezmoi) is on the PATH in the registry, where WinGet puts it, and hermitcrab can't
    # change this window's: the folders this window doesn't have go at the end of it, expanded. Nothing is removed or
    # reordered, the registry isn't written, and a PATH that can't be read leaves the window as it was.
    function Update-WindowPath {
        try {
            $have = @(Get-PathEntries $env:Path)
            $new = @()
            foreach ($scope in 'Machine', 'User') {
                foreach ($entry in Get-PathEntries ([Environment]::GetEnvironmentVariable('Path', $scope))) {
                    if ($have -notcontains $entry -and $new -notcontains $entry) { $new += $entry }
                }
            }
            if ($new.Count) { $env:Path = (@("$env:Path".TrimEnd(';')) + $new | Where-Object { $_ }) -join ';' }
        } catch { }
    }

    # Puts $from's files in $dir. A running hermitcrab.exe (or its conpty.dll, or OpenConsole.exe) can't be overwritten
    # or deleted on Windows, but it can be renamed: each file there is moved aside to .old first, then the new one moved
    # in. A .old still in use (an earlier upgrade's, its hermitcrab still running) can't be replaced either, so the
    # file goes to .old-<random> instead. Every .old that is no longer in use is removed afterwards; the rest go at the
    # next upgrade.
    function Install-Files([string] $from, [string] $dir) {
        # Names relative to $from (x64\OpenConsole.exe), whatever form the temporary folder's path takes.
        $files = @(Get-ChildItem -LiteralPath $from -Recurse -File -Name)
        foreach ($relative in $files) {
            $target = Join-Path $dir $relative
            $folder = Split-Path -Parent $target
            if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null }
            if (Test-Path -LiteralPath $target) {
                $aside = "$target.old"
                Remove-Item -LiteralPath $aside -Force -ErrorAction SilentlyContinue
                if (Test-Path -LiteralPath $aside) { $aside = "$target.old-$([Guid]::NewGuid().ToString('N').Substring(0, 8))" }
                Move-Item -LiteralPath $target -Destination $aside
            }
            Move-Item -LiteralPath (Join-Path $from $relative) -Destination $target
        }
        foreach ($relative in $files) {
            $target = Join-Path $dir $relative
            $leaf = Split-Path -Leaf $target
            # -like again after -Filter, which also matches Windows' short 8.3 names.
            Get-ChildItem -LiteralPath (Split-Path -Parent $target) -Filter "$leaf.old*" -File |
                Where-Object { $_.Name -like "$leaf.old*" } |
                Remove-Item -Force -ErrorAction SilentlyContinue
        }
    }

    # True when there's someone at the console to answer a question.
    function Test-Interactive {
        if (-not [Environment]::UserInteractive) { return $false }
        try { return -not [Console]::IsInputRedirected } catch { return $false }
    }

    function Invoke-Setup([string] $bin) {
        $arguments = @("$env:HERMITCRAB_SETUP_ARGS" -split '\s+' | Where-Object { $_ })
        switch ("$env:HERMITCRAB_SETUP") {
            '0' { return }
            '1' { }
            default {
                if (-not (Test-Interactive)) {
                    Say "Run 'hermitcrab' in a terminal to set this PC up."
                    return
                }
                $answer = Read-Host 'Set this PC up with HermitCrab now? [y/N]'
                if ($answer -notmatch '^(y|yes)$') {
                    Say "Run 'hermitcrab' when you're ready."
                    return
                }
                # With no repo named, HermitCrab itself does it: it checks its prerequisites, then its first run asks
                # for the spec repo. It runs in this console, which iex leaves free.
                if ($arguments.Count -eq 0) {
                    & $bin
                    $state.Code = $LASTEXITCODE
                    Update-WindowPath
                    return
                }
            }
        }
        Say ''
        & $bin setup @arguments
        $state.Code = $LASTEXITCODE
        Update-WindowPath
        if ($state.Code -ne 0) {
            Say "hermitcrab is installed; hermitcrab setup stopped with exit code $($state.Code)."
        }
    }

    function Install-HermitCrab {
        if ($option.Unknown.Count) { Fail "unknown parameter $($option.Unknown[0]). The parameters are -Preview and -Version VERSION." }
        if ($option.VersionGiven -and -not $option.Version) { Fail "-Version needs a version, e.g. -Version 1.2.3." }
        if ($option.Preview -and $option.VersionGiven) { Fail "-Preview and -Version can't be used together." }
        $version = "$env:HERMITCRAB_VERSION"
        if ($option.Preview) { $version = 'preview' } elseif ($option.Version) { $version = $option.Version }

        $target = Get-Rid
        if (-not $env:LOCALAPPDATA) { Fail "LOCALAPPDATA isn't set." }

        # Windows PowerShell 5.1 on an older .NET Framework may not offer TLS 1.2, which GitHub requires, unless asked.
        # A newer one uses the system's default (0), which already does, and TLS 1.3 too: adding Tls12 to that would
        # replace it with TLS 1.2 alone, so it's left alone. (Compared with 0: SystemDefault is no name before .NET 4.7.)
        $protocols = [Net.ServicePointManager]::SecurityProtocol
        if ([int] $protocols -ne 0 -and -not ($protocols -band [Net.SecurityProtocolType]::Tls12)) {
            [Net.ServicePointManager]::SecurityProtocol = $protocols -bor [Net.SecurityProtocolType]::Tls12
        }

        $asset = "hermitcrab-$target.zip"
        $version = $version -replace '^v', ''
        $schemes = @('https')
        $preview = $false
        if ($env:HERMITCRAB_RELEASE_BASE) {
            # Only a base given for testing may be plain http or a local folder.
            $base = $env:HERMITCRAB_RELEASE_BASE.TrimEnd('/')
            $schemes = @('https', 'http', 'file')
            $what = "HermitCrab from $base"
        } elseif ($version -eq 'preview') {
            # The rolling prerelease tagged preview, which each preview build replaces (docs/releasing.md).
            $base = "$releases/download/preview"
            $what = 'the newest HermitCrab preview build'
            $preview = $true
        } elseif ($version) {
            $base = "$releases/download/v$version"
            $what = "HermitCrab $version"
        } else {
            $base = "$releases/latest/download"
            $what = 'the latest HermitCrab'
        }

        # The line that installs the latest release, clearing HERMITCRAB_VERSION first when it's set in this window.
        $latestLine = 'irm https://hermitcrab.sh/install.ps1 | iex'
        if ($env:HERMITCRAB_VERSION) { $latestLine = "`$env:HERMITCRAB_VERSION = `$null; $latestLine" }

        $work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-$([Guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Path $work | Out-Null
        try {
            $missing = "there's no $asset in $base; see $releases for the releases there are."
            $mismatch = ''
            if ($preview) {
                $missing = "there's no preview build to install right now. To install the latest release instead: $latestLine"
                # Each preview build replaces the last; an install that catches the swap gets one file of each.
                $mismatch = ' A preview being replaced can do this: try again in a minute.'
            }
            Say "Downloading $what for $target..."
            if (-not (Get-Download "$base/SHA256SUMS" "$work\SHA256SUMS" $schemes)) { Fail $missing }
            if (-not (Get-Download "$base/$asset" "$work\$asset" $schemes)) { Fail $missing }

            # A line of SHA256SUMS is "<hash>  <name>", or "<hash> *<name>" from a tool in binary mode.
            $expected = $null
            foreach ($line in Get-Content -LiteralPath "$work\SHA256SUMS") {
                $fields = @($line -split '\s+' | Where-Object { $_ })
                if ($fields.Count -eq 2 -and ($fields[1] -eq $asset -or $fields[1] -eq "*$asset")) { $expected = $fields[0]; break }
            }
            if (-not $expected) { Fail "the release's SHA256SUMS has no line for $asset." }
            $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath "$work\$asset").Hash.ToLowerInvariant()
            if ($actual -ne $expected.ToLowerInvariant()) {
                Fail "$asset doesn't match the release's SHA256SUMS (expected $expected, got $actual). Nothing was installed.$mismatch"
            }

            $package = Join-Path $work 'package'
            try { Expand-Archive -LiteralPath "$work\$asset" -DestinationPath $package }
            catch { Fail "$asset didn't unpack: $($_.Exception.Message)" }
            # The exe, and the ConPTY its terminal pane needs; without these it would fall back, unannounced, to the
            # console host built into Windows.
            $hostArch = $target -replace '^win-', ''
            foreach ($required in 'hermitcrab.exe', 'conpty.dll', "$hostArch\OpenConsole.exe") {
                if (-not (Test-Path -LiteralPath (Join-Path $package $required) -PathType Leaf)) { Fail "$asset has no $required in it." }
            }

            $dir = if ($env:HERMITCRAB_INSTALL_DIR) { $env:HERMITCRAB_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Programs\HermitCrab' }
            try {
                New-Item -ItemType Directory -Force -Path $dir | Out-Null
                $dir = (Resolve-Path -LiteralPath $dir).ProviderPath
                Install-Files $package $dir
            } catch { Fail "couldn't write to ${dir}: $($_.Exception.Message)" }
        } finally {
            Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
        }

        $bin = Join-Path $dir 'hermitcrab.exe'
        $installed = "$(& $bin --version 2>&1)"
        if ($LASTEXITCODE -ne 0) { Fail "$bin was installed but doesn't run: $installed" }
        Say "Installed $installed to $bin"
        if ($preview) {
            Say "This is a preview build, not a release. To go back to the latest release: $latestLine"
        }
        Add-ToPath $dir
        Invoke-Setup $bin
    }

    # Not assigned, so hermitcrab, when setup runs it, draws on the console.
    try {
        Install-HermitCrab
    } catch {
        $message = $_.Exception.Message
        if (-not $message.StartsWith($prefix)) { $message = "$prefix$message" }
        Write-Host $message -ForegroundColor Red
        $state.Code = 1
    }
    $global:LASTEXITCODE = $state.Code
    if ($runAsFile -and $state.Code -ne 0) { exit $state.Code }
}
