using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Catalog;

/// <summary>The native files and lists HermitCrab reads items from, instead of keeping a second list.</summary>
public enum NativeSourceKind
{
    /// <summary>The Brewfile: Homebrew formulae, casks, Mac App Store apps and the like.</summary>
    Brewfile,

    /// <summary>The WinGet configuration YAML.</summary>
    WingetConfiguration,

    /// <summary>The files chezmoi manages (<c>chezmoi managed</c>).</summary>
    Chezmoi,

    /// <summary>mise's global config, <c>~/.config/mise/config.toml</c>, as chezmoi renders it for this machine.</summary>
    MiseConfig,

    /// <summary>The repo's <c>fonts/</c> folder (<see cref="Fonts.RepoFonts"/>).</summary>
    Fonts,
}

/// <summary>One native file, read and parsed. A source that wasn't read on this machine (the WinGet YAML on a
/// Mac) is simply not passed in, and then nothing is reported missing from it.</summary>
/// <param name="Kind">Which kind of file.</param>
/// <param name="Name">How messages name it: "Brewfile", "chezmoi".</param>
/// <param name="Entries">What it lists, in file order.</param>
public sealed record NativeSource(NativeSourceKind Kind, string Name, IReadOnlyList<NativeEntry> Entries)
{
    /// <summary>The item kind and backend this source supplies.</summary>
    internal (ItemKind Kind, PackageBackend? Backend) Supplies => Kind switch
    {
        NativeSourceKind.Brewfile => (ItemKind.Package, PackageBackend.Brew),
        NativeSourceKind.WingetConfiguration => (ItemKind.Package, PackageBackend.Winget),
        NativeSourceKind.MiseConfig => (ItemKind.Package, PackageBackend.Mise),
        NativeSourceKind.Fonts => (ItemKind.Font, null),
        _ => (ItemKind.Dotfile, null),
    };

    /// <summary>The same file read as one profile's (<c>Brewfile.minimal-dev</c>): each entry says so, so its item
    /// applies only to that profile and is checked against that file.</summary>
    public NativeSource ForProfile(string profile) =>
        this with { Entries = [.. Entries.Select(e => e with { File = Name, Profile = profile })] };
}

/// <summary>One thing a native file lists.</summary>
/// <param name="Id">The package name (<c>git</c>, <c>homebrew/cask/ghostty</c>, <c>Microsoft.PowerToys</c>, <c>npm:prettier</c>), or for a
/// dotfile its path relative to the home directory with forward slashes (<c>.config/ghostty/config</c>), or for a font its
/// path in the repo (<c>fonts/JetBrains Mono</c>).</param>
public sealed record NativeEntry(string Id)
{
    /// <summary>The entry's own type within its file: <c>brew</c>, <c>cask</c>, <c>mas</c>, <c>vscode</c>.</summary>
    public string? Subtype { get; init; }

    /// <summary>Where the file says it, when the file has lines to point at.</summary>
    public SourceLocation? Location { get; init; }

    /// <summary>The native file itself says this entry needs a desktop session (<c>mas</c> installs do).</summary>
    public SessionRequirement Session { get; init; } = SessionRequirement.Any;

    /// <summary>The file that lists it, when it isn't the shared Brewfile or WinGet configuration.</summary>
    public string? File { get; init; }

    /// <summary>The profile whose file lists it; null for the shared files.</summary>
    public string? Profile { get; init; }

    /// <summary>The OSes the file itself limits it to (mise's <c>os = ["linux", "macos"]</c>); empty means every OS.</summary>
    public IReadOnlyList<TargetOs> Os { get; init; } = [];

    /// <summary>The versions the file asks for, as the package manager reports them back (<c>22</c>,
    /// <c>prefix:1.21</c>); empty when the file doesn't name versions, as a Brewfile doesn't.</summary>
    public IReadOnlyList<string> Requested { get; init; } = [];

    /// <summary>The WinGet package a Brewfile line says is the same app on Windows, in its comment
    /// (<c>brew "awscli" # winget: Amazon.AWSCLI</c>); null when it names none, or one that isn't a plain WinGet id
    /// (<see cref="PackageLinks"/>).</summary>
    public string? Link { get; init; }

    /// <summary>A <c>mas</c> line's App Store number (<c>mas "Xcode", id: 497799835</c>), which Homebrew installs it by
    /// whatever the name says; null for anything else, or a line without one.</summary>
    public long? AppStoreId { get; init; }

    /// <summary>A font item's files, by path in the repo with forward slashes (<c>fonts/JetBrains Mono/JetBrainsMono-Regular.ttf</c>).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
}
