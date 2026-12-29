namespace HermitCrab.Tui.Views;

/// <summary>
/// The design's fixed widths and heights (design direction 2a, design/README.md): wide at 120 columns and up, narrow
/// below, compact under 60. The views size their grid columns and rows from these.
/// </summary>
public static class ScreenLayout
{
    /// <summary>The left column: <c>[1] States</c> over <c>[2] Repo</c>, and the Settings Sections.</summary>
    public const int LeftWidth = 30;

    /// <summary>The detail column's width: the design's 48 when there's room, down to 36 so the list keeps about
    /// 50 columns at the 120-column breakpoint.</summary>
    public const int RightWidth = 48;
    public const int MinRightWidth = 36;
    public const int MinCentreWidth = 50;

    /// <summary>The narrow layout's detail split, in rows.</summary>
    public const int NarrowDetailHeight = 9;

    public static int RightWidthFor(int columns) =>
        Math.Clamp(columns - LeftWidth - 2 - MinCentreWidth, MinRightWidth, RightWidth);
}
