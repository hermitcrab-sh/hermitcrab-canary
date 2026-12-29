using HermitCrab.Engine.Library;

namespace HermitCrab.Engine.Setup;

/// <summary>HermitCrab's reversible subset of Raphire/Win11Debloat's DefaultSettings.json.</summary>
public static class WindowsRecommendations
{
    public static WindowsSettingsData For(LibraryFile library) =>
        library.WindowsSettings ?? LibraryLoader.BuiltIn.WindowsSettings
        ?? throw new InvalidOperationException("The built-in Windows settings are missing.");

    public static string Revision => For(LibraryLoader.Current).Revision;
    public static IReadOnlyList<string> TweakIds => For(LibraryLoader.Current).Recommended;
    public static IReadOnlyList<string> Notes => ReviewNotes(For(LibraryLoader.Current));

    // A refresh can change the preset and its notes, but it can't suppress these cautions.
    public static IReadOnlyList<string> ReviewNotes(WindowsSettingsData settings)
    {
        var notes = settings.Notes.ToList();
        const string approval = "Device settings and account policies need individual administrator approval.";
        const string recall = "Snapshot policies are skipped because Windows can delete existing snapshots.";
        if (!notes.Any(n => n.StartsWith(approval, StringComparison.Ordinal)))
        {
            notes.Add(approval);
        }

        if (!notes.Any(n => n.EndsWith(recall, StringComparison.Ordinal)))
        {
            notes.Add($"Hiding the Recall pin does not stop snapshot collection. {recall}");
        }

        return notes;
    }
}
