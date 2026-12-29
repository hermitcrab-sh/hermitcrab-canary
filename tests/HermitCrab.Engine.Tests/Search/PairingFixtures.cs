using System.IO.Compression;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>The recorded indexes and manifests in Fixtures/pairing (see its README), served in place of the network.</summary>
internal static class PairingFixtures
{
    public static readonly DateTimeOffset Now = new(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);

    private static readonly Lazy<Dictionary<string, byte[]>> Cdn = new(() =>
    {
        using var zip = ZipFile.OpenRead(Path("winget-cdn.zip"));
        return zip.Entries.ToDictionary(e => WingetManifests.Cdn + e.FullName["cache/".Length..], e =>
        {
            using var stream = e.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }, StringComparer.Ordinal);
    });

    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "pairing", name);

    public static byte[] Bytes(string name) => File.ReadAllBytes(Path(name));

    /// <summary>Homebrew's and WinGet's indexes, and every manifest the test packages' candidates have. Reading WinGet's
    /// index needs the system's SQLite, so this fails the test where that doesn't load (<see cref="RequireSqlite"/>).
    /// Given <paramref name="into"/>, a downloader that was offline until now, it serves them from now on.</summary>
    public static FakeDownloader Online(FakeDownloader? into = null)
    {
        RequireSqlite();
        return Served(into ?? new FakeDownloader());
    }

    /// <summary>Fails the test, saying why, where the system's SQLite library doesn't load: without it WinGet's index
    /// reads as none, and a test that needs the index would otherwise pass or fail for the wrong reason.</summary>
    public static void RequireSqlite()
    {
        if (SystemSqlite.Version() is null)
        {
            var library = OperatingSystem.IsWindows() ? "winsqlite3.dll" : OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0 (Debian and Ubuntu: apt install libsqlite3-0)";
            Assert.Fail($"The system's SQLite library didn't load: {library}. This test reads WinGet's index with it, so it can't run here.");
        }
    }

    private static FakeDownloader Served(FakeDownloader into) => into
        .Serve(BrewSearchSource.FormulaUrl, Fixture.Read("pairing/brew-formula.json"), "W/\"f1\"")
        .Serve(BrewSearchSource.CaskUrl, Fixture.Read("pairing/brew-cask.json"), "W/\"c1\"")
        .Serve(WingetIndex.IndexUrl, Bytes("source2.msix"), "\"0x8DF63B93D3FA1B4\"")
        .Otherwise(url => Cdn.Value.GetValueOrDefault(url.AbsoluteUri));

    public static FakeTransport Target(TargetOs os)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:/Users/tester" : "/Users/tester" };
        return transport;
    }

    public static PackagePairing Pairing(FakeTransport transport, IIndexDownloader downloader, TimeProvider? clock = null)
    {
        clock ??= new FixedClock(Now);
        return new PackagePairing(transport, transport.Target, downloader, clock, new BrewSearchSource(transport, transport.Target, downloader, clock));
    }

    public static PackageRef Brew(string key) => key.Split(':', 2) switch
    {
        ["cask", var token] => new PackageRef(PackageSourceKind.BrewCask, token),
        ["formula", var name] => new PackageRef(PackageSourceKind.BrewFormula, name),
        _ => throw new ArgumentException($"Not cask:… or formula:…: {key}", nameof(key)),
    };

    public static string Key(PackageRef package) => package.Kind switch
    {
        PackageSourceKind.BrewCask => "cask:" + package.Id,
        PackageSourceKind.BrewFormula => "formula:" + package.Id,
        _ => package.Id,
    };

    /// <summary>An answer key's rows: what's asked about, and the acceptable answers (none when nothing should be
    /// offered).</summary>
    public static IReadOnlyList<(string From, IReadOnlySet<string> Acceptable)> Answers(string name) =>
        [.. Fixture.Read("pairing/" + name).Split('\n')
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split('\t'))
            .Select(f => (f[0], (IReadOnlySet<string>)(f[1] == "-" ? new HashSet<string>() : f[1].Split(',').ToHashSet(StringComparer.Ordinal))))];

    /// <summary>How the suggestions for an answer key's rows went: right, rightly none, wrong (with what), missed.</summary>
    public static (int Right, int RightlyNone, IReadOnlyList<string> Wrong, IReadOnlyList<string> Missed) Score(
        IReadOnlyList<(string From, IReadOnlySet<string> Acceptable)> answers, IReadOnlyList<PackagePair?> pairs)
    {
        int right = 0, none = 0;
        List<string> wrong = [], missed = [];
        for (var i = 0; i < answers.Count; i++)
        {
            var (from, acceptable) = answers[i];
            var got = pairs[i] is { } pair ? Key(pair.Package) : null;
            if (got is null)
            {
                if (acceptable.Count == 0)
                {
                    none++;
                }
                else
                {
                    missed.Add(from);
                }
            }
            else if (acceptable.Contains(got))
            {
                right++;
            }
            else
            {
                wrong.Add($"{from} → {got}" + (acceptable.Count == 0 ? " (should be none)" : $" (should be {string.Join(" or ", acceptable)})"));
            }
        }

        return (right, none, wrong, missed);
    }
}
