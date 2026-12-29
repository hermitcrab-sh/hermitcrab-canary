using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Search.PairingFixtures;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>WinGet's index read with the system's SQLite, and each package's manifest from the CDN, from recorded
/// files: the cut-down index in Fixtures/pairing, and Firefox's and the Safety Scanner's real CDN files in
/// Fixtures/pairing/recorded.</summary>
[TestClass]
public sealed class WingetIndexTests
{
    private const string FirefoxHash = "eb3a971e7b0d9b4d67b3e36b63263c218e0608b09f9c66a460b9a4ec6c41d9de";

    private static WingetIndex Index(FakeTransport transport, IIndexDownloader downloader, TimeProvider? clock = null) =>
        new(transport, transport.Target, downloader, clock ?? new FixedClock(Now));

    [TestMethod]
    public async Task The_index_is_read_from_source2_msix_and_cached_cut_down()
    {
        var transport = Target(TargetOs.MacOS);

        var file = await Index(transport, Online()).LoadAsync();

        file!.Format.Should().Be(WingetIndex.IndexFormat);
        file.ETag.Should().Be("\"0x8DF63B93D3FA1B4\"");
        file.Packages.Should().HaveCountGreaterThan(2600);
        file.Packages.Single(p => p.Id == "Mozilla.Firefox").Should().BeEquivalentTo(new
        {
            Name = "Mozilla Firefox (en-US)",
            Moniker = "firefox",
            Publishers = new[] { "mozilla" },
        });
        file.Packages.Should().OnlyContain(p => new PackageRef(PackageSourceKind.Winget, p.Id).IsWritable);
        transport.Files.Should().ContainKey("/Users/tester/Library/Caches/hermitcrab/winget-index.json");
    }

    [TestMethod]
    public async Task A_fresh_cache_costs_no_request_and_a_day_old_one_is_asked_about_by_its_etag()
    {
        var transport = Target(TargetOs.MacOS);
        var clock = new FixedClock(Now);
        await Index(transport, Online(), clock).LoadAsync();

        var same = Online();
        (await Index(transport, same, clock).LoadAsync())!.Packages.Should().NotBeEmpty();
        clock.Now = Now.AddDays(2);
        var later = new FakeDownloader().Unchanged(WingetIndex.IndexUrl, "\"0x8DF63B93D3FA1B4\"");
        var refreshed = await Index(transport, later, clock).LoadAsync();

        same.Requests.Should().BeEmpty();
        later.Requests.Should().Equal((WingetIndex.IndexUrl, "\"0x8DF63B93D3FA1B4\""));
        refreshed!.Fetched.Should().Be(Now.AddDays(2));
        refreshed.Packages.Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task A_cache_in_another_format_is_downloaded_again_and_never_read()
    {
        var transport = Target(TargetOs.MacOS);
        var old = new WingetIndexFile(Now, "\"old\"", [new WingetIndexEntry("Old.Thing", "Old", null, "1", null, [], [], [])], 0);
        await transport.WriteFileAsync("/Users/tester/Library/Caches/hermitcrab/winget-index.json", JsonSerializer.Serialize(old, WingetIndexJsonContext.Default.WingetIndexFile));
        var downloader = Online();

        var file = await Index(transport, downloader).LoadAsync();
        var offline = await Index(transport, new FakeDownloader()).LoadAsync();

        downloader.Requests.Should().Equal((WingetIndex.IndexUrl, null));
        file!.Packages.Should().NotContain(p => p.Id == "Old.Thing");
        offline!.Format.Should().Be(WingetIndex.IndexFormat, "the download replaced it");
    }

    [TestMethod]
    public async Task A_cached_index_is_held_to_what_a_download_is()
    {
        WingetIndexEntry[] planted =
        [
            new("Good.Tool", "Good Tool", null, "1.0", FirefoxHash, ["good"], [], []),
            new("Bad.Id\n; rm -rf ~", "Bad", null, "1.0", FirefoxHash, [], [], []),
            new("Odd.Hash", "Odd\u001b[31m", null, "1.0", "../../etc", [], [], []),
        ];
        var transport = Target(TargetOs.MacOS).WithFile(
            "/Users/tester/Library/Caches/hermitcrab/winget-index.json",
            JsonSerializer.Serialize(new WingetIndexFile(Now, null, planted, WingetIndex.IndexFormat), WingetIndexJsonContext.Default.WingetIndexFile));

        var file = await Index(transport, new FakeDownloader()).LoadAsync();

        file!.Packages.Select(p => p.Id).Should().Equal("Good.Tool", "Odd.Hash");
        file.Packages[1].Hash.Should().BeNull("a hash that isn't one names no file");
        file.Packages[1].Name.Should().NotContain("\u001b");
    }

    [TestMethod]
    public async Task Offline_with_an_old_cache_it_is_used_and_with_none_there_is_no_index()
    {
        var transport = Target(TargetOs.MacOS);
        var clock = new FixedClock(Now);
        await Index(transport, Online(), clock).LoadAsync();
        clock.Now = Now.AddDays(5);

        (await Index(transport, new FakeDownloader(), clock).LoadAsync())!.Packages.Should().NotBeEmpty();
        (await Index(Target(TargetOs.MacOS), new FakeDownloader()).LoadAsync()).Should().BeNull();
    }

    [TestMethod]
    public async Task Something_other_than_the_index_reads_as_none()
    {
        RequireSqlite();   // or a database that isn't one would read as none for want of SQLite
        var notZip = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, "<html>not here</html>")).LoadAsync();
        var noDatabase = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, Zip(("Public/other.db", [1, 2, 3])))).LoadAsync();
        var notSqlite = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, Zip(("Public/index.db", Encoding.UTF8.GetBytes("SQLite? no"))))).LoadAsync();

        notZip.Should().BeNull();
        noDatabase.Should().BeNull();
        notSqlite.Should().BeNull();
    }

    /// <summary>With no index, the load says which step failed, short, and in full: for a database that won't read,
    /// SQLite's version, the statement and its result code.</summary>
    [TestMethod]
    public async Task With_no_index_the_load_says_which_step_failed()
    {
        RequireSqlite();
        var notZip = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, "<html>not here</html>")).LoadReportingAsync();
        var noDatabase = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, Zip(("Public/other.db", [1, 2, 3])))).LoadReportingAsync();
        var notSqlite = await Index(Target(TargetOs.MacOS), new FakeDownloader().Serve(WingetIndex.IndexUrl, Zip(("Public/index.db", Encoding.UTF8.GetBytes("SQLite? no"))))).LoadReportingAsync();
        var offline = await Index(Target(TargetOs.MacOS), new FakeDownloader()).LoadReportingAsync();

        notZip.Problem.Should().Be("couldn't read WinGet's index: it isn't a zip (InvalidDataException).");
        noDatabase.Problem.Should().Be("couldn't read WinGet's index: it has no Public/index.db.");
        notSqlite.Problem.Should().Be($"couldn't read WinGet's index: SQLite {SystemSqlite.Version()} couldn't read it.");
        notSqlite.Detail.Should().Contain($"SQLite {SystemSqlite.Version()} couldn't prepare \"SELECT count(*) FROM sqlite_schema\": result 26 (file is not a database)");
        offline.Problem.Should().Be("WinGet's index didn't download: couldn't reach formulae.brew.sh: offline");
        offline.File.Should().BeNull();
    }

    /// <summary>A temp folder the database can't be written to is named as that, not as a download that failed.</summary>
    [TestMethod]
    public async Task A_temp_folder_that_cant_be_written_says_so()
    {
        var notAFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hermitcrab-test-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(notAFolder, "a file, not a folder");
        try
        {
            await using var body = new MemoryStream(Bytes("source2.msix"));

            var read = await WingetIndex.ReadMsixAsync(body, default, notAFolder);

            read.File.Should().BeNull();
            read.Problem.Should().MatchRegex(@"^it couldn't be unpacked to the temp folder \((DirectoryNotFound|IO)Exception\)$");
            read.Detail.Should().Contain(notAFolder);
        }
        finally
        {
            File.Delete(notAFolder);
        }
    }

    [TestMethod]
    public async Task A_body_over_the_limit_is_not_read()
    {
        await using var big = new MemoryStream(new byte[1024]);

        (await WingetIndex.ReadAtMostAsync(big, 1023, default)).Should().BeNull();
        big.Position = 0;
        (await WingetIndex.ReadAtMostAsync(big, 1024, default))!.Length.Should().Be(1024);
    }

    [TestMethod]
    public void The_database_is_opened_read_only()
    {
        RequireSqlite();
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hermitcrab-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var zip = ZipFile.OpenRead(PairingFixtures.Path("source2.msix")))
            {
                zip.GetEntry("Public/index.db")!.ExtractToFile(path);
            }

            using var db = SystemSqlite.Open(path)!;

            db.Execute("CREATE TABLE planted (x)").Should().BeFalse();
            db.Execute("DELETE FROM packages").Should().BeFalse();
            db.Query("SELECT count(*) FROM packages", r => r.Int64(0))!.Single().Should().BeGreaterThan(2600);
            db.Query("SELECT nonsense FROM nowhere", r => r.Int64(0)).Should().BeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void A_file_that_is_not_a_database_does_not_open()
    {
        RequireSqlite();
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hermitcrab-test-{Guid.NewGuid():N}.db");
        try
        {
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(new string('x', 4096)));

            SystemSqlite.Open(path).Should().BeNull();
            SystemSqlite.Open(path + ".missing").Should().BeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task A_manifest_is_the_one_the_index_names_through_versionData_with_both_hashes_checked()
    {
        var downloader = Recorded();

        var manifest = await new WingetManifests(Target(TargetOs.MacOS), Target(TargetOs.MacOS).Target, downloader).GetAsync(Firefox(), default);

        manifest.Should().BeEquivalentTo(new
        {
            Id = "Mozilla.Firefox",
            Version = "162.0.2",
            Name = "Mozilla Firefox (en-US)",
            Publisher = "Mozilla",
            PublisherUrl = "https://www.mozilla.org/",
            Homepage = "https://www.mozilla.org/firefox/",
            ReleaseNotesUrl = "https://www.firefox.com/en-US/firefox/162.0.2/releasenotes/",
            Msix = false,
        });
        manifest!.InstallerUrls.Should().HaveCount(3).And.OnlyContain(u => u.StartsWith("https://download-installer.cdn.mozilla.net/", StringComparison.Ordinal));
        downloader.Requests.Select(r => r.Url.AbsoluteUri).Should().Equal(
            "https://cdn.winget.microsoft.com/cache/packages/Mozilla.Firefox/eb3a971e/versionData.mszyml",
            "https://cdn.winget.microsoft.com/cache/manifests/m/Mozilla/Firefox/162.0.2/852d");
    }

    [TestMethod]
    public async Task A_file_that_does_not_hash_to_what_names_it_is_not_read()
    {
        var manifest = Bytes("recorded/Mozilla.Firefox.162.0.2.yaml");
        manifest[^2] ^= 1;
        var versionData = Bytes("recorded/Mozilla.Firefox.versionData.mszyml");
        var tamperedManifest = Recorded(manifest: manifest);
        var wrongIndexHash = Recorded();

        (await Manifests(tamperedManifest).GetAsync(Firefox(), default)).Should().BeNull();
        (await Manifests(wrongIndexHash).GetAsync(Firefox() with { Hash = FirefoxHash[..63] + "0" }, default)).Should().BeNull();
        SHA256.HashData(versionData).Should().Equal(Convert.FromHexString(FirefoxHash), "the recording is what the index names");
    }

    [TestMethod]
    public async Task A_manifest_fetched_once_is_not_fetched_again_even_in_a_new_session()
    {
        var transport = Target(TargetOs.MacOS);
        var first = new WingetManifests(transport, transport.Target, Recorded());
        await first.GetAsync(Firefox(), default);
        await first.GetAsync(Firefox(), default);
        await first.SaveAsync(default);
        var offline = new FakeDownloader();

        var again = await new WingetManifests(transport, transport.Target, offline).GetAsync(Firefox(), default);

        again!.Publisher.Should().Be("Mozilla");
        offline.Requests.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Asked_for_again_while_it_downloads_a_manifest_is_downloaded_once()
    {
        var release = new TaskCompletionSource();
        var downloader = Recorded().HoldUntil(release.Task);
        var manifests = Manifests(downloader);

        var first = manifests.GetAsync(Firefox(), default);
        var second = manifests.GetAsync(Firefox(), default);
        var third = manifests.GetAsync(Firefox(), default);
        var whileHeld = downloader.Requests.Count;
        release.SetResult();

        whileHeld.Should().Be(1, "the second and third wait for the download already running");
        (await Task.WhenAll(first, second, third)).Should().OnlyContain(m => m != null && m.Publisher == "Mozilla");
        downloader.Requests.Should().HaveCount(2, "its version list, then its manifest");
    }

    [TestMethod]
    [DataRow("manifests/m/Mozilla/../../secrets/x", DisplayName = "a path out of the cache folder")]
    [DataRow("/etc/passwd", DisplayName = "an absolute path")]
    [DataRow("https://elsewhere.example/m", DisplayName = "another site")]
    [DataRow("manifests/m/Mozilla/Firefox/162.0.2/852d?x=1", DisplayName = "a query")]
    public void Version_data_naming_anything_but_a_plain_manifest_path_is_not_followed(string path)
    {
        var yaml = $"sV: 1.0\nvD:\n- v: 1.0\n  rP: {path}\n  s256H: {FirefoxHash}\n";

        WingetManifests.ManifestPath(yaml, "1.0").Should().BeNull();
    }

    [TestMethod]
    public void The_newest_version_is_the_one_the_index_says_else_the_first_listed()
    {
        var versions = Encoding.UTF8.GetString(Mszip.Decode(Bytes("recorded/Mozilla.Firefox.versionData.mszyml"), 1 << 20)!);

        WingetManifests.ManifestPath(versions, "162.0.1")!.Value.Path.Should().Be("manifests/m/Mozilla/Firefox/162.0.1/b915");
        WingetManifests.ManifestPath(versions, "999")!.Value.Path.Should().Be("manifests/m/Mozilla/Firefox/162.0.2/852d");
    }

    [TestMethod]
    public void A_manifest_with_an_msix_installer_says_so_and_one_for_another_package_is_not_read()
    {
        const string msix = "PackageIdentifier: A.B\nPackageVersion: 1\nInstallers:\n- InstallerType: exe\n  InstallerUrl: https://a.example/x.exe\n- InstallerType: msix\n  InstallerUrl: https://a.example/x.msix\n";
        const string byDefault = "PackageIdentifier: A.B\nPackageVersion: 1\nInstallerType: appx\nInstallers:\n- InstallerUrl: https://a.example/x.appx\n";
        const string unsafeUrls = "PackageIdentifier: A.B\nPackageVersion: 1\nPackageUrl: javascript:alert(1)\nPublisherUrl: file:///etc/passwd\n";

        WingetManifests.ReadManifest(msix, "A.B", FirefoxHash)!.Msix.Should().BeTrue();
        WingetManifests.ReadManifest(byDefault, "A.B", FirefoxHash)!.Msix.Should().BeTrue();
        WingetManifests.ReadManifest(msix, "Other.Package", FirefoxHash).Should().BeNull();
        WingetManifests.ReadManifest(unsafeUrls, "A.B", FirefoxHash).Should().BeEquivalentTo(new { Homepage = (string?)null, PublisherUrl = (string?)null });
        WingetManifests.ReadManifest("- not: a mapping", "A.B", FirefoxHash).Should().BeNull();
        WingetManifests.ReadManifest("{ unclosed", "A.B", FirefoxHash).Should().BeNull();
    }

    [TestMethod]
    public void Mszip_blocks_that_refer_back_to_the_one_before_decode_and_anything_off_is_null()
    {
        var file = Bytes("recorded/Microsoft.SafetyScanner.versionData.mszyml");

        var decoded = Mszip.Decode(file, 1 << 20);

        decoded!.Length.Should().Be(243_920);
        Convert.ToHexStringLower(SHA256.HashData(decoded)).Should().Be("4ab1914dd1be2bd7a1a0ea87dce2b790cdcab800124a98691ca0215ddfd329c2", "what Python's zlib, given each block's dictionary, decoded");
        Mszip.Decode(file, 243_919).Should().BeNull("bigger than allowed");
        Mszip.Decode(file.AsSpan(0, file.Length - 100), 1 << 20).Should().BeNull("cut short");
        Mszip.Decode(Encoding.UTF8.GetBytes("sV: 1.0\nvD: []\n" + new string(' ', 40)), 1 << 20).Should().BeNull("not MSZIP");
    }

    private static WingetIndexEntry Firefox() => new("Mozilla.Firefox", "Mozilla Firefox (en-US)", "firefox", "162.0.2", FirefoxHash, ["mozilla"], [], []);

    private static WingetManifests Manifests(IIndexDownloader downloader) => new(Target(TargetOs.MacOS), Target(TargetOs.MacOS).Target, downloader);

    // Firefox's real CDN files, as recorded on 27 December 2026.
    private static FakeDownloader Recorded(byte[]? manifest = null) => new FakeDownloader()
        .Serve(WingetManifests.VersionDataUrl("Mozilla.Firefox", FirefoxHash), Bytes("recorded/Mozilla.Firefox.versionData.mszyml"))
        .Serve(new Uri(WingetManifests.Cdn + "manifests/m/Mozilla/Firefox/162.0.2/852d"), manifest ?? Bytes("recorded/Mozilla.Firefox.162.0.2.yaml"));

    private static byte[] Zip(params (string Name, byte[] Body)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, body) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(body);
            }
        }

        return memory.ToArray();
    }
}
