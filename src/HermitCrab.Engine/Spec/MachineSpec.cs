using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>What a machine should have: the parsed <c>hermitcrab.yaml</c>.</summary>
public sealed record MachineSpec(IReadOnlyList<SpecItem> Items);

/// <summary>The item kinds. See the spec's kind table for who checks and who fixes each.</summary>
public enum ItemKind
{
    /// <summary>Listed in a backend's native file. The spec can add a note and first-run setup.</summary>
    Package,

    /// <summary>A chezmoi-managed file; the spec entry only adds a note.</summary>
    Dotfile,

    /// <summary>An OS setting with its own <c>check</c> command and <c>apply</c> script.</summary>
    Setting,

    /// <summary>A step only a person can do; the user ticks it.</summary>
    Manual,

    /// <summary>Something wanted but not automated yet; becomes a <see cref="Setting"/> once it is.</summary>
    Wish,

    /// <summary>A dev runtime (Node, Python, .NET, Rust, Go) and who installs it: mise, fnm or the official installer.
    /// That tool checks it, a chezmoi script installs it, and no other install of the runtime should be there.</summary>
    Toolchain,

    /// <summary>Where one of Windows' own folders (Documents, Downloads…) or Dropbox's folder lives, when that isn't the
    /// home folder: <c>C:\Data\Documents</c>. Windows only. A chezmoi script moves a known folder; only a person moves
    /// Dropbox's. See <see cref="Folders.WindowsFolders"/>.</summary>
    Folder,

    /// <summary>A font kept in the repo's <c>fonts/</c> folder, which lists it; the spec entry only adds a note, an
    /// <c>os</c> or <c>profiles</c>. A chezmoi script installs it for this user. See <see cref="Fonts.RepoFonts"/>.</summary>
    Font,
}

/// <summary>Which package manager owns a <see cref="ItemKind.Package"/> item.</summary>
public enum PackageBackend
{
    Brew,
    Winget,

    /// <summary>mise's global config, <c>~/.config/mise/config.toml</c>: dev tools and their versions, on every OS.</summary>
    Mise,
}

/// <summary>Who installs a <see cref="ItemKind.Toolchain"/>'s runtime (<c>via:</c>). Which ones a runtime offers, and on
/// which OSes, is <see cref="Toolchains.RuntimeCatalog"/>'s to say.</summary>
public enum ToolchainInstaller
{
    /// <summary>A <c>[tools]</c> entry in mise's config, checked and installed by mise like any mise tool.</summary>
    Mise,

    /// <summary>fnm, Node only: <c>fnm install</c> and <c>fnm default</c>.</summary>
    Fnm,

    /// <summary>The vendor's own installer: a WinGet package on Windows; on macOS a per-user script where the vendor
    /// has one (dotnet-install, rustup), otherwise its <c>.pkg</c>.</summary>
    Official,
}

/// <summary>Where an item can be checked and fixed from.</summary>
public enum SessionRequirement
{
    /// <summary>Any session, including SSH.</summary>
    Any,

    /// <summary>Only from a logged-in desktop session (GUI <c>defaults</c>, <c>mas</c>, TCC-protected state).
    /// Over SSH or headless the item reports "can't check here" instead of a false failure.</summary>
    Local,
}

/// <summary>A 1-based line and column in the spec file.</summary>
public readonly record struct SourceLocation(int Line, int Column)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Line}:{Column}";
}

/// <summary>One entry in <c>hermitcrab.yaml</c>.</summary>
/// <param name="Id">Unique within the spec. For packages it is the package's name in the native file
/// (<c>ghostty</c> in the Brewfile, <c>Microsoft.PowerToys</c> in the WinGet YAML).</param>
/// <param name="Kind">See <see cref="ItemKind"/>.</param>
public sealed record SpecItem(string Id, ItemKind Kind)
{
    /// <summary>The OSes this item applies to. Empty means every OS.</summary>
    public IReadOnlyList<TargetOs> Os { get; init; } = [];

    /// <summary>Why this item exists, in the user's words.</summary>
    public string? Note { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: the command that exits 0 when the setting is in place.</summary>
    public string? Check { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: the script, run through chezmoi, that puts it in place.</summary>
    public string? Apply { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: what the check should find, for display beside what it actually
    /// printed ("expected vs got"). Display only: the check's exit code still decides the state.</summary>
    public string? Expected { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: the settings-library tweak it was added from, when the add screen added
    /// it from there. Only a setting that records one, with that tweak's check, can be undone.</summary>
    public string? Tweak { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: which version of <see cref="Tweak"/> (<c>tweak: id@2</c>); 1 when the spec
    /// names none.</summary>
    public int TweakVersion { get; init; } = 1;

    /// <summary><see cref="ItemKind.Package"/>: the library recipe that supplies its setup check and launch command
    /// (<c>recipe: tailscale@1</c>). Its own <see cref="SetupCheck"/> and <see cref="SetupLaunch"/> win over the recipe's.</summary>
    public Library.LibraryRef? Recipe { get; init; }

    /// <summary><see cref="ItemKind.Package"/>: which package manager's file lists it. On a
    /// <see cref="ItemKind.Toolchain"/> the catalog sets it when the choice lives in one of those files (mise's config, the
    /// WinGet configuration), so that file's backend checks it; the spec never names it there.</summary>
    public PackageBackend? Backend { get; init; }

    /// <summary>Numbered machine setup stages run in ascending order before the ordinary apply.</summary>
    public int? Stage { get; init; }

    /// <summary>After installation: 0 when configured, 1 when a person still has work to do. As the spec writes it: a
    /// <see cref="Recipe"/>'s is on the catalog item (<see cref="Catalog.CatalogItem.SetupCheck"/>).</summary>
    public string? SetupCheck { get; init; }

    /// <summary>Optional command to open the app when the user accepts the setup prompt.</summary>
    public string? SetupLaunch { get; init; }

    /// <summary>Require a successful setup check before applying the rest of the machine.</summary>
    public bool SetupWait { get; init; }

    /// <summary>Cloud folder and relative paths to read in order before the next stage.</summary>
    public string? SyncRoot { get; init; }

    public IReadOnlyList<string> SyncFirst { get; init; } = [];

    /// <summary><see cref="ItemKind.Toolchain"/>: the runtime, as <see cref="Toolchains.RuntimeCatalog"/> names it (<c>node</c>).</summary>
    public string? Runtime { get; init; }

    /// <summary><see cref="ItemKind.Toolchain"/>: who installs it.</summary>
    public ToolchainInstaller? Via { get; init; }

    /// <summary><see cref="ItemKind.Toolchain"/>: the version, as its installer takes it (<c>24</c>, <c>3.14</c>, <c>stable</c>).</summary>
    public string? Version { get; init; }

    /// <summary><see cref="ItemKind.Toolchain"/>: which of the choice's installers, where it has more than one (.NET's
    /// official is <c>system</c>, Microsoft's <c>.pkg</c>, or <c>user</c>, its per-user script); null for the OS's default.</summary>
    public string? Installer { get; init; }

    /// <summary><see cref="ItemKind.Toolchain"/> through fnm: the one fnm defaults to, where several apply to a machine.
    /// The catalog sets it on the only one there is.</summary>
    public bool Default { get; init; }

    /// <summary><see cref="ItemKind.Dotfile"/>: the target path chezmoi manages, e.g. <c>~/.zshrc</c>.
    /// <see cref="ItemKind.Folder"/>: where the folder goes, e.g. <c>C:\Data\Documents</c>.
    /// <see cref="ItemKind.Font"/>: what it is in the repo, e.g. <c>fonts/JetBrains Mono</c>.</summary>
    public string? Path { get; init; }

    /// <summary><see cref="ItemKind.Folder"/>: which folder, as <see cref="Folders.WindowsFolders.Names"/> names it
    /// (<c>documents</c>, <c>dropbox</c>).</summary>
    public string? Folder { get; init; }

    /// <summary>See <see cref="SessionRequirement"/>.</summary>
    public SessionRequirement Session { get; init; } = SessionRequirement.Any;

    /// <summary>Where the item starts in the spec file.</summary>
    public SourceLocation Location { get; init; }

    /// <summary>The profiles this item applies to (see <see cref="Spec.Profiles"/>). Empty means every profile.</summary>
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>Whether this item applies to <paramref name="os"/> at all.</summary>
    public bool AppliesTo(TargetOs os) => Os.Count == 0 || Os.Contains(os);

    /// <summary>Whether this item applies to a machine of <paramref name="profile"/>; null is a machine with no
    /// profile, which has only what every profile shares.</summary>
    public bool AppliesToProfile(string? profile) => Profiles.Count == 0 || profile is not null && Profiles.Contains(profile, StringComparer.Ordinal);
}
