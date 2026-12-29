using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Reading through the sync client's filesystem requests online-only content. Run outside
/// the host so even a blocked directory enumeration can be cancelled or timed out.</summary>
internal static class SyncFirst
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    internal static async Task<ItemResult> ReadAsync(ItemResult item, CheckContext context, ISetupHost? host,
        Action<string>? progress, CancellationToken ct)
    {
        var root = item.Item.Item.SyncRoot!;
        var windows = context.Target.Os == TargetOs.Windows;
        if (root.StartsWith("~/", StringComparison.Ordinal))
        {
            root = BackendResults.Combine(context.Target.HomeDirectory, root[2..], context.Target);
        }
        else if (windows ? root.StartsWith('/') : !root.StartsWith('/'))
        {
            return item with { State = ItemState.CheckFailed, Summary = "Use a sync-root for this OS, or a path under ~/." };
        }

        foreach (var relative in item.Item.Item.SyncFirst)
        {
            var environment = new Dictionary<string, string>
            {
                ["HERMITCRAB_SYNC_ROOT"] = windows ? root.Replace('/', '\\') : root,
                ["HERMITCRAB_SYNC_PATH"] = relative,
            };
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke($"Reading {item.Id}: {ToolText.Clean(relative)}…");
                var result = await ShellCommand.RunAsync(context, windows ? Windows : Unix, Timeout, ct, environment).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (result.Ok)
                {
                    break;
                }

                var reason = result.Failure switch
                {
                    CliFailure.TimedOut => "Timed out waiting for synced content.",
                    CliFailure.NotStarted => "Couldn't start the shell to read synced content.",
                    _ when result.ExitCode == 3 => "The folder has no files yet.",
                    _ => "Check the path, sign-in and sync status. Files must be readable and links are not followed.",
                };
                var message = $"Couldn't read {ToolText.Clean(relative)}. {reason}";
                if (host is null || !host.Confirm($"{message} Retry now?"))
                {
                    return item with { State = ItemState.Manual, Summary = message };
                }
            }
        }

        return item;
    }

    // Keep file bytes out of the process pipes. find -exec ... + propagates a failed child via
    // its exit status. One marker per successful batch distinguishes an empty listing.
    internal const string Unix = """
        set -f
        cd -P "$HERMITCRAB_SYNC_ROOT" || exit 1
        IFS=/
        path=.
        for part in $HERMITCRAB_SYNC_PATH; do
          path="$path/$part"
          [ ! -L "$path" ] || exit 1
        done
        batches=$(/usr/bin/find -P "$path" ! -type d -exec /bin/sh -c '
          for file in "$@"; do
            [ ! -L "$file" ] && [ -f "$file" ] || exit 1
            /bin/cat < "$file" > /dev/null || exit 1
          done
          printf x
        ' sh {} +) || exit 1
        [ -n "$batches" ] || exit 3
        """;

    // Cloud Files placeholders can be reparse points. Reject actual links and junctions, not
    // all reparse points, and use literal paths even for names containing square brackets.
    internal const string Windows = """
        $ErrorActionPreference = 'Stop'
        $path = $env:HERMITCRAB_SYNC_ROOT
        foreach ($part in $env:HERMITCRAB_SYNC_PATH.Split('/')) {
          $path = [IO.Path]::Combine($path, $part)
          $entry = Get-Item -Force -LiteralPath $path
          if ($entry.LinkType -in 'SymbolicLink','Junction') { exit 1 }
        }
        $pending = New-Object System.Collections.Stack
        $pending.Push($entry)
        $read = $false
        while ($pending.Count) {
          $entry = $pending.Pop()
          if ($entry.LinkType -in 'SymbolicLink','Junction') { exit 1 }
          if ($entry.PSIsContainer) {
            Get-ChildItem -Force -LiteralPath $entry.FullName | ForEach-Object { $pending.Push($_) }
          } else {
            $stream = [IO.File]::OpenRead($entry.FullName)
            try { $stream.CopyTo([IO.Stream]::Null) } finally { $stream.Dispose() }
            $read = $true
          }
        }
        if (!$read) { exit 3 }
        exit 0
        """;
}
