using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fix;

/// <summary>
/// A dotfile fix run by the real chezmoi, when it's installed, against a home folder that lacks the file's folders. Every
/// chezmoi call goes to a temporary home, config, state and cache (and HOME and XDG_* point there too), so this machine's
/// own home and chezmoi source are never read or written.
/// </summary>
[TestClass]
public sealed class FixerChezmoiTests
{
    private static readonly string? Chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }.FirstOrDefault(File.Exists);

    private DirectoryInfo _dir = null!;
    private string _source = null!;
    private string _home = null!;

    [TestInitialize]
    public void Setup()
    {
        if (Chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("chezmoi isn't installed here, so nothing is applied.");
        }

        _dir = Directory.CreateTempSubdirectory("hermitcrab-fixer-chezmoi-");
        _source = Directory.CreateDirectory(Path.Combine(_dir.FullName, "source")).FullName;
        _home = Directory.CreateDirectory(Path.Combine(_dir.FullName, "home")).FullName;
    }

    [TestCleanup]
    public void Cleanup() => _dir?.Delete(recursive: true);

    private void Source(string path, string text)
    {
        var full = Path.Combine(_source, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private Task<(FixOutcome Outcome, string Preview)> FixAsync(string relativePath) =>
        FixAsync(Item(new SpecItem(relativePath, ItemKind.Dotfile) { Path = $"~/{relativePath}" }, new NativeEntry(relativePath)));

    private async Task<(FixOutcome Outcome, string Preview)> FixAsync(CatalogItem item)
    {
        var transport = new IsolatedChezmoi(Chezmoi!, _dir.FullName, _home);
        var target = (await transport.DescribeAsync()) with { HomeDirectory = _home };
        var context = new CheckContext(transport, target, _source, new FleetState(target.Hostname));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([new ItemResult(item, ItemState.Missing, "")], context);
        plan.Refused.Should().BeEmpty();
        var preview = await fixer.PreviewAsync(plan, context);
        return (await fixer.ApplyAsync(plan, context), preview);
    }

    /// <summary>A missing mise tool: its fix writes mise's config and runs mise's after_ install script, which installs what
    /// the config on disk lists. Named in one apply, chezmoi ran the script first (it applies named targets in path order,
    /// and ~/.chezmoiscripts sorts before ~/.config), so mise found no config and installed nothing. The files' run comes
    /// first now, and the script sees the config.</summary>
    [TestMethod]
    public async Task Mises_install_script_runs_after_its_config_is_written()
    {
        Source("dot_config/mise/config.toml", "[tools]\n");
        var seen = Path.Combine(_dir.FullName, "config-there");
        var config = Path.Combine(_home, ".config/mise/config.toml");
        Source(".chezmoiscripts/run_onchange_after_install-mise-tools.sh",
            $"#!/bin/sh\n# stands in for: mise install\nif [ -f '{config}' ]; then echo True; else echo False; fi > '{seen}'\n");

        var (outcome, _) = await FixAsync(Item(new SpecItem("node", ItemKind.Package) { Backend = PackageBackend.Mise }, new NativeEntry("node")));

        outcome.Ok.Should().BeTrue(outcome.Summary + "\n" + outcome.Output);
        File.ReadAllText(config).Should().Be("[tools]\n");
        File.ReadAllText(seen).Trim().Should().Be("True", "mise's install script runs once its config is written");
    }

    /// <summary>Two folders missing: both made, and nothing else the source has in them: not another file, not a script.</summary>
    [TestMethod]
    public async Task A_dotfile_two_missing_folders_deep_is_written_and_nothing_else_in_them_is()
    {
        Source("dot_config/mise/config.toml", "[tools]\n");
        Source("dot_config/other.toml", "other = true\n");
        var marker = Path.Combine(_dir.FullName, "script-ran");
        Source("dot_config/mise/run_inside.sh", $"#!/bin/sh\ntouch '{marker}'\n");

        var (outcome, preview) = await FixAsync(".config/mise/config.toml");

        preview.Should().Contain("+[tools]").And.NotContain("couldn't preview");
        outcome.Ok.Should().BeTrue(outcome.Summary + "\n" + outcome.Output);
        File.ReadAllText(Path.Combine(_home, ".config/mise/config.toml")).Should().Be("[tools]\n");
        File.Exists(Path.Combine(_home, ".config/other.toml")).Should().BeFalse("only the folder is applied, not what's in it");
        File.Exists(marker).Should().BeFalse("a script in a folder made for the fix isn't run");
    }

    /// <summary>A symlinked ~/.config stays a symlink, and the file is written through it: --parent-dirs would have replaced
    /// the link with an empty folder.</summary>
    [TestMethod]
    public async Task A_symlinked_parent_stays_a_symlink_and_the_file_goes_through_it()
    {
        Source("dot_config/mise/config.toml", "[tools]\n");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_dir.FullName, "elsewhere")).FullName;
        File.CreateSymbolicLink(Path.Combine(_home, ".config"), elsewhere);

        var (outcome, _) = await FixAsync(".config/mise/config.toml");

        outcome.Ok.Should().BeTrue(outcome.Summary + "\n" + outcome.Output);
        new FileInfo(Path.Combine(_home, ".config")).LinkTarget.Should().Be(elsewhere);
        File.ReadAllText(Path.Combine(elsewhere, "mise/config.toml")).Should().Be("[tools]\n");
    }

    /// <summary>A private_ folder that's there with other permissions is left as it is: only the missing folder in it is
    /// made. --parent-dirs would have changed it to 0700 unasked.</summary>
    [TestMethod]
    public async Task A_private_folder_already_there_keeps_its_permissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;   // inconclusive already, from Setup
        }

        Source("private_dot_ssh/conf.d/work", "Host work\n");
        var ssh = Directory.CreateDirectory(Path.Combine(_home, ".ssh"));
        File.SetUnixFileMode(ssh.FullName, (UnixFileMode)0b111_101_101);

        var (outcome, _) = await FixAsync(".ssh/conf.d/work");

        outcome.Ok.Should().BeTrue(outcome.Summary + "\n" + outcome.Output);
        File.ReadAllText(Path.Combine(_home, ".ssh/conf.d/work")).Should().Be("Host work\n");
        File.GetUnixFileMode(ssh.FullName).Should().Be((UnixFileMode)0b111_101_101);
    }

    /// <summary><see cref="LocalTransport"/>, with every command run as this chezmoi with its own home, config, state and
    /// cache under <paramref name="dir"/>, and HOME and XDG_* there too.</summary>
    private sealed class IsolatedChezmoi(string chezmoi, string dir, string home) : ITransport
    {
        private readonly LocalTransport _local = new();

        public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => _local.DescribeAsync(ct);

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default)
        {
            Path.GetFileName(request.Executable).Should().Be("chezmoi", "nothing but chezmoi is run here");
            var config = Path.Combine(dir, "chezmoi.toml");
            if (!File.Exists(config))
            {
                File.WriteAllText(config, "");
            }

            return _local.RunAsync(request with
            {
                Executable = chezmoi,
                Arguments = ["--destination", home, "--config", config, "--persistent-state", Path.Combine(dir, "state.boltdb"),
                    "--cache", Path.Combine(dir, "cache"), .. request.Arguments],
                Environment = new Dictionary<string, string>
                {
                    ["HOME"] = Path.Combine(dir, "env-home"),
                    ["XDG_CONFIG_HOME"] = Path.Combine(dir, "xdg-config"),
                    ["XDG_DATA_HOME"] = Path.Combine(dir, "xdg-data"),
                    ["XDG_CACHE_HOME"] = Path.Combine(dir, "xdg-cache"),
                    ["XDG_STATE_HOME"] = Path.Combine(dir, "xdg-state"),
                },
                Timeout = TimeSpan.FromSeconds(20),
            }, ct);
        }

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) => _local.ReadFileAsync(path, ct);

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => _local.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => _local.DeleteFileAsync(path, ct);

        public Task<PathKind> GetPathKindAsync(string path, CancellationToken ct = default) => _local.GetPathKindAsync(path, ct);
    }
}
