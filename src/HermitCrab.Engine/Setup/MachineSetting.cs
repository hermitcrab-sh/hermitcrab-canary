using System.Globalization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A machine preference is always selected from this fixed list. Neither repository text nor
/// an Undo file can name a program, a key or a value name to run as administrator.</summary>
public sealed partial class MachineSetting
{
    private MachineSetting(string slug, string title, string key, string name, int on, bool defaultOn, string advice,
        bool permission = false, string? policy = null)
    {
        Slot = "windows-" + slug;
        Key = key;
        Name = name;
        Title = title;
        On = on;
        Policy = policy;
        ForUser = false;
        var positive = permission ? "Allowed" : "On";
        var negative = permission ? "Blocked" : "Off";
        if (permission)
        {
            PolicyRead = $"[Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\\{key}', '{name}', $null)";
        }

        Choices = [(1 - on, Choice(1 - on)), (on, Choice(on))];

        Tweak Choice(int value)
        {
            var label = value == on ? positive : negative;
            var check = permission
                ? $"exit [int](-not [object]::Equals({PolicyRead}, {value}))"
                : $"exit [int](-not ((Get-ItemProperty 'HKLM:\\{key}' -ErrorAction SilentlyContinue).'{name}' -eq {value}))";
            return new Tweak($"{Slot}-{label.ToLowerInvariant()}", "windows", "Administrator", $"{title} · {label}",
                advice, null, check, "", Choice: label, DefaultChoice: defaultOn ? positive : negative, MachineSlot: Slot);
        }
    }

    // The blur policy uses an inverted flag. Device permissions allow the user to choose.
    private static readonly MachineSetting[] Settings =
    [
        new("long-paths", "Long paths", @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1, false,
            "Enable long paths for compatible apps working with deep folders. You may need to restart Windows."),
        new("verbose-logon", "Detailed startup and shutdown messages",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "VerboseStatus", 1, false,
            "Turn on to see startup and shutdown progress in detail. Turn off for the usual short messages."),
        new("login-blur", "Sign-in screen blur", @"SOFTWARE\Policies\Microsoft\Windows\System", "DisableAcrylicBackgroundOnLogon", 0, true,
            "Turn off for a clear sign-in background or on to blur it. Organization policies may override this."),
        // Current Windows 11 refuses apps this value even elevated (community reports name the UserChoice Protection
        // Driver); the write is still tried, since it works where that isn't so, and a refusal names the policy to set.
        new("widgets", "Widgets", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 1, true,
            "Windows 11 Pro or higher. Allow or block the Widgets board and taskbar entry for everyone. If Windows won't let apps set it, Group Policy can.",
            permission: true, policy: "Windows Components › Widgets › Allow widgets"),
        new("clipboard-history", "Clipboard history", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory", 1, true,
            "Windows Pro or higher. Allow users to opt into Win+V history or block it on shared PCs. Ordinary paste still works.", permission: true),
        new("clipboard-sync", "Cross-device clipboard sync", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard", 1, true,
            "Windows Pro or higher. Allow users to opt into syncing copied text or block sync to keep it on this PC.", permission: true),
        // The signed-in user's own policy (Settings Page Visibility, User Configuration): Windows lets only administrators
        // write under HKCU's Policies keys. Microsoft documents "hide:" and "showonly:", not "show:", so On takes the value
        // out rather than writing one.
        // Its own ids: the library's published windows-hide-settings-home-on and -off are the old script settings, and a pin
        // must mean one thing (RetiredScripts).
        new("settings-home-page", "Settings Home Page", @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "SettingsPageVisibility",
            text: "hide:home", present: "Off", absent: "On",
            advice: "Show or hide the Home page of the Settings app for your account. Windows keeps it as a policy, so changing it needs administrator approval."),
        .. WindowsPolicies(),
    ];

    // One REG_SZ value of the signed-in user's own hive: `text` (as 1) for the `present` choice, no value at all for the
    // `absent` one, which is the default.
    private MachineSetting(string slug, string title, string key, string name, string text, string present, string absent, string advice)
    {
        Slot = "windows-" + slug;
        Key = key;
        Name = name;
        Title = title;
        Text = text;
        ForUser = true;
        Choices = [(null, Choice(null, absent)), (1, Choice(1, present))];

        Tweak Choice(int? value, string label)
        {
            var read = $"(Get-ItemProperty 'HKCU:\\{key}' -ErrorAction SilentlyContinue).'{name}'";
            var check = value is null ? $"exit [int]($null -ne {read})" : $"exit [int](-not ({read} -eq '{text}'))";
            return new Tweak($"{Slot}-{label.ToLowerInvariant()}", "windows", "Administrator", $"{title} · {label}",
                advice, null, check, "", Choice: label, DefaultChoice: absent, MachineSlot: Slot);
        }
    }

    internal string Slot { get; }

    /// <summary>The key, under HKLM, or for <see cref="ForUser"/> under the signed-in user's own hive.</summary>
    internal string Key { get; }

    internal string Name { get; }

    /// <summary>The value is in the signed-in user's own hive (<c>HKU\&lt;their SID&gt;</c>, never HKCU: an elevated reg.exe may
    /// run as another account, the administrator whose password was typed), and it's for that account alone.</summary>
    internal bool ForUser { get; }

    /// <summary>A REG_SZ setting's one string, which reads as 1; null for a DWORD setting.</summary>
    internal string? Text { get; }

    private string Title { get; }
    private int On { get; }

    // The Group Policy that sets it, under Administrative Templates, for a value Windows refuses apps. Only this fixed
    // list has one: nothing from a repository can supply what the person is told to do.
    private string? Policy { get; }
    private string? PolicyRead { get; }
    private IReadOnlyList<(int? Value, Tweak Choice)> Choices { get; }

    internal static IEnumerable<Tweak> Library => Settings.SelectMany(s => s.Choices.Select(c => c.Choice));

    /// <summary>Who a built-in setting is for, as its question and outcome say it: <c>all users</c>, or <c>your account</c>
    /// for one in the signed-in user's own hive.</summary>
    public static string Who(SpecItem item) => For(item)?.ForUser == true ? "your account" : "all users";

    public static bool IsUserPolicy(Tweak tweak) => Settings.Any(s => s.ForUser && s.Slot == tweak.MachineSlot);

    private static MachineSetting? For(SpecItem item) => Settings.FirstOrDefault(s => s.Choices.Any(c => c.Choice.Id == item.Tweak));

    /// <summary>Library settings, all published at version 1, whose scripts write a Policies key, which Windows lets only
    /// administrators change, so for everyone else they fail with "Access to the registry key … is denied". They stay in the
    /// library, since a published version never goes away and specs pin them, but the Add screen no longer offers them
    /// (<see cref="TweakCatalog.For(TargetOs)"/>), and a fix says this instead of running one.</summary>
    internal static readonly IReadOnlyDictionary<string, string> RetiredScripts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["windows-hide-settings-home-on"] = HomePageMoved,
        ["windows-hide-settings-home-off"] = HomePageMoved,
        ["windows-standby-fix-on"] = StandbyGone,
        ["windows-standby-fix-off"] = StandbyGone,
        ["windows-new-outlook-on"] = "This writes Outlook policies only an administrator can change, and Microsoft documents those two values as "
            + "turning the move to the new Outlook off, so HermitCrab's library no longer offers it. Remove it from the spec (press del on it).",
    };

    private const string HomePageMoved = "Windows keeps the Settings Home Page as a policy, which only an administrator can change, so this "
        + "setting's script fails for a normal account. Remove it from the spec (press del on it) and add \"Settings Home Page\" again from "
        + "the library, where it's now an Administrator setting (windows-settings-home-page-on or -off): pressing f on it then asks "
        + "Windows for administrator approval.";

    private const string StandbyGone = "This writes a power policy under your account's Policies key, which only an administrator can "
        + "change, and Microsoft documents that policy only for the whole PC, so HermitCrab's library no longer offers it. Remove it "
        + "from the spec (press del on it).";

    /// <summary>Why a setting from <see cref="RetiredScripts"/> isn't fixed, whichever version it pins; null for any other.</summary>
    public static string? Retired(SpecItem item, TargetOs os) =>
        os == TargetOs.Windows && item.Kind == ItemKind.Setting && item.Tweak is { } id && RetiredScripts.TryGetValue(id, out var why)
            ? why
            : null;

    /// <summary>What a check says of one that isn't in place.</summary>
    public const string NotInPlace = "Not set as the spec says. It needs administrator approval: on the Windows desktop, press f on it in HermitCrab.";

    /// <summary>Why a fix, setup or <c>hermitcrab fix</c> never sets one: only its own yes in HermitCrab elevates reg.exe.</summary>
    public const string OnlyItsOwnYes = "It needs administrator approval, which HermitCrab asks Windows for only when you press f on it on the Windows desktop.";

    /// <summary>What a refused or unkept write says of a setting Windows doesn't let apps change: the policy to set by hand.</summary>
    internal string? ByHand(int? value) => Policy is null ? null
        : "Windows doesn't let apps change this one. Set it yourself: Edit group policy › Computer Configuration › Administrative "
          + $"Templates › {Policy}: {(value is null ? "Not Configured" : value == On ? "Enabled" : "Disabled")}. Then press r.";

    private string Refusal(RegistryWrite write, int? desired) => write switch
    {
        { ExitCode: null } => write.NotRun ?? "Windows could not start the registry tool.",
        _ when ByHand(desired) is { } byHand => byHand,
        { ExitCode: not 0 } => $"Windows refused the change even as an administrator: reg.exe exited {write.ExitCode}. "
            + "Group Policy or device management may still be able to set it.",
        _ => "reg.exe finished, but Windows didn't keep the value. Group Policy or device management may be setting it.",
    };

    // Report an absent policy by its slot alone. A failed read must not look like an unconfigured policy.
    internal static IEnumerable<string> UnconfiguredChecks => Settings.Where(s => s.PolicyRead is not null)
        .Select(s => $"try {{ if ($null -eq {s.PolicyRead}) {{ '{s.Slot}' }} }} catch {{ }}");

    public static bool Matches(SpecItem item, TargetOs os) =>
        os == TargetOs.Windows && item is { Kind: ItemKind.Setting, Apply: null, Stage: null, SetupWait: false, SetupLaunch: null }
        && IsChoice(item.Tweak, item.TweakVersion, item.Check);

    // Administrator actions have one version, the one compiled in.
    internal static bool IsChoice(string? id, int version, string? check) =>
        id is not null && version == 1 && Library.Any(t => t.Id == id && t.Check == check?.Trim());

    /// <summary>reg.exe's arguments: the value set, or deleted for null. <paramref name="sid"/> is the signed-in user's, for
    /// a setting of their own hive.</summary>
    internal string[] Arguments(int? value, string? sid = null)
    {
        if (!Permits(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        var path = !ForUser ? @"HKLM\" + Key
            : sid is not null && UserSid().IsMatch(sid) ? $@"HKU\{sid}\{Key}"
            : throw new ArgumentException("Not a user's SID.", nameof(sid));
        return (value, Text) switch
        {
            (null, _) => ["delete", path, "/v", Name, "/f", "/reg:64"],
            (1, { } text) => ["add", path, "/v", Name, "/t", "REG_SZ", "/d", text, "/f", "/reg:64"],
            (int number, null) => ["add", path, "/v", Name, "/t", "REG_DWORD", "/d", number.ToString(CultureInfo.InvariantCulture), "/f", "/reg:64"],
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
    }

    // A user's SID as Windows writes it: S-1-5-21-…, digits and dashes only, so it can only name a hive under HKU.
    [System.Text.RegularExpressions.GeneratedRegex(@"^S-1-5-21(-[0-9]+){1,14}$")]
    private static partial System.Text.RegularExpressions.Regex UserSid();

    public static Task<MachineSettingPlan> PlanAsync(ITransport transport, TargetInfo target, SpecItem item, bool undo) =>
        transport is LocalTransport && OperatingSystem.IsWindows()
            ? PlanAsync(transport, target, item, undo, new WindowsMachineRegistry())
            : Task.FromResult(new MachineSettingPlan("Open HermitCrab on the local Windows desktop."));

    internal static async Task<MachineSettingPlan> PlanAsync(ITransport transport, TargetInfo target, SpecItem item, bool undo, IMachineRegistry registry)
    {
        if (!target.HasDesktopSession || !Matches(item, target.Os))
        {
            return new("This action requires an unchanged built-in setting and a local Windows desktop.");
        }

        var setting = For(item)!;
        var (value, choice) = setting.Choices.Single(pair => pair.Choice.Id == item.Tweak);
        var sid = setting.ForUser ? registry.UserSid : null;
        if (setting.ForUser && (sid is null || !UserSid().IsMatch(sid)))
        {
            return new($"Couldn't tell which account is signed in, so {setting.Title} isn't changed.");
        }

        var file = BackendResults.Combine(SettingUndo.Folder(target), setting.Slot + ".machine", target);
        var saved = await transport.ReadFileAsync(file).ConfigureAwait(false);
        int? previous = saved switch { "absent" or null => null, "0" => 0, "1" => 1, "2" => 2, "3" => 3, _ => IMachineRegistry.UnsupportedType };
        if (saved is not null && !setting.Permits(previous))
        {
            return new($"Can't read the saved value for {setting.Title}. Nothing changed.");
        }

        if (undo && saved is null)
        {
            return new($"No value was saved for {setting.Title} on this PC.");
        }

        var before = registry.Read(setting);
        if (setting.RequiresExistingService && before is null)
        {
            return new("Windows AI service startup is unavailable on this PC. Nothing changed.");
        }

        if (!setting.Permits(before))
        {
            return new($"Unexpected value for {setting.Title}. Nothing changed.");
        }

        int? desired = undo ? previous : value;
        if (desired == before)
        {
            return new($"{setting.Title} is already in that state.") { InPlace = true };
        }

        var what = !undo ? choice.Title
            : setting.Choices.FirstOrDefault(c => c.Value == desired).Choice is { } restored ? $"Restore {restored.Title}"
            : desired is null ? $"Remove the {setting.Title} override"
            : $"Restore {setting.Title} to {desired.Value.ToString(CultureInfo.InvariantCulture)}";
        var who = setting.ForUser ? "your account" : "all users";
        return new(what, "reg.exe " + string.Join(' ', setting.Arguments(desired, sid)), async () =>
        {
            if (registry.Read(setting) != before || await transport.ReadFileAsync(file).ConfigureAwait(false) != saved)
            {
                return new("The setting changed. Review it again.");
            }

            if (saved is null)
            {
                await transport.WriteFileAsync(file, before?.ToString(CultureInfo.InvariantCulture) ?? "absent").ConfigureAwait(false);
            }

            var write = await registry.WriteAsync(setting, desired).ConfigureAwait(false);
            var now = registry.Read(setting);
            if (write.ExitCode != 0 || now != desired)
            {
                if (saved is null && now == before)
                {
                    await transport.DeleteFileAsync(file).ConfigureAwait(false);
                }

                return new(setting.Refusal(write, desired));
            }

            if (undo)
            {
                await transport.DeleteFileAsync(file).ConfigureAwait(false);
            }

            return new(null, $"{setting.Title} was {(undo ? "restored" : "applied")} for {who}.");
        })
        {
            Caveat = setting.Policy is not null ? "Windows may refuse apps this one even with approval; if so, the item says which Group Policy to set."
                : setting.ForUser ? "Windows keeps this as a policy, which only an administrator can change, so it asks for administrator approval."
                : null,
            AllUsers = !setting.ForUser,
        };
    }
}

public sealed record MachineSettingPlan(string What, string? Command = null, Func<Task<SetupResult>>? Execute = null)
{
    /// <summary>Nothing to run: the registry already holds the value asked for.</summary>
    public bool InPlace { get; init; }

    /// <summary>What the question says besides: a setting Windows may refuse apps even elevated.</summary>
    public string? Caveat { get; init; }

    /// <summary>It's for everyone on the PC; false for one of the signed-in user's own.</summary>
    public bool AllUsers { get; init; } = true;
}
