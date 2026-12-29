using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A known OS setting: what to run to see whether it's in place, and to put it there.</summary>
/// <param name="Id">A name for it in the spec.</param>
/// <param name="Os"><c>macos</c> or <c>windows</c>.</param>
/// <param name="Category">The heading it's listed under.</param>
/// <param name="Title">What it is, with the value it sets.</param>
/// <param name="Description">What it does, in its source's words.</param>
/// <param name="Tested">The newest OS version its source says it was tested on, when it says.</param>
/// <param name="Check">A command that exits 0 when it's in place.</param>
/// <param name="Set">A command that puts it in place; empty for an administrator action and for one only a person can change (<paramref name="ByHand"/>).</param>
/// <param name="Undo">What it writes, as data, for saving the value before it's set and putting it back (<see cref="SettingUndo"/>).</param>
/// <param name="Choice">The value named by this choice in a local setting's choices (Windows or macOS).</param>
/// <param name="DefaultChoice">The choice that is the OS's usual default (Windows 11's, or macOS's), the same for each of the setting's choices.</param>
/// <param name="MachineSlot">Only for built-in administrator actions. No editable set script.</param>
/// <param name="ByHand">For a setting the OS lets only a person change: what to open and choose, in place of a set command.</param>
/// <param name="Version">Which version of the tweak, from 1. A published version never changes; a change is a new version.</param>
public sealed record Tweak(string Id, string Os, string Category, string Title, string Description, string? Tested, string Check, string Set,
    TweakUndo? Undo = null, string? Choice = null, string? DefaultChoice = null, string? MachineSlot = null, int Version = 1,
    TweakByHand? ByHand = null)
{
    public string Slot => MachineSlot ?? Undo?.Slot ?? ByHand?.Slot ?? Id;

    /// <summary>A chezmoi script puts it in place, rather than an administrator action or a person.</summary>
    [JsonIgnore]
    public bool HasScript => MachineSlot is null && ByHand is null;

    /// <summary>How a spec names this version (<c>tweak:</c>).</summary>
    [JsonIgnore]
    public LibraryRef Ref => new(Id, Version);
}

/// <summary>How a person makes a choice the OS doesn't let apps write. HermitCrab checks it, says what to choose and opens
/// the page; it never tries the write.</summary>
/// <param name="Slot">The name the setting's choices share, as <see cref="TweakUndo.Slot"/> is for the ones a script sets.</param>
/// <param name="Page">The page of Windows Settings to open: an <c>ms-settings:</c> address and nothing else (<see cref="Processes.SettingsPage"/>).</param>
/// <param name="Instructions">Where the choice is and what to pick, for when it isn't in place.</param>
public sealed record TweakByHand(string Slot, string Page, string Instructions);

/// <summary>What a tweak writes, so the value before it can be saved and put back.</summary>
/// <param name="Slot">The name the previous value is saved under: tweaks that write the same thing share it.</param>
/// <param name="Domain">macOS: the <c>defaults</c> domain.</param>
/// <param name="Key">macOS: the key in it.</param>
/// <param name="CurrentHost">macOS: written with <c>-currentHost</c>.</param>
/// <param name="Restart">macOS: the app its <c>set</c> restarts (<c>killall Finder</c>) so the value takes effect, best effort: with
/// nobody logged in it isn't running, which fails neither the set nor the undo. Null for none.</param>
/// <param name="Registry">Windows: each registry value it writes.</param>
/// <param name="Activate">macOS: its <c>set</c> makes the value live with <see cref="SettingUndo.ActivateScript"/>, as Undo
/// then does, since <c>defaults write</c> alone only saves it until the next sign-in. A HermitCrab from before this field
/// skips the entry.</param>
/// <param name="Unset">macOS, with <paramref name="Activate"/>: the value macOS acts on while the key isn't set, an integer
/// or a boolean as macOS stores it. Undo writes and activates it before deleting the key, since deleting and activating
/// leaves the value from before.</param>
public sealed record TweakUndo(string Slot, string? Domain = null, string? Key = null, bool CurrentHost = false, string? Restart = null, IReadOnlyList<RegistryValue>? Registry = null,
    bool Activate = false, UnsetValue? Unset = null);

/// <summary>What <see cref="TweakUndo.Unset"/> writes: <c>5</c> in the library is <c>-int 5</c>, <c>false</c> is
/// <c>-bool false</c>. A HermitCrab whose <c>unset</c> was only an integer skips an entry with a boolean one, and keeps the
/// version before it.</summary>
/// <param name="Type"><c>int</c> or <c>bool</c>.</param>
/// <param name="Value">As <c>defaults write</c> takes it: digits, or <c>true</c> or <c>false</c>.</param>
[JsonConverter(typeof(UnsetValueConverter))]
public sealed record UnsetValue(string Type, string Value)
{
    /// <summary><c>defaults write</c>'s type and value.</summary>
    public IReadOnlyList<string> Arguments => ["-" + Type, Value];

    public static implicit operator UnsetValue(int value) => new("int", value.ToString(CultureInfo.InvariantCulture));

    public static implicit operator UnsetValue(bool value) => new("bool", value ? "true" : "false");
}

/// <summary>Reads <see cref="UnsetValue"/> from a JSON integer or boolean, and nothing else.</summary>
public sealed class UnsetValueConverter : JsonConverter<UnsetValue>
{
    public override UnsetValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Number when reader.TryGetInt32(out var number) => number,
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw new JsonException("unset is an integer or a boolean."),
    };

    public override void Write(Utf8JsonWriter writer, UnsetValue value, JsonSerializerOptions options)
    {
        if (value.Type == "bool")
        {
            writer.WriteBooleanValue(value.Value == "true");
        }
        else
        {
            writer.WriteNumberValue(int.Parse(value.Value, CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>One registry value a Windows tweak writes.</summary>
/// <param name="Path">The key, as PowerShell names it: <c>HKCU:\Software\…</c>.</param>
/// <param name="Name">The value's name.</param>
/// <param name="Type"><c>DWord</c> or <c>String</c>.</param>
/// <param name="Original">Fallback for Undo without a snapshot. The local default or WinUtil's original value, null for removal.</param>
public sealed record RegistryValue(string Path, string Name, string Type, string? Original);

/// <summary>The settings library: the <c>settings</c> in <see cref="LibraryLoader.Current"/> (<c>tools/update-tweaks.py</c>
/// generates them), and on Windows the administrator actions built into HermitCrab (<see cref="MachineSetting"/>).</summary>
public static class TweakCatalog
{
    /// <summary>The newest version of each tweak for <paramref name="os"/>: what the add screen offers. None yet for Linux,
    /// and none of <see cref="MachineSetting.RetiredScripts"/>, which stay in the library for the specs that pin them.</summary>
    public static IReadOnlyList<Tweak> For(TargetOs os) => For(os, LibraryLoader.Current);

    internal static IReadOnlyList<Tweak> For(TargetOs os, LibraryFile library) =>
        [.. AllVersions(os, library).Where(t => !MachineSetting.RetiredScripts.ContainsKey(t.Id))
            .GroupBy(t => t.Id, StringComparer.Ordinal).Select(g => g.MaxBy(t => t.Version)!)];

    /// <summary>The picker adds administrator actions to the ordinary script-backed catalog on Windows.</summary>
    public static IReadOnlyList<Tweak> LibraryFor(TargetOs os) => LibraryFor(os, LibraryLoader.Current);

    public static IReadOnlyList<Tweak> LibraryFor(TargetOs os, LibraryFile library) =>
        os == TargetOs.Windows ? [.. For(os, library), .. (library.WindowsSettings?.Actions() ?? MachineSetting.Library)] : For(os, library);

    /// <summary>The tweak <paramref name="setting"/> was added from: the add screen records its id and version
    /// (<c>tweak: id@2</c>; a bare id is version 1) when it adds one from the library. Every published version stays in
    /// the library unchanged, so a setting added from an earlier version keeps its link, and its Undo, when there's a
    /// newer one. Null for a setting written by hand, even one that reuses a library check, and for one whose check no
    /// longer is that version's, since then it may not be the same setting any more.</summary>
    public static Tweak? ForSetting(SpecItem setting, TargetOs os) => ForSetting(setting, os, LibraryLoader.Current);

    public static Tweak? ForSetting(SpecItem setting, TargetOs os, LibraryFile library) =>
        setting.Kind == ItemKind.Setting && setting.Tweak is { Length: > 0 } id
        && (os == TargetOs.Windows ? AllVersions(os, library).Concat(MachineSetting.Library) : AllVersions(os, library))
            .FirstOrDefault(t => t.Id == id && t.Version == setting.TweakVersion) is { } tweak
        && string.Equals(tweak.Check, setting.Check?.Trim(), StringComparison.Ordinal)
            ? tweak
            : null;

    /// <summary>What a person does for <paramref name="setting"/>, when it's a library setting only a person can change; null
    /// for any other, and for one given a script of its own.</summary>
    public static TweakByHand? ByHandFor(SpecItem setting, TargetOs os, LibraryFile? library = null) =>
        setting.Apply is null ? ForSetting(setting, os, library ?? LibraryLoader.Current)?.ByHand : null;

    /// <summary>The highest version of the setting <paramref name="setting"/> is pinned to that's above its pin, for the
    /// person to review; null when there's none, and for a setting that isn't pinned to a library one
    /// (<see cref="ForSetting(SpecItem, TargetOs)"/>), an administrator action, or one no longer offered. Only ever a
    /// higher version: a library never moves a pin down.</summary>
    public static Tweak? Newer(SpecItem setting, LibraryFile? library = null)
    {
        library ??= LibraryLoader.Current;
        if (setting.Os is not [var os] || ForSetting(setting, os, library) is not { MachineSlot: null } pinned
            || MachineSetting.RetiredScripts.ContainsKey(pinned.Id))
        {
            return null;
        }

        return AllVersions(os, library).Where(t => t.Id == pinned.Id && t.Version > pinned.Version && t.MachineSlot is null).MaxBy(t => t.Version);
    }

    private static IEnumerable<Tweak> AllVersions(TargetOs os, LibraryFile library)
    {
        var name = os.ToString().ToLowerInvariant();
        return library.Settings.Where(t => t.Os == name);
    }

    /// <summary>Every word of <paramref name="query"/> appears in the tweak's category, title or description.</summary>
    public static bool Matches(Tweak tweak, string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            tweak.Category.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(word, StringComparison.OrdinalIgnoreCase));
}
