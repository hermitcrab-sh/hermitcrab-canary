using HermitCrab.Engine.Library;

namespace HermitCrab.Engine.Setup;

internal static class WindowsAppCatalog
{
    internal static IReadOnlyList<WindowsApp> Apps => LibraryLoader.Current.WindowsApps?.Apps ?? [];

    private static bool IsFamily(string family)
    {
        var split = family.IndexOf('_');
        return split > 0 && family.Length == split + 14 && WindowsAppSnapshot.PackageName(family[..split])
            && family[(split + 1)..].All(char.IsAsciiLetterOrDigit);
    }

    // Only an absent name can be explained by catalog drift. A known name must match its publisher.
    internal static bool IsUnknownFamily(string family, LibraryFile library) =>
        IsFamily(family) && (library.WindowsApps ?? LibraryLoader.BuiltIn.WindowsApps)?.ByName(family[..family.IndexOf('_')]) is null;

    // Upstream has some partial names. Match a complete package name only, never a substring or wildcard.
    // Keep the publisher in the saved identity even for apps with several editions.
    internal static WindowsApp? Find(string family, LibraryFile? library = null)
    {
        if (!IsFamily(family))
        {
            return null;
        }

        var split = family.IndexOf('_');
        var name = family[..split];
        var builtIn = LibraryLoader.BuiltIn.WindowsApps;
        var catalog = (library ?? LibraryLoader.Current).WindowsApps ?? builtIn;
        if (catalog?.ByName(name) is not { } app)
        {
            return null;
        }

        app = Protect(app, builtIn?.ByName(name));
        var publisher = family[(split + 1)..];
        if (name.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase))
        {
            return publisher.Equals("cw5n1h2txyewy", StringComparison.OrdinalIgnoreCase) ? app : null;
        }

        if (name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || name.Equals("MSTeams", StringComparison.OrdinalIgnoreCase))
        {
            return publisher.Equals("8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) ? app : null;
        }

        if (name.Equals("Clipchamp.Clipchamp", StringComparison.OrdinalIgnoreCase)
            && !publisher.Equals("yxz26nhyzhsrt", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return app;
    }

    // A saved automatic profile can predate a catalog update. Check each exact name independently,
    // even when the update groups a new edition with one already eligible for automatic removal.
    private static WindowsApp Protect(WindowsApp app, WindowsApp? original)
    {
        if (original is null)
        {
            return app with { Manual = true, Warning = app.Warning ?? "Review this new app before removing it." };
        }

        var warning = original.Warning is { } impact && app.Warning != impact
            ? app.Warning is null ? impact : $"{impact} {app.Warning}"
            : app.Warning;
        return warning == app.Warning && (!original.Manual || app.Manual)
            ? app
            : app with { Manual = original.Manual || app.Manual, Warning = warning };
    }
}
