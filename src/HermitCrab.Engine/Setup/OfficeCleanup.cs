using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>The profile selects a product group. Only this PC's exact Click-to-Run IDs reach ODT.</summary>
internal static class OfficeCleanup
{
    private const string Category = "Office · all accounts";
    private static readonly WindowsApp Suite = new(Category, "Microsoft 365 suite",
        ["O365HomePremRetail", "O365BusinessRetail", "O365BusinessEEANoTeamsRetail", "O365ProPlusRetail", "O365ProPlusEEANoTeamsRetail"],
        "All languages incl. English. Includes bundled OneNote. Sync notebooks. Close Office. Admin required.");
    private static readonly WindowsApp OneNote = new(Category, "OneNote desktop",
        ["OneNoteFreeRetail"], "Standalone, all languages incl. English. Sync notebooks. Close Office. Admin required.");

    internal static readonly IReadOnlyDictionary<string, WindowsApp> Groups = new Dictionary<string, WindowsApp>(StringComparer.OrdinalIgnoreCase)
    {
        ["office:microsoft-365"] = Suite,
        ["office:onenote"] = OneNote,
    };

    internal sealed record Inventory(bool Administrator, HashSet<string> Installed)
    {
        internal string[] Products(WindowsApp group) => [.. group.Names.Where(Installed.Contains)];
    }

    // Read both registry views regardless of the architecture of HC, Windows PowerShell or Office.
    private const string Query = """
        function Get-OfficeProducts {
            foreach ($view in 'Registry64','Registry32') {
                $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', $view)
                try {
                    $key = $base.OpenSubKey('SOFTWARE\Microsoft\Office\ClickToRun\Configuration')
                    if ($null -ne $key) {
                        try {
                            foreach ($id in ($key.GetValue('ProductReleaseIds', '') -split ',')) {
                                if ($id.Trim()) { $id.Trim() }
                            }
                        } finally { $key.Dispose() }
                    }
                } finally { $base.Dispose() }
            }
        }
        $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
        $admin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        """;

    internal static async Task<Inventory?> InspectAsync(ITransport transport, CancellationToken ct)
    {
        var scan = await transport.RunAsync(WindowsAppCleanup.PowerShell(Query + "\n$admin\nGet-OfficeProducts"), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var lines = scan.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return scan.Ok && bool.TryParse(lines.FirstOrDefault(), out var admin)
            ? new Inventory(admin, lines.Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase))
            : null;
    }

    internal static async Task<string?> RemoveAsync(ITransport transport, string family, IReadOnlyList<string> preview, CancellationToken ct)
    {
        var group = Groups[family];
        var current = await InspectAsync(transport, ct).ConfigureAwait(false);
        if (current is null || preview.Count == 0 || !current.Products(group).SequenceEqual(preview))
        {
            return "Office products changed or unavailable. Refresh and preview again.";
        }

        if (!current.Administrator)
        {
            return $"Removing {group.Title} for all accounts requires running HC as administrator.";
        }

        // No Language elements means all installed languages of each named product. Never remove all products.
        var products = string.Concat(preview.Select(id => $"<Product ID=\"{id}\" />"));
        var command = WindowsAppCleanup.PowerShell(Query + "\n" + $$"""
            if (-not $admin) { throw 'Administrator required.' }
            $dir = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) ('HC-Office-' + [guid]::NewGuid())
            $null = New-Item -ItemType Directory -Path $dir
            try {
                $setup = Join-Path $dir 'setup.exe'
                $xml = Join-Path $dir 'remove.xml'
                $config = '<Configuration><Remove All="FALSE">{{products}}</Remove><Display Level="None" /><Property Name="FORCEAPPSHUTDOWN" Value="FALSE" /></Configuration>'
                [IO.File]::WriteAllText($xml, $config)
                $ProgressPreference = 'SilentlyContinue'
                Invoke-WebRequest -UseBasicParsing -Uri 'https://officecdn.microsoft.com/pr/wsus/setup.exe' -MaximumRedirection 0 -OutFile $setup
                $signature = Get-AuthenticodeSignature -LiteralPath $setup
                if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -ne 'Microsoft Corporation') {
                    throw 'Office Deployment Tool signature verification failed.'
                }
                $installed = @(Get-OfficeProducts)
                $actual = @('{{string.Join("','", group.Names)}}') | Where-Object { $installed -contains $_ }
                if (($actual -join ',') -ne '{{string.Join(",", preview)}}') { throw 'Office products changed. Preview again.' }
                $process = Start-Process -FilePath $setup -WorkingDirectory $dir -ArgumentList ('/configure "' + $xml + '"') -Wait -PassThru
                if ($process.ExitCode -ne 0) { throw ('Office Deployment Tool exited with ' + $process.ExitCode) }
            } finally {
                Remove-Item -LiteralPath $dir -Recurse -Force
            }
            """) with { Timeout = TimeSpan.FromMinutes(30) };
        var result = await transport.RunAsync(command, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Ok)
        {
            return $"Couldn't remove {group.Title}. {BackendResults.FirstLine(result.Message("Office Deployment Tool failed."))}";
        }

        var after = await InspectAsync(transport, ct).ConfigureAwait(false);
        return after is not null && after.Products(group).Length == 0
            ? null : $"Couldn't verify removal of {group.Title}. Refresh and preview again.";
    }
}
