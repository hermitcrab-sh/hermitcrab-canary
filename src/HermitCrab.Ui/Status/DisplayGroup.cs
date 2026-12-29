using System.Text.Json.Serialization;
using HermitCrab.Engine.Status;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Ui.Status;

/// <summary>
/// The groups the status screen shows, in the design's fixed order. The engine has six states; the screen has
/// five groups, because "check failed" is shown as ⊘ "can't check here" with its reason (decided 2026-10-29).
/// The CLI and <c>--json</c> keep the engine's six.
/// </summary>
public enum DisplayGroup
{
    Drifted,
    Missing,
    CantCheck,
    Manual,
    Ok,
}

/// <summary>What the Items pane groups by (Settings, "Group status by"). Only that list: the States pane and the
/// board are about state whatever this says.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<GroupBy>))]
public enum GroupBy
{
    State,
    Kind,
    Backend,

    /// <summary>Never written to <c>preferences.json</c> as <c>groupBy</c>, which an older HermitCrab couldn't read
    /// (<see cref="StatusPreferences.GroupBy"/>).</summary>
    Stage,
}

public static class DisplayGroups
{
    /// <summary>Top to bottom, as design/README.md › Screens › Status lists them.</summary>
    public static IReadOnlyList<DisplayGroup> Order { get; } =
        [DisplayGroup.Drifted, DisplayGroup.Missing, DisplayGroup.CantCheck, DisplayGroup.Manual, DisplayGroup.Ok];

    public static DisplayGroup For(ItemState state) => state switch
    {
        ItemState.Drifted => DisplayGroup.Drifted,
        ItemState.Missing => DisplayGroup.Missing,
        ItemState.CantCheckHere or ItemState.CheckFailed => DisplayGroup.CantCheck,
        ItemState.Manual => DisplayGroup.Manual,
        _ => DisplayGroup.Ok,
    };

    /// <summary>The group header's words: <c>▾ Drifted (3)</c>.</summary>
    public static string Title(this DisplayGroup group) => group switch
    {
        DisplayGroup.Drifted => "Drifted",
        DisplayGroup.Missing => "Missing",
        DisplayGroup.CantCheck => "Can't check here",
        DisplayGroup.Manual => "Manual",
        _ => "Ok",
    };

    /// <summary>The States pane's label: <c>~ drifted 3</c>.</summary>
    public static string Label(this DisplayGroup group) => group switch
    {
        DisplayGroup.Drifted => "drifted",
        DisplayGroup.Missing => "missing",
        DisplayGroup.CantCheck => "can't check",
        DisplayGroup.Manual => "manual",
        _ => "ok",
    };

    /// <summary>State is always glyph plus color (design rule), so it still reads without color.</summary>
    public static string Glyph(this DisplayGroup group) => group switch
    {
        DisplayGroup.Drifted => "~",
        DisplayGroup.Missing => "✗",
        DisplayGroup.CantCheck => "⊘",
        DisplayGroup.Manual => "☐",
        _ => "✓",
    };
}
