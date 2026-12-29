// Copied from Avalloy.Base 0.23.0 (Avalloy.Preferences.IPreferencesModel; MIT, (c) John Campion), so HermitCrab
// builds from public packages alone.

using System.ComponentModel;

namespace HermitCrab.Ui.Settings;

/// <summary>
/// Contract that apps implement on their root preferences POCO so
/// <see cref="PreferencesService{T}"/> can hook mutation tracking without
/// knowing the section layout. Implementations subscribe/unsubscribe the
/// supplied handler from every <see cref="INotifyPropertyChanged"/> section
/// the model exposes (top-level properties typically backed by Community
/// Toolkit MVVM's <c>ObservableObject</c>).
/// </summary>
public interface IPreferencesModel
{
    /// <summary>Wire the handler to every nested
    /// <see cref="INotifyPropertyChanged"/> section. Called after load and
    /// reload. Must be idempotent-safe with the matching
    /// <see cref="UnregisterMutationHandler"/> call.</summary>
    void RegisterMutationHandler(PropertyChangedEventHandler handler);

    /// <summary>Unwire the handler. Called before the model is replaced on
    /// reload so the old instance's events don't keep firing.</summary>
    void UnregisterMutationHandler(PropertyChangedEventHandler handler);
}
