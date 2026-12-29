using HermitCrab.Engine.Exclusions;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab exclude</c>: keep folders out of backups and search, made to be a setting's <c>check</c> and the line in
/// its <c>apply</c> script. Exits 0 when every folder stands where the verb wants it, 1 when one doesn't, and 2 when it
/// was called wrongly or the OS couldn't be asked. On Windows it does search only.
/// </summary>
internal static class ExcludeCommand
{
    private const string Usage = "exclude takes check, add or remove with one or more folders, plus --backup or --search for just one of them; or list, with --backup or --search, and --all for what apps and Windows itself exclude too. Put -- before a folder whose name starts with a dash.";

    public static async Task<int> RunAsync(ITransport transport, IReadOnlyList<string> args)
    {
        // After --, a folder whose name starts with a dash.
        var options = args.TakeWhile(a => a != "--").ToList();
        var flags = options.Where(a => a.StartsWith('-')).ToList();
        List<string> words = [.. options.Where(a => !a.StartsWith('-')), .. args.Skip(options.Count + 1)];
        var listing = words is ["list"];
        if ((!listing && (words.Count < 2 || words[0] is not ("check" or "add" or "remove")))
            || flags.Any(f => f is not ("--backup" or "--search") && !(listing && f == "--all")))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var os = (await transport.DescribeAsync()).Os;
        if (os is not (TargetOs.MacOS or TargetOs.Windows))
        {
            Console.Error.WriteLine("exclude works only on macOS and Windows so far.");
            return 2;
        }

        List<ExclusionKind> kinds = [];
        if (flags.Contains("--backup") || !flags.Contains("--search"))
        {
            kinds.Add(ExclusionKind.Backup);
        }

        if (flags.Contains("--search") || !flags.Contains("--backup"))
        {
            kinds.Add(ExclusionKind.Search);
        }

        if (os == TargetOs.Windows && kinds.Remove(ExclusionKind.Backup))
        {
            Console.Error.WriteLine("exclude can't keep folders out of backups on Windows yet, only out of search.");
            if (kinds.Count == 0)
            {
                return 2;
            }
        }

        if (os == TargetOs.Windows)
        {
            var windows = new WindowsSearchExclusions(new WindowsSearch());
            return listing ? await ListWindowsAsync(windows, all: flags.Contains("--all")) : await ApplyAsync(windows, kinds, words);
        }

        var mac = new FolderExclusions(transport, new MacSpotlightPrivacy());
        return listing ? await ListMacAsync(mac, kinds, all: flags.Contains("--all")) : await ApplyAsync(mac, kinds, words);
    }

    private static async Task<int> ApplyAsync(IFolderExclusions exclusions, List<ExclusionKind> kinds, List<string> words)
    {
        var results = new List<ExclusionResult>();
        foreach (var path in words.Skip(1))
        {
            foreach (var kind in kinds)
            {
                results.Add(words[0] == "check"
                    ? await exclusions.CheckAsync(path, kind)
                    : await exclusions.SetAsync(path, kind, excluded: words[0] == "add"));
            }
        }

        var wanted = words[0] == "remove" ? ExclusionState.Included : ExclusionState.Excluded;

        // What isn't right first: a setting's status shows only the first line its check printed.
        foreach (var result in results.OrderBy(r => r.State == wanted))
        {
            Console.WriteLine(result.Summary);
        }

        return results.Any(r => r.State == ExclusionState.Unknown) ? 2 : results.All(r => r.State == wanted) ? 0 : 1;
    }

    // Each path is on a line of its own, as it is, so a script can match it; what else there is to say goes to stderr.
    private static async Task<int> ListMacAsync(FolderExclusions exclusions, List<ExclusionKind> kinds, bool all)
    {
        var exit = 0;
        if (kinds.Contains(ExclusionKind.Backup))
        {
            var list = await exclusions.ListBackupAsync();

            // Apps mark hundreds of their own caches in Library folders, which would bury the few a person chose.
            var shown = all ? list.Paths : [.. list.Paths.Where(p => !p.Contains("/Library/", StringComparison.Ordinal))];
            Print("Kept out of Time Machine backups:", shown);
            if (list.Paths.Count > shown.Count)
            {
                Console.Error.WriteLine($"({list.Paths.Count - shown.Count} more in Library folders, mostly apps' own: --all shows them)");
            }

            if (list.Problem is { } problem)
            {
                Console.Error.WriteLine($"This may not be all of them. {problem}");
                exit = 2;
            }
        }

        if (kinds.Contains(ExclusionKind.Search))
        {
            try
            {
                Print("Kept out of Spotlight search:", await exclusions.ListSearchAsync());
            }
            catch (SearchUnavailableException ex)
            {
                Console.Error.WriteLine(ex.Message);
                exit = 2;
            }
        }

        return exit;
    }

    private static async Task<int> ListWindowsAsync(WindowsSearchExclusions exclusions, bool all)
    {
        try
        {
            var rules = await exclusions.ListAsync();
            List<string> shown = [.. rules.Where(r => all || !r.IsDefault).Select(r => r.Path)];
            Print("Kept out of Windows Search:", shown);
            if (rules.Count > shown.Count)
            {
                Console.Error.WriteLine($"({rules.Count - shown.Count} more that came with Windows or an app: --all shows them)");
            }

            return 0;
        }
        catch (SearchUnavailableException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static void Print(string heading, IReadOnlyList<string> paths)
    {
        Console.WriteLine(heading);
        foreach (var path in paths.DefaultIfEmpty("(none)"))
        {
            Console.WriteLine(path);
        }
    }
}
