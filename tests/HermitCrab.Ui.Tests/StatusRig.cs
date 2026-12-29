using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// A status screen over six items in every state (two drifted, one missing, one that can't be checked, a manual
/// step and an ok package), answered by a scripted backend on a fake target. Shared by the view-model tests
/// and the TUI's rendering tests, so both draw the same machine.
/// </summary>
internal static class StatusRig
{
    /// <summary>Answers every check from a table the test can change between checks.</summary>
    public sealed class ScriptedBackend : IBackend
    {
        public Dictionary<string, (ItemState State, string Summary, string? Detail)> Answers { get; } = [];

        /// <summary>The package versions to report beside an item's answer, by id.</summary>
        public Dictionary<string, PackageVersion> Versions { get; } = [];

        /// <summary>What a toolchain's check found, by id: its installer's state and the other installs.</summary>
        public Dictionary<string, ToolchainFindings> Toolchains { get; } = [];

        /// <summary>The ids whose answer says a chezmoi template needed 1Password (<see cref="ItemResult.NeedsOnePassword"/>).</summary>
        public HashSet<string> NeedOnePassword { get; } = [];

        public string Name => "scripted";

        public bool Handles(CatalogItem item) => item.Kind is not (ItemKind.Manual or ItemKind.Wish);

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => Answers.TryGetValue(i.Id, out var a)
                ? new ItemResult(i, a.State, a.Summary) { Detail = a.Detail, Version = Versions.GetValueOrDefault(i.Id), Toolchain = Toolchains.GetValueOrDefault(i.Id), NeedsOnePassword = NeedOnePassword.Contains(i.Id) }
                : new ItemResult(i, ItemState.Ok, "fine") { Version = Versions.GetValueOrDefault(i.Id), Toolchain = Toolchains.GetValueOrDefault(i.Id) })]);
    }

    public sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    public static readonly DateTimeOffset Noon = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    public static readonly CatalogItem Zshrc = Catalog(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc", Note = "Shell setup." }, ".zshrc");
    public static readonly CatalogItem Caps = Catalog(new SpecItem("caps-to-escape", ItemKind.Setting)
    {
        Check = "hidutil property --get UserKeyMapping",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh",
        Expected = "{ Src: 0x700000039 → Dst: 0x700000029 }",
    });
    public static readonly CatalogItem Ghostty = Catalog(new SpecItem("ghostty", ItemKind.Package) { Backend = PackageBackend.Brew }) with { Native = new NativeEntry("ghostty") { Subtype = "cask" } };
    public static readonly CatalogItem Dock = Catalog(new SpecItem("dock-autohide", ItemKind.Setting) { Check = "defaults read com.apple.dock autohide", Session = SessionRequirement.Local });
    public static readonly CatalogItem Signin = Catalog(new SpecItem("1password-signin", ItemKind.Manual));
    public static readonly CatalogItem Git = Catalog(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }) with { Native = new NativeEntry("git") { Subtype = "brew" } };

    public static CatalogItem Catalog(SpecItem item, string? native = null) =>
        new(item, native is null ? null : new NativeEntry(native)) { InSpec = true };

    public sealed record Rig(StatusViewModel Status, ScriptedBackend Backend, FakeTransport Transport, Workspace Workspace, ManualClock Clock);

    /// <param name="ui">Where updates run: in place by default; a UI test passes its UI thread's dispatcher, so a check
    /// it runs can stream results into bound controls.</param>
    /// <param name="items">The machine's items, in place of the usual six.</param>
    /// <param name="host">The target's host name, in place of <c>test-mac</c>.</param>
    /// <param name="profile">This machine's profile, as chezmoi has it.</param>
    /// <param name="repoProfiles">The profiles the repo offers; none by default, as a repo without profiles.</param>
    public static Rig Build(FleetState? fleet = null, StatusOptions? options = null, SessionKind session = SessionKind.Desktop,
        IUiDispatcher? ui = null, IReadOnlyList<CatalogItem>? items = null, string? host = null, string? profile = null,
        IReadOnlyList<string>? repoProfiles = null, TargetOs os = TargetOs.MacOS)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os, Session = session, Hostname = host ?? transport.Target.Hostname };
        var backend = new ScriptedBackend();
        backend.Answers[".zshrc"] = (ItemState.Drifted, "Differs from the source; chezmoi apply would change it.", null);
        backend.Answers["caps-to-escape"] = (ItemState.Drifted, "The check exited 1.", "$ hidutil property --get UserKeyMapping\n(null)");
        backend.Answers["ghostty"] = (ItemState.Missing, "Not installed.", null);
        backend.Answers["dock-autohide"] = (ItemState.CheckFailed, "defaults didn't answer in time and was stopped.", null);
        var context = new CheckContext(transport, transport.Target, "/repo", fleet ?? new FleetState(transport.Target.Hostname)) { Profile = profile };
        var workspace = new Workspace(context, items ?? [Zshrc, Caps, Ghostty, Dock, Signin, Git], [], new SourceRevision("main", "4f2a1c"),
            new Checker([backend, new ManualBackend()])) { RepoProfiles = repoProfiles ?? [] };
        var clock = new ManualClock(Noon);
        return new Rig(new StatusViewModel(workspace, ui ?? ImmediateDispatcher.Instance, clock, options), backend, transport, workspace, clock);
    }
}
