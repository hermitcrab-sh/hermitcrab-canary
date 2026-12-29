# `hermitcrab exclude` against the real Windows Search, on a Windows VM (it changes the search rules, though only for
# folders it makes, and takes them off again). Run it as an ordinary user, and as an administrator:
#   a folder goes on, a search stops finding its files, and it comes off again;
#   as an administrator, the script also restarts Windows Search, which is what makes it index the folder again;
#   a folder inside an excluded one, a link to it, a file, a folder that isn't there and a wrong call exit as documented.
# Windows Search must be running. On Windows Server: Install-WindowsFeature Search-Service, then set the WSearch service to
# start automatically and start it. The searches prove nothing if it isn't indexing, so the script stops at the first.
# Usage: powershell -ExecutionPolicy Bypass -File windows-exclusions.ps1 -Exe <path to hermitcrab.exe>
param([Parameter(Mandatory)] [string] $Exe)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path

$word = "hcexclude$PID"
$top = Join-Path $env:USERPROFILE "hc-exclude-$PID"
$work = Join-Path $top 'Work 100% #1'
$other = Join-Path $top 'Other'
$script:failed = 0
New-Item -ItemType Directory -Force "$work\sub", $other | Out-Null
New-Item -ItemType Junction -Path "$top\link" -Target $work | Out-Null
Set-Content "$work\$word-work.txt" $word
Set-Content "$other\$word-other.txt" $word

function Say($ok, $what) { if ($ok) { "PASS $what" } else { "FAIL $what"; $script:failed = 1 } }

# Started directly: PowerShell 5 makes errors of a program's stderr, and cmd reads the % in a folder's name.
function Run([string[]] $words) {
    $start = New-Object Diagnostics.ProcessStartInfo $Exe, ('exclude ' + (($words | ForEach-Object { "`"$_`"" }) -join ' '))
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    $script:out = ($process.StandardOutput.ReadToEnd() + $process.StandardError.ReadToEnd()).Trim()
    $process.WaitForExit()
    $script:code = $process.ExitCode
}

function Exits($want, $what, [string[]] $words) {
    Run $words
    Say ($script:code -eq $want -and $script:out) "$what (exit $($script:code), wanted $want): $($script:out)"
}

function Found {
    $connection = New-Object System.Data.OleDb.OleDbConnection 'Provider=Search.CollatorDSO;Extended Properties="Application=Windows"'
    $connection.Open()
    try {
        $command = $connection.CreateCommand()
        $command.CommandText = "SELECT System.ItemName FROM SystemIndex WHERE System.FileName LIKE '$word%'"
        $reader = $command.ExecuteReader()
        while ($reader.Read()) { $reader.GetValue(0) }
    }
    finally { $connection.Close() }
}

# Windows Search finds exactly these files within 60 seconds.
function Finds([string[]] $names, $what) {
    $want = ($names | Sort-Object) -join ' '
    for ($try = 0; $try -lt 30; $try++) {
        # The query fails while the service restarts.
        $got = try { (@(Found) | Sort-Object) -join ' ' } catch { "$_" }
        if ($got -eq $want) { break }
        Start-Sleep 2
    }
    Say ($got -eq $want) "$what`: Windows Search finds [$got]"
}

try {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    "elevated: $admin"
    Finds "$word-work.txt", "$word-other.txt" 'before'
    if ($script:failed) { Get-Service WSearch | Out-String; exit 1 }

    Exits 1 'check before' 'check', $work
    Exits 0 'add' 'add', $work
    Say ($script:out -match 'backups on Windows yet') 'it says backups are not done'
    Exits 0 'check after' 'check', '--search', $work
    Say ($script:out -notmatch 'backups') 'and does not with --search'
    Exits 0 'a folder inside it' 'check', "$work\sub"
    Exits 0 'a link to it' 'check', "$top\link"
    Exits 0 'in another case, with a slash' 'check', ($work.ToUpperInvariant().Replace('\', '/') + '/')
    Exits 1 'the folder beside it' 'check', $other
    Exits 0 'add again' 'add', $work
    Exits 0 'list' 'list'
    Say (@($script:out -split "`r?`n" | Where-Object { $_ -eq $work }).Count -eq 1) 'it is on the list once'
    $few = ($script:out -split "`n").Count
    Exits 0 'list --all' 'list', '--all'
    Say (($script:out -split "`n").Count -gt $few) "--all shows more: $($script:out)"
    Finds @("$word-other.txt") 'excluded'

    Exits 1 'remove from the folder inside it' 'remove', "$work\sub"
    Exits 0 'remove, through the link' 'remove', "$top\link"
    Say ($script:out -match 'until Windows restarts') 'it says the files may stay out'
    Exits 1 'check after remove' 'check', $work
    Exits 0 'list after remove' 'list'
    Say (-not $script:out.Contains($work)) 'it is off the list'
    if ($admin) {
        Restart-Service WSearch -Force
        Finds "$word-other.txt" 'the service restarted'
        (Get-Item "$work\$word-work.txt").LastWriteTime = Get-Date
        Set-Content "$work\$word-new.txt" $word
        Finds "$word-work.txt", "$word-other.txt", "$word-new.txt" 'then a file changed and a new one'
    }
    else { 'SKIP the files coming back: only an administrator can restart Windows Search' }

    Exits 0 'somewhere Windows Search does not index' 'check', $env:windir
    Exits 1 'and it cannot be put back' 'remove', $env:windir
    Exits 1 'a folder that is not there' 'add', "$top\nope"
    Exits 1 'a file' 'add', "$other\$word-other.txt"
    Exits 2 'backups' 'add', '--backup', $work
    Exits 2 'a wrong call' @('add')
    Exits 2 'a wrong flag' 'check', '--serach', $work
}
finally {
    Run 'remove', '--search', $work
    [IO.Directory]::Delete("$top\link")
    Remove-Item -Recurse -Force $top
}

exit $script:failed
