namespace HermitCrab.Engine.Setup;

/// <summary>
/// How a generated Windows script finds a tool WinGet installs as a portable package. WinGet links such a tool into
/// <c>%LOCALAPPDATA%\Microsoft\WinGet\Links</c> when it can make a symlink there, which takes an administrator or
/// Developer Mode. Without either it puts the package's own folder (<c>…\WinGet\Packages\&lt;id&gt;_…\…</c>) on the user's
/// PATH in the registry instead, and a script started before that, as every script in one <c>chezmoi apply</c> is, doesn't
/// have it. <see cref="Function"/> reads PATH again from the registry, as a new shell would.
/// </summary>
internal static class WindowsScriptPath
{
    /// <summary><c>Add-RegistryPath</c>: the folders it's given first, then the script's own PATH, then the registry's
    /// Machine and User PATH with their <c>%VAR%</c> entries expanded, each folder once. A scope with no PATH (a new
    /// user's may have none) is skipped.</summary>
    public const string Function = """
        # WinGet puts a portable package's own folder on the user PATH in the registry when it can't link it into its
        # Links folder (no administrator, no Developer Mode). Read PATH again, as a new shell would.
        function Add-RegistryPath([string[]]$First) {
            $registry = foreach ($scope in 'Machine', 'User') {
                $value = [Environment]::GetEnvironmentVariable('Path', $scope)
                if ($value) { [Environment]::ExpandEnvironmentVariables($value) -split ';' }
            }
            $dirs = @()
            foreach ($dir in @($First) + @($env:PATH -split ';') + @($registry)) {
                if ($dir -and $dirs -notcontains $dir) { $dirs += $dir }
            }
            $env:PATH = $dirs -join ';'
        }
        """;
}
