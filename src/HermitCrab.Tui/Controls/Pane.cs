using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// A framed pane, as every screen draws them: a one-cell border with the title inset in its top edge and an
/// optional caption at the top edge's right (<c>┌─ [3] Items · 10 ──── list board v ─┐</c>). The active pane (the
/// one with focus) has the accent border and an accent-300 title (design/README.md › Interactions › Focus).
///
/// <para>A <see cref="HeaderedContentControl"/>: the header is the title, and the content any control (a list, a
/// tree, a scroll viewer). <see cref="Title"/> is the header as text, which is all most panes need. Its look is
/// the <c>Pane</c> control theme in <c>Styles/HermitCrab.axaml</c>; Consolonia's own
/// <c>HeaderedContentControl</c> theme puts the header above the content, not in the border. Corners are square:
/// Consolonia's <c>Border</c> doesn't draw <c>CornerRadius</c> (docs/consolonia-findings.md, finding 4).</para>
/// </summary>
public class Pane : HeaderedContentControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<Pane, string?>(nameof(Title));

    /// <summary>What sits at the top edge's right: <c>list board v</c>, a filter, a scroll position.</summary>
    public static readonly StyledProperty<object?> CaptionProperty =
        AvaloniaProperty.Register<Pane, object?>(nameof(Caption));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<Pane, bool>(nameof(IsActive));

    static Pane()
    {
        FocusableProperty.OverrideDefaultValue<Pane>(false);
        IsActiveProperty.Changed.AddClassHandler<Pane>((pane, e) => pane.PseudoClasses.Set(":active", e.NewValue is true));
        TitleProperty.Changed.AddClassHandler<Pane>((pane, e) => pane.Header = e.NewValue);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>The pane has focus: the accent border and title. Bound from the view model's <c>Focus</c>, which
    /// follows keyboard focus on screens built from controls (the wide Status screen) and is the focus itself on
    /// the rest. The pane never takes keyboard focus; the control inside it does.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }
}
