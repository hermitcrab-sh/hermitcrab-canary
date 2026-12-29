using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class StatusHeader : UserControl
{
    public StatusHeader() => AvaloniaXamlLoader.Load(this);
}
