using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What undoing one setting would do, for a person to read before saying yes.</summary>
/// <param name="ItemId">The setting.</param>
/// <param name="What">What it puts back, in one short line.</param>
/// <param name="Commands">What runs, in order. Empty when HermitCrab can't put the saved value back exactly: then nothing
/// runs, the saved value stays where it is, and <paramref name="Notes"/> say why and where it is.</param>
/// <param name="Notes">More to know: where the value comes from, and that the spec still sets it on the next apply.</param>
/// <param name="Restart">The app the setting's <c>set</c> restarts, restarted the same way afterwards so the value takes
/// effect; an app that isn't running doesn't make the undo fail. Null for none.</param>
/// <param name="SavedFile">The value saved before HermitCrab set it, deleted once it's back, so the next set saves afresh;
/// null when nothing was saved.</param>
public sealed record UndoPlan(
    string ItemId, string What, IReadOnlyList<UninstallCommand> Commands, IReadOnlyList<string> Notes, UninstallCommand? Restart, string? SavedFile)
{
    /// <summary>Everything that runs, the restart last, for showing.</summary>
    [JsonIgnore]
    public IReadOnlyList<UninstallCommand> Shown => Restart is { } restart && CanRun ? [.. Commands, restart] : Commands;

    /// <summary>There's something to run; otherwise the undo is refused and the saved value kept.</summary>
    [JsonIgnore]
    public bool CanRun => Commands.Count > 0;
}

/// <summary>How an undo went, in plain words.</summary>
public sealed record UndoOutcome(bool Ok, string Summary);

/// <summary>
/// Undoing a setting from the settings library (<see cref="TweakCatalog"/>): its chezmoi script saves what was there just
/// before it sets it (<see cref="SaveScript"/>), on this machine, never in the spec repo; Undo puts that back, or the OS's
/// own default when nothing was saved. Only ever for one setting a person picked: nothing here is part of apply, fix,
/// setup, sync or saving, a setting leaving the spec never leads here, and there's no verb or flag for it.
/// </summary>
public static class SettingUndo
{
    /// <summary>What a saved macOS value that wasn't set reads.</summary>
    public const string Absent = "absent";

    /// <summary>Makes a keyboard or trackpad setting's saved value live (<see cref="TweakUndo.Activate"/>). Apple's
    /// <c>activateSettings -u</c> applies the saved values of the account that runs it to the keyboard and trackpad of
    /// whoever is signed in at the Mac's screen, so it runs only when that's this account; otherwise the value applies at
    /// this account's next sign-in. Best effort, always exiting 0: the tool is undocumented, and one that's missing or fails
    /// leaves the value saved. <c>stat</c> and <c>id</c> are named by their paths, since GNU's (Homebrew coreutils first
    /// on PATH) don't read <c>-f %Su</c> as macOS's does, which would turn activation off without a word.
    /// <c>tools/update-tweaks.py</c> puts the same line after such a setting's <c>defaults write</c>.</summary>
    public const string ActivateScript = $"[ \"$({Stat} -f %Su /dev/console)\" = \"$({Id} -un)\" ] && {ActivateSettings} -u 2>/dev/null || true";

    /// <summary>macOS's own <c>stat</c>, which <see cref="ActivateScript"/> asks who is signed in at the screen.</summary>
    public const string Stat = "/usr/bin/stat";

    /// <summary>macOS's own <c>id</c>, which <see cref="ActivateScript"/> asks who runs it.</summary>
    public const string Id = "/usr/bin/id";

    /// <summary>The tool <see cref="ActivateScript"/> runs, which System Settings' own changes go through.</summary>
    public const string ActivateSettings = "/System/Library/PrivateFrameworks/SystemAdministration.framework/Resources/activateSettings";

    /// <summary>Where the values saved before setting live on <paramref name="target"/>: HermitCrab's own folder,
    /// beside its preferences on a Mac.</summary>
    public static string Folder(TargetInfo target) => target.Os == TargetOs.Windows
        ? RuntimeCatalog.Expand("{localappdata}\\HermitCrab\\undo", target)
        : BackendResults.Combine(target.HomeDirectory, "Library/Application Support/HermitCrab/undo", target);

    /// <summary>The file <paramref name="undo"/>'s previous value is saved in.</summary>
    public static string SavedFile(TweakUndo undo, TargetInfo target) =>
        BackendResults.Combine(Folder(target), target.Os == TargetOs.Windows ? undo.Slot + ".json" : undo.Slot, target);

    /// <summary>The lines a setting's chezmoi script runs just before its <c>set</c>: if nothing is saved for
    /// <paramref name="undo"/> yet, save what's there now, or that it isn't set. Saved once, so setting again, or a
    /// second tweak on the same key, keeps what was there before HermitCrab.</summary>
    public static string SaveScript(TweakUndo undo, TargetOs os)
    {
        const string why = "# What this was before HermitCrab set it, saved once on this machine for Undo in HermitCrab's Enter menu.";
        if (os == TargetOs.Windows)
        {
            var values = string.Join(", ", (undo.Registry ?? []).Select(r => $"@{{ p = {Ps(r.Path)}; n = {Ps(r.Name)} }}"));
            return $$"""
                {{why}}
                $saved = Join-Path $env:LOCALAPPDATA {{Ps($"HermitCrab\\undo\\{undo.Slot}.json")}}
                if (-not (Test-Path -LiteralPath $saved)) {
                    New-Item -ItemType Directory -Force -Path (Split-Path $saved) | Out-Null
                    $was = foreach ($v in @({{values}})) {
                        $key = Get-Item -LiteralPath $v.p -ErrorAction SilentlyContinue
                        if ($key -and $null -ne $key.GetValue($v.n)) {
                            [ordered]@{ path = $v.p; name = $v.n; kind = "$($key.GetValueKind($v.n))"; value = "$($key.GetValue($v.n, $null, 'DoNotExpandEnvironmentNames'))" }
                        } else {
                            [ordered]@{ path = $v.p; name = $v.n; kind = 'absent'; value = $null }
                        }
                    }
                    ConvertTo-Json -InputObject @($was) -Compress | Set-Content -LiteralPath $saved -Encoding utf8
                }
                """;
        }

        var defaults = undo.CurrentHost ? "defaults -currentHost" : "defaults";
        return $$"""
            {{why}}
            saved="$HOME/Library/Application Support/HermitCrab/undo/{{undo.Slot}}"
            if [ ! -e "$saved" ]; then
              mkdir -p "${saved%/*}"
              if kind=$({{defaults}} read-type {{undo.Domain}} "{{undo.Key}}" 2>/dev/null); then
                { echo "${kind#Type is }"; {{defaults}} read {{undo.Domain}} "{{undo.Key}}"; } > "$saved"
              else
                echo {{Absent}} > "$saved"
              fi
            fi
            """;
    }

    /// <summary>The plan for undoing <paramref name="item"/> on <paramref name="target"/>, or null when it isn't a
    /// setting the add screen recorded as from the library: one written by hand has no undo HermitCrab could know.</summary>
    public static Task<UndoPlan?> PlanAsync(ITransport transport, TargetInfo target, CatalogItem item, CancellationToken ct = default) =>
        PlanAsync(transport, target, item, Library.LibraryLoader.Current, ct);

    internal static async Task<UndoPlan?> PlanAsync(ITransport transport, TargetInfo target, CatalogItem item, Library.LibraryFile library,
        CancellationToken ct = default)
    {
        if (TweakCatalog.ForSetting(item.Item, target.Os, library)?.Undo is not { } undo)
        {
            return null;
        }

        var file = SavedFile(undo, target);
        var saved = await transport.ReadFileAsync(file, ct).ConfigureAwait(false);
        return target.Os == TargetOs.Windows
            ? Windows(item.Id, undo, saved, saved is null ? null : file)
            : Mac(item.Id, undo, saved, saved is null ? null : file);
    }

    private const string StillInSpec = "It's still in the spec, so the next apply sets it again, unless you take it out of the spec too.";

    private static UndoPlan? Mac(string id, TweakUndo undo, string? saved, string? file)
    {
        if (undo.Domain is not { } domain || undo.Key is not { } key)
        {
            return null;
        }

        string[] host = undo.CurrentHost ? ["-currentHost"] : [];
        var delete = new UninstallCommand("defaults", [.. host, "delete", domain, key]);
        var restart = undo.Restart is { } app ? new UninstallCommand("killall", [app]) : null;
        var activate = undo.Activate ? new UninstallCommand("sh", ["-c", ActivateScript]) : null;
        List<string> notes = [StillInSpec];
        if (restart is not null)
        {
            notes.Add($"Then it restarts {undo.Restart}, as setting it did, so it picks the value up.");
        }

        if (activate is not null)
        {
            notes.Add("It applies at once when this account is the one signed in at the Mac's screen, as setting it did; otherwise at this account's next sign-in.");
        }

        // Deleting the key and activating leaves the value live as it was, so macOS's own value is made live first.
        List<UninstallCommand> unset = activate is null ? [delete]
            : undo.Unset is { } macOs ? [new("defaults", [.. host, "write", domain, key, .. macOs.Arguments]), activate, delete]
            : [delete, activate];
        if (saved is null)
        {
            notes.Insert(0, "HermitCrab didn't save what it was before: it was set before HermitCrab saved values, or on another machine. So this goes back to macOS's own default.");
            return new(id, $"{key} back to macOS's default", unset, notes, restart, null);
        }

        var lines = saved.Split('\n', 2);
        var kind = lines[0].Trim();
        // Only the newline the save's echo added: a string that ends in one of its own keeps it.
        var value = lines.Length > 1 ? (lines[1].EndsWith('\n') ? lines[1][..^1] : lines[1]) : "";
        if (kind == Absent)
        {
            notes.Insert(0, "It wasn't set before HermitCrab set it: that was saved on this machine just before.");
            return new(id, $"{key} unset again, as before", unset, notes, restart, file);
        }

        if (Write(kind, value) is not { } write)
        {
            // Never delete a value that was saved: one HermitCrab can't write back exactly is left for the person.
            return new(id, $"Can't put {key} back exactly", [],
                [$"What it was is a {kind}, which HermitCrab can't write back exactly, so it changes nothing. It's kept in {file}, to put back by hand."],
                restart, file);
        }

        notes.Insert(0, $"It was {value} before HermitCrab set it: that was saved on this machine just before.");
        UninstallCommand back = new("defaults", [.. host, "write", domain, key, .. write]);
        return new(id, $"{key} back to {value}, as before", activate is null ? [back] : [back, activate], notes, restart, file);
    }

    // defaults write's type and value for what defaults read-type and defaults read printed.
    private static string[]? Write(string kind, string value) => kind switch
    {
        "boolean" when value is "1" or "0" => ["-bool", value == "1" ? "true" : "false"],
        "integer" when long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) => ["-int", value],
        "float" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => ["-float", value],
        "string" => ["-string", value],
        _ => null,
    };

    private static UndoPlan? Windows(string id, TweakUndo undo, string? saved, string? file)
    {
        if (undo.Registry is not { Count: > 0 } registry)
        {
            return null;
        }

        List<string> notes = [StillInSpec];
        var values = file is null ? null : ReadSaved(saved!);
        var fromSaved = values is not null;
        if (values?.FirstOrDefault(v => Restore(v) is null) is { } kept)
        {
            // Never remove a value that was saved: a kind HermitCrab can't write back exactly is left for the person.
            return new(id, $"Can't put {kept.Name} back exactly", [],
                [$"{kept.Name} was a {kept.Kind} value, which HermitCrab can't write back exactly, so it changes nothing. What they were is kept in {file}, to put back by hand."],
                null, file);
        }

        if (file is not null && values is null)
        {
            return new(id, "Can't read what was saved", [],
                [$"What was saved in {file} couldn't be read, so HermitCrab changes nothing and keeps it, to put back by hand."], null, file);
        }

        if (values is null)
        {
            notes.Insert(0, "There is no saved value on this machine. Undo will use the fallback recorded in the settings library.");
            values = [.. registry.Select(r => new Saved(r.Path, r.Name, r.Original is null ? Absent : r.Type, r.Original))];
        }

        // Stop at the first failure, so a restore that didn't work exits non-zero and the saved values stay for a retry.
        var script = new StringBuilder("$ErrorActionPreference = 'Stop'");
        foreach (var value in values)
        {
            script.Append("; ").Append(Restore(value));
        }

        var what = !fromSaved ? $"{Names(registry)} back to Windows' defaults" : $"{Names(registry)} back as before";
        if (fromSaved)
        {
            notes.Insert(0, "What they were was saved on this machine just before HermitCrab set them.");
        }
        return new(id, what, [new("pwsh", ["-NoProfile", "-NonInteractive", "-Command", script.ToString()])], notes, null, file);
    }

    private static string Names(IReadOnlyList<RegistryValue> registry) => string.Join(", ", registry.Select(r => r.Name));

    private sealed record Saved(string Path, string Name, string Kind, string? Value);

    private static List<Saved>? ReadSaved(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var list = new List<Saved>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                list.Add(new Saved(e.GetProperty("path").GetString()!, e.GetProperty("name").GetString()!, e.GetProperty("kind").GetString()!,
                    e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null));
            }

            return list.Count > 0 ? list : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    // One value back as it was: written with its own kind, or taken out when it wasn't there (only if it's there now, so
    // nothing else is ignored). Null for a kind HermitCrab can't write back exactly (Binary, MultiString, anything else).
    private static string? Restore(Saved value)
    {
        if (value.Kind == Absent)
        {
            return $"if ($null -ne (Get-ItemProperty -LiteralPath {Ps(value.Path)} -Name {Ps(value.Name)} -ErrorAction SilentlyContinue)) "
                + $"{{ Remove-ItemProperty -LiteralPath {Ps(value.Path)} -Name {Ps(value.Name)} }}";
        }

        var literal = value.Kind switch
        {
            "DWord" when int.TryParse(value.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => n.ToString(CultureInfo.InvariantCulture),
            "QWord" when long.TryParse(value.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => n.ToString(CultureInfo.InvariantCulture),
            "String" or "ExpandString" when value.Value is not null => Ps(value.Value),
            _ => null,
        };
        return literal is null ? null
            : $"if (-not (Test-Path -LiteralPath {Ps(value.Path)})) {{ New-Item -Path {Ps(value.Path)} -Force | Out-Null }}; "
              + $"Set-ItemProperty -LiteralPath {Ps(value.Path)} -Name {Ps(value.Name)} -Value {literal} -Type {value.Kind} -Force";
    }

    private static string Ps(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";
}

/// <summary>Runs an <see cref="UndoPlan"/>, with the terminal, as <see cref="Uninstaller"/> does an uninstall: only when
/// the person who picked the setting has confirmed it.</summary>
public static class Undoer
{
    /// <summary>Run the commands, then restart the app; refused, with nothing run, unless <paramref name="confirmedByPerson"/>.</summary>
    public static async Task<UndoOutcome> RunAsync(ITransport transport, UndoPlan plan, bool confirmedByPerson, CancellationToken ct = default)
    {
        if (!confirmedByPerson)
        {
            return new UndoOutcome(false, $"Nothing was undone: {plan.ItemId} is undone only when a person picks it and says yes.");
        }

        if (!plan.CanRun)
        {
            return new UndoOutcome(false, $"Nothing was undone: HermitCrab can't put {plan.ItemId} back exactly, and keeps what was saved.");
        }

        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (await Uninstaller.RunEachAsync(transport, target, plan.Commands, ct).ConfigureAwait(false) is { } failure)
        {
            return new UndoOutcome(false, $"{plan.ItemId} wasn't undone: {failure.Why}");
        }

        // What the value was is now back, so the next set saves afresh.
        if (plan.SavedFile is { } saved)
        {
            await transport.DeleteFileAsync(saved, ct).ConfigureAwait(false);
        }

        if (plan.Restart is { } restart && await Uninstaller.RunEachAsync(transport, target, [restart], ct).ConfigureAwait(false) is not null)
        {
            return new UndoOutcome(true, $"Undid {plan.ItemId}. {restart.Arguments[0]} wasn't running to restart; it picks the value up when it next starts.");
        }

        return new UndoOutcome(true, $"Undid {plan.ItemId}.");
    }
}
