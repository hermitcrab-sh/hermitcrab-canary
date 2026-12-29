using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Settings;

/// <summary>
/// HermitCrab's settings, kept by <see cref="PreferencesService{T}"/> (copied from Avalloy) in its
/// <c>preferences.json</c>, in Avalloy's place for the app (decided 2026-10-29), not the design's
/// <c>~/.config/hermitcrab/config.yaml</c>.
/// Every setting here does something.
/// </summary>
public sealed class HermitCrabPreferences : IPreferencesModel
{
    public const string AppFolder = "HermitCrab";

    /// <summary>Names another folder for <c>preferences.json</c> than the platform's.</summary>
    public const string DirectoryVariable = "HERMITCRAB_PREFS_DIR";

    /// <summary>Metadata for <see cref="PreferencesService{T}"/>, generated at build time: no reflection, so the
    /// settings survive trimming and Native AOT. The file format is the one Avalloy's service wrote either way.</summary>
    public static IJsonTypeInfoResolver JsonResolver => HermitCrabPreferencesJsonContext.Default;

    public StatusPreferences Status { get; set; } = new();

    /// <summary>Whether Download library updates is on, read before anything else runs (every command, <c>--version</c>
    /// included), without writing or watching anything. It never throws. No preferences file means on, the default;
    /// one that can't be found, read or parsed means off for this run, since the person may have turned it off, and the
    /// note says so.</summary>
    public static (bool On, string? Note) PeekLibraryUpdates() =>
        PeekLibraryUpdates(() => PreferencesLocation.Resolve([], AppFolder, DirectoryVariable));

    internal static (bool On, string? Note) PeekLibraryUpdates(Func<string> folder)
    {
        try
        {
            using var service = new PreferencesService<HermitCrabPreferences>(folder(), JsonResolver, watch: false);
            return service.Peek() switch
            {
                null => (true, null),
                { Status: { } status } => (status.LibraryUpdates, null),
                _ => (false, LibraryUpdatesOff("its status is null")),
            };
        }
        catch (Exception e)
        {
            return (false, LibraryUpdatesOff(e.Message));
        }
    }

    private static string LibraryUpdatesOff(string why) =>
        $"Library updates are off for this run: HermitCrab couldn't read its settings ({why}), and you may have turned them off.";

    public void RegisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged += handler;

    public void UnregisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged -= handler;
}

[JsonSerializable(typeof(HermitCrabPreferences))]
internal sealed partial class HermitCrabPreferencesJsonContext : JsonSerializerContext;

/// <summary>
/// The status screen's settings (design S1). Partial properties, not <c>[ObservableProperty]</c> fields: the JSON
/// source generator can't see properties another generator writes, so with fields it would save <c>{}</c>.
/// </summary>
public sealed partial class StatusPreferences : ObservableObject
{
    public StatusPreferences()
    {
        CheckOnLaunch = true;
        ConfirmFixAll = true;
        DisabledBackends = [];
        LibraryUpdates = true;
    }

    /// <summary>"Run all checks on launch": otherwise the screen shows the fleet file's last results until R.</summary>
    [ObservableProperty]
    public partial bool CheckOnLaunch { get; set; }

    /// <summary>"Confirm before Fix all".</summary>
    [ObservableProperty]
    public partial bool ConfirmFixAll { get; set; }

    /// <summary>"Show ok items expanded".</summary>
    [ObservableProperty]
    public partial bool ShowOkExpanded { get; set; }

    /// <summary>"Group status by". Saved as <see cref="SavedGroupBy"/> and <see cref="GroupByStage"/>, not as one
    /// value: a HermitCrab from before grouping by stage fails to read a <c>groupBy</c> it doesn't know, and would put
    /// every setting back to its default. It ignores <c>groupByStage</c>, and groups by state.</summary>
    [JsonIgnore]
    public GroupBy GroupBy
    {
        get => GroupByStage ? GroupBy.Stage : SavedGroupBy;
        set
        {
            // In the order that never shows a grouping in between.
            if (value == GroupBy.Stage)
            {
                GroupByStage = true;
                SavedGroupBy = GroupBy.State;
            }
            else
            {
                SavedGroupBy = value;
                GroupByStage = false;
            }
        }
    }

    /// <summary><c>groupBy</c> in the file: <see cref="GroupBy"/>, but state for stage.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupBy))]
    [JsonPropertyName("groupBy")]
    public partial GroupBy SavedGroupBy { get; set; }

    /// <summary>Grouped by stage, which <see cref="SavedGroupBy"/> can't say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupBy))]
    public partial bool GroupByStage { get; set; }

    /// <summary>"Commit manual ticks to fleet/&lt;host&gt;.yaml". Off unless asked for, unlike the design: it writes to the
    /// user's git history (decided 2026-11-08).</summary>
    [ObservableProperty]
    public partial bool CommitTicks { get; set; }

    /// <summary>The backends unticked in the Backends table, by name. Off rather than on, so a backend added later
    /// starts on. Replaced whole, so the change is seen and saved.</summary>
    [ObservableProperty]
    public partial string[] DisabledBackends { get; set; }

    /// <summary>"Download library updates": once a day, fetch the signed library of settings and recipes from
    /// GitHub (Engine's <c>LibraryUpdates</c>). Off, nothing is fetched and a copy downloaded earlier isn't used.</summary>
    [ObservableProperty]
    public partial bool LibraryUpdates { get; set; }

    /// <summary>The spec repo, when it isn't where chezmoi says (<c>chezmoi source-path</c>). <c>--source</c>
    /// still wins.</summary>
    [ObservableProperty]
    public partial string? SpecRepo { get; set; }
}
