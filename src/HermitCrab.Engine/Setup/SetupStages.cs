namespace HermitCrab.Engine.Setup;

/// <summary>One setup stage to choose from.</summary>
/// <param name="Number">Null for the final apply, which is everything without a stage.</param>
/// <param name="Purpose">What it's suggested for; null for one only the repo uses.</param>
/// <param name="InUse">The ids the repo has in it already.</param>
public sealed record SetupStage(int? Number, string? Purpose, IReadOnlyList<string> InUse);

/// <summary>The stages the add screen suggests. Only the numbers mean anything to setup: the purposes are advice, and any
/// positive number works.</summary>
public static class SetupStages
{
    // docs/examples/cloud-*.yaml and the Adding packages page use these numbers too.
    private static readonly (int Number, string Purpose)[] Suggested =
    [
        (10, "Install essential tools"),
        (20, "Set up passwords and sign-ins"),
        (30, "Install cloud sync"),
        (40, "Install apps that need synced files"),
        (50, "Install developer tools"),
        (60, "Install remaining apps"),
        (70, "Sign in to other apps"),
    ];

    /// <summary>The suggested stages and the ones in <paramref name="used"/>, in the order setup runs them, the final
    /// apply last.</summary>
    public static IReadOnlyList<SetupStage> With(IEnumerable<(int Stage, string Id)> used)
    {
        var ids = used.ToLookup(u => u.Stage, u => u.Id);
        return
        [
            .. Suggested.Select(s => s.Number).Union(ids.Select(g => g.Key)).Order()
                .Select(n => new SetupStage(n, Suggested.FirstOrDefault(s => s.Number == n).Purpose, [.. ids[n]])),
            new SetupStage(null, "Everything else: no stage", []),
        ];
    }
}
