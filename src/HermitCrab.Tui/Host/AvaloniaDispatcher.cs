using Avalonia.Threading;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Host;

/// <summary>Posts view-model updates to Avalonia's UI thread.</summary>
internal sealed class AvaloniaDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}
