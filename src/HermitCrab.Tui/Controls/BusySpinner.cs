using CommunityToolkit.Mvvm.ComponentModel;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// The braille spinner every busy row and the status bar's <c>checking…</c> share, so they turn together. The
/// window advances it on its 100 ms tick; views bind to <see cref="Frame"/> through <see cref="Shared"/>.
/// </summary>
public sealed partial class BusySpinner : ObservableObject
{
    /// <summary>Braille spinner frames for a row whose check or fix is running.</summary>
    public const string Frames = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";

    public static BusySpinner Shared { get; } = new();

    private int _tick;

    /// <summary>The current frame: <c>⠋</c>, <c>⠙</c>, <c>⠹</c>…</summary>
    [ObservableProperty]
    private string _frame = Frames[0].ToString();

    public void Advance() => Frame = Frames[++_tick % Frames.Length].ToString();
}
