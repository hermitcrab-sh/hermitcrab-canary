using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Styles;

/// <summary>The shared styles in <c>HermitCrab.axaml</c>, compiled, so the AOT build loads them without reflection.</summary>
public sealed class HermitCrabStyles : Avalonia.Styling.Styles
{
    public HermitCrabStyles() => AvaloniaXamlLoader.Load(this);
}
