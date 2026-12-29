namespace HermitCrab.Cli;

/// <summary>The few flags the commands share, parsed by hand: there are too few to justify a parser dependency.</summary>
internal sealed record Options(string? Source, bool Json, bool Verbose, bool All, bool DryRun, bool Yes, IReadOnlyList<string> Ids, string? Error)
{
    public static Options Parse(IReadOnlyList<string> args)
    {
        string? source = null;
        bool json = false, verbose = false, all = false, dryRun = false, yes = false;
        var ids = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--source" when i + 1 < args.Count:
                    source = args[++i];
                    break;
                case "--source":
                    return Fail("--source needs a directory.");
                case "--json":
                    json = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "--all":
                    all = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case var flag when flag.StartsWith('-'):
                    return Fail($"Unknown option {flag}.");
                default:
                    ids.Add(args[i]);
                    break;
            }
        }

        return new Options(source, json, verbose, all, dryRun, yes, ids, null);

        static Options Fail(string error) => new(null, false, false, false, false, false, [], error);
    }
}
