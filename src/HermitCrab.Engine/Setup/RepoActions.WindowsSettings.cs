using HermitCrab.Engine.Library;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Only the pin is accepted from the picker. Commands always come from the embedded library.</summary>
public sealed record WindowsChoice(LibraryRef Pin, string Title, string? PreviousTitle = null);

public sealed partial class RepoActions
{
    public string? SettingsProfile => workspace.Profile;

    public string? SettingsProfileProblem => workspace.HasProfiles
        && (SettingsProfile is not { } profile || !Profiles.IsValidName(profile)
            || workspace.RepoProfiles.Count > 0 && !workspace.RepoProfiles.Contains(profile, StringComparer.Ordinal))
        ? "Choose this machine's profile in Settings before saving Windows settings."
        : null;

    public bool SharedSetting(SpecItem item) => workspace.HasProfiles
        && (item.Profiles.Count != 1 || item.Profiles[0] != SettingsProfile);

    public IReadOnlyList<SpecItem> WindowsSettings =>
        [.. workspace.AllItems.Where(i => i.InSpec).Select(i => i.Item).Where(IsWindowsSetting)];

    private static bool IsWindowsSetting(SpecItem item) => item.Kind == ItemKind.Setting && item.AppliesTo(TargetOs.Windows);

    // A reused check or id can be a hand-written setting. Count it as occupying the slot, never as permission to edit it.
    public static bool OccupiesSlot(SpecItem item, IReadOnlyList<Tweak> choices) =>
        TweakCatalog.ForSetting(item, TargetOs.Windows) is { } pin
            ? pin.Slot == choices[0].Slot
            : choices.Any(t => item.Tweak == t.Id || item.Check?.Trim() == t.Check
                || item.Id.Equals(t.Id, StringComparison.OrdinalIgnoreCase) || item.Id.Equals(t.Slot, StringComparison.OrdinalIgnoreCase));

    public bool CanChangeSetting(SpecItem item, Tweak pin) =>
        !SharedSetting(item) &&
        item is { Stage: null, SetupWait: false, SetupLaunch: null, Expected: null, Os: [TargetOs.Windows] }
        && item.Profiles.All(Profiles.IsValidName)
        && (pin.HasScript ? item.Apply == ScriptPath(item.Id, TargetOs.Windows)
            : pin.ByHand is not null ? item.Apply is null : MachineSetting.Matches(item, TargetOs.Windows));

    // What to do about a setting HermitCrab only checks, once it's added.
    private const string OnlyYou = "Windows lets only you change it: press Enter on it, then o, to open Settings.";

    /// <summary>Validate the entire review first. As in Add item, a setting gets a pinned check and, unless it
    /// needs administrator approval or only a person can change it, a chezmoi script with Undo. Publish the spec in one write, after its scripts.</summary>
    public async Task<SetupResult> SaveWindowsSettingsAsync(IReadOnlyList<WindowsChoice> choices, CancellationToken ct = default)
    {
        if (SettingsProfileProblem is { } scopeProblem)
        {
            return new SetupResult(scopeProblem);
        }

        if (TargetOs != TargetOs.Windows || choices.Count == 0)
        {
            return new SetupResult("Choose Windows settings for a valid profile first.");
        }

        var path = RepoPath(SpecLoader.FileName);
        var original = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        var yaml = original ?? "items: []\n";
        var parsed = SpecLoader.Parse(yaml, path);
        if (parsed.Spec is not { } spec || parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new SetupResult($"Fix the errors in {SpecLoader.FileName} first.");
        }

        if (SettingsProfile is null && spec.Items.Any(i => i.Profiles.Count > 0))
        {
            return new SetupResult("Profiles changed. Reload before selecting Windows settings.");
        }

        var items = spec.Items.Where(IsWindowsSetting).ToList();
        if (!items.Select(Fingerprint).Order(StringComparer.Ordinal).SequenceEqual(WindowsSettings.Select(Fingerprint).Order(StringComparer.Ordinal)))
        {
            return new SetupResult("Windows settings changed on disk. Reload before reviewing them again.");
        }

        var library = TweakCatalog.LibraryFor(TargetOs.Windows);
        var slots = new HashSet<string>(StringComparer.Ordinal);
        var expected = new Dictionary<string, SpecItem>(StringComparer.OrdinalIgnoreCase);
        var edits = new List<(SpecItem Entry, IReadOnlyList<(string Key, string? Value)> Keys, SpecItem Expected)>();
        var additions = new List<SpecItem>();
        var scripts = new List<(string Path, string? Before, string After)>();
        foreach (var choice in choices)
        {
            var next = library.FirstOrDefault(t => t.Ref == choice.Pin);
            if (next is null || !slots.Add(next.Slot))
            {
                return new SetupResult($"Missing or duplicate choice {choice.Pin}. Review the selection again.");
            }

            var group = library.Where(t => t.Slot == next.Slot).ToList();
            var occupants = items.Where(i => OccupiesSlot(i, group) && (SettingsProfile is null || i.AppliesToProfile(SettingsProfile))).ToList();
            var entry = occupants.FirstOrDefault();
            var current = entry is null ? null : TweakCatalog.ForSetting(entry, TargetOs.Windows);
            if (entry is not null && (occupants.Count > 1 || !entry.AppliesToProfile(SettingsProfile)
                || current is null || !CanChangeSetting(entry, current) || current.Id == next.Id
                || current.HasScript != next.HasScript))
            {
                return new SetupResult($"Keeping {entry.Id}. Check its pin, profile and any custom commands before editing it.");
            }

            var id = entry?.Id ?? next.Id;
            // Profiles can request the same choice independently. Their scripts must also be distinct
            // after Windows path normalization (for example, periods in a profile become dashes).
            if (entry is null && SettingsProfile is { } active)
            {
                var stem = $"{next.Id}-{active}";
                id = stem;
                for (var n = 2; spec.Items.Any(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(i.Apply, ScriptPath(id, TargetOs.Windows), StringComparison.OrdinalIgnoreCase)); n++)
                {
                    id = $"{stem}-{n}";
                }
            }

            if (entry is null && spec.Items.Any(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                return new SetupResult($"{id} already exists. Nothing was written.");
            }

            var apply = next.HasScript ? ScriptPath(id, TargetOs.Windows) : null;
            var updated = (entry ?? new SpecItem(id, ItemKind.Setting)
            {
                Os = [TargetOs.Windows], Profiles = SettingsProfile is { } profile ? [profile] : [], Apply = apply,
            }) with
            {
                Check = next.Check.Trim(), Tweak = next.Id, TweakVersion = next.Version,
                Note = entry?.Note is { } note && note != current!.Title && note != choice.PreviousTitle
                    ? note : choice.Title,
            };
            if (!expected.TryAdd(id, updated))
            {
                return new SetupResult($"Two choices would replace {id}. Nothing was written.");
            }

            if (entry is null)
            {
                additions.Add(updated);
            }
            else
            {
                edits.Add((entry, [("check", Quote(updated.Check)), ("tweak", Quote(next.Ref.ToString())), ("note", Quote(updated.Note))], updated));
            }

            if (apply is not null)
            {
                var file = RepoPath(apply);
                var before = await Context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false);
                if (scripts.Any(s => s.Path.Equals(file, StringComparison.OrdinalIgnoreCase))
                    || spec.Items.Any(i => i != entry && string.Equals(i.Apply, apply, StringComparison.OrdinalIgnoreCase))
                    || (current is null ? before is not null : before is null || RepoSetup.Lf(before) != WindowsScript(current, updated.Profiles)))
                {
                    return new SetupResult($"Keeping {apply}. It is missing, shared or customized. Nothing was written.");
                }

                scripts.Add((file, before, WindowsScript(next, updated.Profiles)));
            }
        }

        if (edits.Count > 0)
        {
            var (edited, problem) = WithKeys(yaml, edits);
            if (problem is not null)
            {
                return new SetupResult(problem);
            }

            yaml = edited!;
        }

        foreach (var item in additions)
        {
            yaml = WithItem(yaml, ItemKind.Setting, item.Id, item.Note, item.Check, TargetOs.Windows, item.Apply,
                new LibraryRef(item.Tweak!, item.TweakVersion).ToString());
            if (item.Profiles.Count > 0)
            {
                yaml += $"    profiles: [{Quote(item.Profiles[0])}]\n";
            }
        }

        if (ReadBackSpec(yaml, spec, expected, added: true) is { } error)
        {
            return new SetupResult(error);
        }

        var changed = new List<(string Path, string? Text)>();
        try
        {
            foreach (var (file, before, after) in scripts.Append((path, original, yaml)))
            {
                if (await Context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false) != before)
                {
                    throw new IOException($"{Name(file)} changed during save.");
                }

                await Context.Transport.WriteFileAsync(file, after, ct).ConfigureAwait(false);
                changed.Add((file, before));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await RestoreAsync(changed).ConfigureAwait(false);
            return new SetupResult($"Couldn't save Windows settings. {ex.Message} Check the repo before retrying.");
        }

        var count = choices.Count == 1 ? "one Windows setting" : $"{choices.Count} Windows settings";
        var byHand = library.Count(t => t.ByHand is not null && choices.Any(c => c.Pin == t.Ref));
        var nextStep = byHand == choices.Count && byHand == 1 ? OnlyYou
            : byHand == 0 ? "Use f to fix drift."
            : "Use f to fix drift. The ones Windows lets only you change show as manual: press Enter on one, then o, to open Settings.";
        return new SetupResult(null, $"Saved {count} in {SpecLoader.FileName}. Nothing applied. {nextStep}");
    }

    private static string WindowsScript(Tweak tweak, IReadOnlyList<string> profiles)
    {
        var command = tweak.Set.Trim();
        if (tweak.Undo is { } undo)
        {
            command = SettingUndo.SaveScript(undo, TargetOs.Windows) + "\n" + command;
        }

        var script = SetScript(command, TargetOs.Windows);
        return profiles.Count == 0 ? script
            : "{{ if eq (index . \"profile\") " + Quote(profiles.Single()) + " -}}\n" + script + "{{ end -}}\n";
    }
}
