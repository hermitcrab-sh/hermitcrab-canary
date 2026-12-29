using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public static class WindowsAppCleanup
{
    public static bool Supported(Workspace workspace) =>
        workspace.Context.Target is { Os: TargetOs.Windows, HasDesktopSession: true };

    public static async Task<InventorySnapshot> InspectAsync(Workspace workspace,
        IEnumerable<string>? retained = null, CancellationToken ct = default)
    {
        if (!Supported(workspace))
        {
            throw new InvalidOperationException("Windows cleanup needs a Windows desktop session.");
        }

        var config = await WindowsCleanupConfig.ReadAsync(workspace, ct).ConfigureAwait(false);
        return await ScanAsync(workspace, config, retained, ct).ConfigureAwait(false);
    }

    public sealed class App
    {
        internal App(WindowsApp info, string family, bool installed, bool saved, string[]? products = null, bool unknown = false)
        {
            Info = info;
            Family = family;
            Installed = installed;
            Saved = saved;
            Products = Array.AsReadOnly(products ?? []);
            AllAccounts = products is not null;
            Unknown = unknown;
        }

        private WindowsApp Info { get; }
        public string Family { get; }
        public bool Installed { get; }
        public bool Saved { get; }
        public bool AllAccounts { get; }
        public bool Unknown { get; }
        public IReadOnlyList<string> Products { get; }
        public string Identity => Products.Count > 0 ? string.Join(", ", Products) : Family;
        public string Scope(string user) => AllAccounts ? "all accounts" : $"{user} only";
        public string Title => Info.Title;
        public string Category => Info.Category;
        public bool Manual => Info.Manual;
        public string Warning => Info.Warning is { } warning ? $" {(Manual ? "Manual only. " : "")}{warning}" : "";
    }

    /// <summary>Only apps from this scan may be removed. Saved but absent families can still be edited.</summary>
    public sealed class InventorySnapshot
    {
        private readonly Workspace _workspace;
        private readonly WindowsCleanupConfig _config;

        internal InventorySnapshot(Workspace workspace, WindowsCleanupConfig config, App[] apps, bool officeUnavailable)
        {
            _workspace = workspace;
            _config = config;
            Apps = Array.AsReadOnly(apps);
            OfficeUnavailable = officeUnavailable;
        }

        public IReadOnlyList<App> Apps { get; }
        public string File => _config.File;
        public IReadOnlyList<string> Skipped => _config.Skipped;
        public bool Automatic => _config.Automatic;
        public bool AllAccounts => _config.AllAccounts;
        public bool OfficeUnavailable { get; }
        public string Mode => !Automatic ? "Review only" : AllAccounts ? "Automatic incl. all accounts" : "Automatic (Appx only)";

        public bool SameProfileAs(InventorySnapshot other) => Matches(other._config);

        internal bool Matches(WindowsCleanupConfig config) => config.File == File &&
            config.Automatic == Automatic && config.AllAccounts == AllAccounts && config.Families.SetEquals(_config.Families);

        public async Task SaveAsync(IEnumerable<App> choices, bool automatic, CancellationToken ct = default, bool allAccounts = false)
        {
            var selected = choices.Distinct().ToArray();
            if (selected.Any(a => !Apps.Contains(a)))
            {
                throw new InvalidDataException("Check Windows apps again before saving.");
            }

            var current = await WindowsCleanupConfig.ReadAsync(_workspace, ct, _config.Library).ConfigureAwait(false);
            if (!Matches(current))
            {
                throw new InvalidDataException($"{File} changed. Reload before saving.");
            }

            var machine = allAccounts && selected.Any(a => a.AllAccounts);
            var eligible = machine || selected.Any(a => !a.Manual && !a.AllAccounts);
            await _config.SaveAsync(_workspace, selected.Select(a => a.Family), automatic && eligible, machine, ct)
                .ConfigureAwait(false);
        }

        public async Task<string?> RemoveAsync(App app, CancellationToken ct = default)
        {
            if (!app.Installed || !Apps.Contains(app))
            {
                throw new InvalidDataException("App selection changed. Preview again.");
            }

            ct.ThrowIfCancellationRequested();
            if (app.AllAccounts)
            {
                return await OfficeCleanup.RemoveAsync(_workspace.Context.Transport, app.Family, app.Products, ct).ConfigureAwait(false);
            }

            var name = app.Family[..app.Family.IndexOf('_')];
            var query = Inventory(name) + $" | Where-Object {{ $_.PackageFamilyName -eq '{app.Family.Replace("'", "''")}' }}";
            var result = await _workspace.Context.Transport.RunAsync(PowerShell($$"""
                $app = @({{query}})
                if ($app.Count -ne 1) { throw 'App selection changed. Preview again.' }
                Remove-AppxPackage -Package $app[0].PackageFullName -ErrorAction Stop
                """), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return result.Ok ? null : $"Couldn't remove {app.Title}. {BackendResults.FirstLine(result.Message("PowerShell failed."))}";
        }
    }

    private static string Inventory(string? name = null) =>
        (name is null ? "Get-AppxPackage" : $"Get-AppxPackage -Name '{name}'")
        + " -PackageTypeFilter Main -ErrorAction Stop | Where-Object { -not $_.NonRemovable }";

    internal static CommandRequest PowerShell(string script) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference = 'Stop'; " + script])
        { Timeout = TimeSpan.FromMinutes(2) };

    internal static async Task<(bool Ok, string? Summary)> RunAsync(
        Workspace workspace, ISetupHost host, bool unattended, bool edit, CancellationToken ct, LibraryFile? library = null)
    {
        var target = workspace.Context.Target;
        if (!Supported(workspace))
        {
            return edit ? (false, "Windows cleanup needs a Windows desktop session.") : (true, null);
        }

        try
        {
            if (!edit && workspace.HasProfiles && workspace.Profile is null)
            {
                return (true, null);
            }

            var config = await WindowsCleanupConfig.ReadAsync(workspace, ct, library).ConfigureAwait(false);
            foreach (var family in config.Skipped)
            {
                host.Say($"Skipped {family}. This catalog doesn't recognize it. Kept in {config.File}.");
            }

            var automatic = !edit && config.Automatic;
            if (!automatic)
            {
                if (unattended || !host.HasTerminal)
                {
                    return (true, config.Families.Count == 0 ? null : $"Skipped {config.File}. It is set to review only.");
                }

                if (!edit && (!host.OffersWindowsCleanup || !host.Confirm($"Review optional Windows apps for {target.User} and Office for all accounts? Nothing is removed without your approval.")))
                {
                    return (true, null);
                }
            }

            return await ReviewAsync(workspace, host, config, automatic, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (false, $"Windows cleanup stopped. {e.Message}");
        }
    }

    private static async Task<InventorySnapshot> ScanAsync(Workspace workspace, WindowsCleanupConfig config,
        IEnumerable<string>? retained, CancellationToken ct)
    {
        var transport = workspace.Context.Transport;
        var scan = await transport.RunAsync(PowerShell(Inventory() + " | Select-Object -ExpandProperty PackageFamilyName"), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!scan.Ok)
        {
            throw new IOException("Couldn't list Windows apps. " + BackendResults.FirstLine(scan.Message("PowerShell failed.")));
        }

        var installed = WindowsCleanupConfig.Parse(scan.Stdout);
        var office = await OfficeCleanup.InspectAsync(transport, ct).ConfigureAwait(false);
        var saved = config.Families;
        var wanted = saved.Concat(retained ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var desktop = OfficeCleanup.Groups.Select(pair =>
        {
            var products = office?.Products(pair.Value) ?? [];
            return new App(pair.Value, pair.Key, products.Length > 0, saved.Contains(pair.Key), products, office is null);
        }).Where(a => a.Installed || wanted.Contains(a.Family));
        var available = installed.Union(wanted, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Family: f, Info: WindowsAppCatalog.Find(f, config.Library)))
            .Where(a => a.Info is not null)
            .Select(a => new App(a.Info!, a.Family, installed.Contains(a.Family), saved.Contains(a.Family)))
            .Concat(desktop)
            .OrderBy(a => a.Category, StringComparer.Ordinal).ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Family, StringComparer.OrdinalIgnoreCase).ToArray();
        return new InventorySnapshot(workspace, config, available, office is null);
    }

    private static async Task<(bool Ok, string Summary)> ReviewAsync(Workspace workspace, ISetupHost host,
        WindowsCleanupConfig config, bool automatic, CancellationToken ct)
    {
        var user = workspace.Context.Target.User;
        var inventory = await ScanAsync(workspace, config, null, ct).ConfigureAwait(false);
        var available = inventory.Apps;
        if (inventory.OfficeUnavailable)
        {
            host.Say("Office inventory unavailable. Skipping desktop Office products.");
        }

        if (available.Count == 0)
        {
            return (true, "None of the optional Windows apps are available for removal.");
        }

        if (!automatic)
        {
            host.Say("App catalog from Win11Debloat by Raphire · https://github.com/Raphire/Win11Debloat");
            host.Say($"{config.File} · {inventory.Mode}");
        }

        var selected = available.Where(a => a.Saved).ToHashSet();
        if (!automatic && !Pick(host, user, available, selected))
        {
            return (true, "Windows cleanup canceled.");
        }

        var apps = available.Where(selected.Contains).ToList();
        bool Eligible(App app) => !automatic || (!app.Manual && (!app.AllAccounts || config.AllAccounts));
        var scope = apps.Any(a => a.AllAccounts) ? $"Office for all accounts, Appx for {user} only" : $"for {user} only";
        host.Say(automatic ? $"== Applying {config.File} {scope}" : $"== Windows cleanup preview {scope}");
        foreach (var group in apps.GroupBy(a => a.Category))
        {
            host.Say(group.Key);
            foreach (var app in group)
            {
                var action = !app.Installed ? "Skip (unavailable)"
                    : !Eligible(app) ? "Skip (review required)" : "Remove";
                host.Say($"  {action}  {app.Title} ({app.Identity}) for {app.Scope(user)}.{app.Warning}");
            }
        }

        if (!automatic)
        {
            if (apps.Count == 0)
            {
                host.Say("No apps selected.");
            }

            await SaveChoicesAsync(inventory, host, apps, ct).ConfigureAwait(false);
        }

        var removed = 0;
        var failed = automatic ? apps.Count(a => a.Unknown && Eligible(a)) : 0;
        foreach (var app in apps.Where(a => a.Installed && Eligible(a)))
        {
            ct.ThrowIfCancellationRequested();
            if (!automatic && !host.Confirm($"Remove {app.Title} for {app.Scope(user)}?{app.Warning} This can delete its local data."))
            {
                continue;
            }

            if (automatic && app.AllAccounts && !inventory.Matches(await WindowsCleanupConfig.ReadAsync(workspace, ct, config.Library).ConfigureAwait(false)))
            {
                return (false, $"{config.File} changed. Review again before removing Office.");
            }

            if (await inventory.RemoveAsync(app, ct).ConfigureAwait(false) is not { } error)
            {
                removed++;
                host.Say($"Removed {app.Title} for {app.Scope(user)}.");
            }
            else
            {
                failed++;
                host.Say(error);
            }
        }

        return (failed == 0, $"Windows cleanup {scope} removed {removed} {(removed == 1 ? "app" : "apps")}. {failed} failed.");
    }

    private static async Task SaveChoicesAsync(InventorySnapshot inventory, ISetupHost host,
        List<App> apps, CancellationToken ct)
    {
        if (apps.Count == 0 && !inventory.Apps.Any(a => a.Saved))
        {
            return;
        }

        var question = apps.Count == 0 ? $"Clear the visible selection and disable automatic cleanup in {inventory.File}?"
            : $"Save this selection in {inventory.File} for every machine using this profile?";
        if (!host.Confirm(question))
        {
            host.Say($"Left {inventory.File} unchanged.");
            return;
        }

        var count = apps.Count(a => !a.Manual && !a.AllAccounts);
        var office = apps.Any(a => a.AllAccounts);
        var automatic = count > 0 && host.Confirm($"Automatically remove the {count} eligible Appx app(s) for the current account during setup on every Windows machine using this profile, including --yes? Local data may be deleted. Manual-only apps are skipped.");
        var allAccounts = office && (automatic || count == 0) && host.Confirm("Automatically remove selected Office products in all languages for all accounts during administrator setup on every Windows machine using this profile, including --yes? Sync notebooks first.");
        await inventory.SaveAsync(apps, automatic || allAccounts, ct, allAccounts).ConfigureAwait(false);
        var mode = allAccounts ? "automatic including Office for all accounts" : automatic ? "automatic Appx only" : "review only";
        host.Say($"Saved {inventory.File} in the repo for {mode}.");
    }

    private static bool Pick(ISetupHost host, string user, IReadOnlyList<App> available, HashSet<App> selected)
    {
        const string Preview = "Preview selection";
        const string Back = "Back to categories";
        const string Cancel = "Cancel cleanup";
        var groups = available.GroupBy(a => a.Category).ToArray();
        var group = groups.Length == 1 ? groups[0] : null;
        while (true)
        {
            if (group is null)
            {
                var categories = groups.Select(g => $"{g.Key} ({g.Count(selected.Contains)}/{g.Count()} selected)").ToList();
                var menu = host.Choose($"Appx for {user} only, Office for all accounts. Choose a category.", [.. categories, Preview, Cancel]);
                if (menu is null or Preview or Cancel)
                {
                    return menu == Preview;
                }

                group = groups[categories.IndexOf(menu)];
            }

            var apps = group.ToList();
            var choices = apps.Select(a =>
            {
                var edition = a.AllAccounts ? $" ({a.Identity})" : apps.Count(other => other.Title == a.Title) > 1 ? $" ({a.Family})" : "";
                return $"[{(selected.Contains(a) ? "x" : " ")}] {a.Title}{edition}{(a.Installed ? "" : " (unavailable)")}{a.Warning}";
            }).ToList();
            if (groups.Length > 1)
            {
                choices.Add(Back);
            }

            var choice = host.Choose($"{group.Key} for {apps[0].Scope(user)}. Choose an app to select or deselect it.", [.. choices, Preview, Cancel]);
            if (choice is null or Preview or Cancel)
            {
                return choice == Preview;
            }

            if (choice == Back)
            {
                group = null;
                continue;
            }

            var app = apps[choices.IndexOf(choice)];
            if (!selected.Add(app))
            {
                selected.Remove(app);
            }
        }
    }
}
