// Copied from Avalloy.Base 0.23.0 (Avalloy.Preferences.PreferencesService<T>; MIT, (c) John Campion), so HermitCrab
// builds from public packages alone.

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace HermitCrab.Ui.Settings;

/// <summary>
/// Owns the live <typeparamref name="T"/> preferences model, persists it to
/// <c>preferences.json</c>, and reloads when the file is edited externally.
/// </summary>
/// <typeparam name="T">App preferences root POCO. Implements
/// <see cref="IPreferencesModel"/> so the service can hook mutation tracking
/// without knowing the section layout.</typeparam>
public sealed class PreferencesService<T> : IDisposable
    where T : class, IPreferencesModel, new()
{
    private string _prefsPath;
    private readonly string _fileName;
    private readonly TimeSpan _saveDebounce;
    private readonly bool _watch;
    private readonly object _gate = new();
    // From the app's source-generated resolver when it passed one, else from
    // reflection. Every (de)serialization goes through these.
    private readonly JsonTypeInfo<T> _readTypeInfo;
    private readonly JsonTypeInfo<T> _writeTypeInfo;

    private const string ReflectionMessage =
        "Reads and writes the model through reflection. Pass a source-generated JsonSerializerContext " +
        "to the IJsonTypeInfoResolver overload instead.";
    private readonly IFileSystem _io;
    private readonly Func<string, Action, IFileChangeWatcher?> _watcherFactory;
    // Serialises writing the file against reading it for an external-change
    // reload, so a reload never reads the file from just before a save.
    private readonly object _ioGate = new();
    private IFileChangeWatcher? _watcher;
    private Timer? _saveTimer;
    private PropertyChangedEventHandler? _sectionHandler;
    /// <summary>
    /// The exact text the file is believed to hold, as last written or last read by this service.
    ///
    /// This is what tells our own write apart from somebody else's edit, and it has to be the
    /// content rather than a timer: on macOS FSEvents are dispatched asynchronously and can arrive
    /// long after the write, and a watcher has no way to know whose write it is looking at.
    /// Reloading on a late echo replaces <see cref="Current"/> with content that is already ours and
    /// silently discards every mutation made since the save — which, with a 300ms save debounce
    /// behind a settings screen, is whatever the user typed last.
    /// </summary>
    private string? _syncedContent;
    private bool _disposed;

    public T Current { get; private set; } = new();

    /// <summary>Fires after <see cref="Current"/> has been replaced from an
    /// external file change or programmatic reload.</summary>
    public event EventHandler? PreferencesReloaded;

    /// <summary>Fires when any nested
    /// <see cref="INotifyPropertyChanged"/> section on <see cref="Current"/>
    /// mutates. Triggers a debounced save and lets consumers re-apply derived
    /// resources.</summary>
    public event EventHandler? PreferencesMutated;

    /// <param name="fileName">File to persist, resolved relative to
    /// <paramref name="baseDir"/>. Defaults to <c>preferences.json</c>. Pass a
    /// nested path (e.g. <c>machines/foo.macos.json</c>) to write into a
    /// subdirectory — the parent is created on <see cref="Initialize"/>.</param>
    /// <param name="watch">When false, no external-change watcher is started —
    /// the model is load-once / write-only. Used for the per-machine state file,
    /// which has no remote writer and whose backing objects are captured by
    /// view-models, so a runtime reload that swapped them would orphan those
    /// references.</param>
    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
    public PreferencesService(string baseDir, TimeSpan? saveDebounce = null, IFileSystem? io = null,
        string fileName = "preferences.json", bool watch = true)
        : this(baseDir, saveDebounce, io, fileName, watch, typeInfoResolver: null, watcherFactory: null)
    {
    }

    /// <summary>
    /// As the other constructor, but (de)serializes <typeparamref name="T"/>
    /// through <paramref name="typeInfoResolver"/> instead of reflection — pass
    /// a source-generated context's <c>Default</c>. That removes the
    /// serializer's first-use warm-up from the startup path, and is what
    /// trimming and Native AOT need.
    /// </summary>
    /// <param name="typeInfoResolver">Metadata for <typeparamref name="T"/> and
    /// every type reachable from it, typically
    /// <c>[JsonSerializable(typeof(MyPrefs))] partial class MyPrefsJsonContext :
    /// JsonSerializerContext</c>. Only its metadata is used: the file format
    /// (camelCase names and enums, comments and trailing commas accepted, nulls
    /// written) is the service's own, whatever options the context declares.
    /// Throws here if it has no metadata for <typeparamref name="T"/>.</param>
    /// <remarks>Enums are not given a converter on this path, because the one
    /// that serves every enum needs runtime code generation. Each enum the model
    /// reaches declares its own instead —
    /// <c>[JsonConverter(typeof(CamelCaseEnumConverter&lt;MyEnum&gt;))]</c> — and one
    /// that does not would be written as a number, so construction throws
    /// naming it. Properties another source generator writes are invisible to
    /// the JSON one, so CommunityToolkit.Mvvm's <c>[ObservableProperty]</c> goes
    /// on <c>public partial</c> properties in a model the app compiles, not on
    /// fields. A type left with no properties at all throws here; one that loses
    /// only some of them cannot be told apart from a model that has fewer.</remarks>
    public PreferencesService(string baseDir, IJsonTypeInfoResolver typeInfoResolver, TimeSpan? saveDebounce = null,
        IFileSystem? io = null, string fileName = "preferences.json", bool watch = true)
        : this(baseDir, saveDebounce, io, fileName, watch,
            typeInfoResolver ?? throw new ArgumentNullException(nameof(typeInfoResolver)), watcherFactory: null)
    {
    }

    /// <summary>Test seam: <paramref name="watcherFactory"/> builds the
    /// change watcher for a path and callback, in place of a
    /// <see cref="DebouncedFileWatcher"/> on the real disk.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification =
        "Reflection is used only when typeInfoResolver is null, which the public constructor that allows it is annotated for.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification =
        "Reflection is used only when typeInfoResolver is null, which the public constructor that allows it is annotated for.")]
    internal PreferencesService(string baseDir, TimeSpan? saveDebounce, IFileSystem? io,
        string fileName, bool watch, IJsonTypeInfoResolver? typeInfoResolver,
        Func<string, Action, IFileChangeWatcher?>? watcherFactory)
    {
        _io = io ?? new System.IO.Abstractions.FileSystem();
        _watcherFactory = watcherFactory ?? DefaultWatcher;
        BaseDirectory = baseDir;
        _fileName = fileName;
        _prefsPath = _io.Path.Combine(baseDir, fileName);
        _saveDebounce = saveDebounce ?? TimeSpan.FromMilliseconds(300);
        _watch = watch;

        var readOptions = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        var writeOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // Always write nulls so the JSON serves as discovery/documentation
            // for all available settings, not just the ones the user touched.
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        var reflection = typeInfoResolver is null;
        if (reflection)
        {
            UseReflection(readOptions);
            UseReflection(writeOptions);
        }
        else
        {
            readOptions.TypeInfoResolver = typeInfoResolver;
            writeOptions.TypeInfoResolver = typeInfoResolver;
        }
        _readTypeInfo = TypeInfoFor(readOptions);
        _writeTypeInfo = TypeInfoFor(writeOptions);
        if (!reflection)
            ContextFormatGuard.Require(_writeTypeInfo, _fileName);
    }

    [RequiresUnreferencedCode(ReflectionMessage)]
    [RequiresDynamicCode(ReflectionMessage)]
    private static void UseReflection(JsonSerializerOptions options)
    {
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver();
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    }

    private static JsonTypeInfo<T> TypeInfoFor(JsonSerializerOptions options)
    {
        try
        {
            return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
        }
        catch (NotSupportedException ex)
        {
            throw new ArgumentException(
                $"{options.TypeInfoResolver!.GetType().Name} has no JSON metadata for {typeof(T).Name}; add [JsonSerializable(typeof({typeof(T).Name}))] to it.",
                "typeInfoResolver", ex);
        }
    }

    public string BaseDirectory { get; private set; }
    public string PreferencesPath => _prefsPath;

    /// <summary>
    /// Re-point the service at a different directory at runtime, so a
    /// preferences-location change takes effect without an app restart.
    /// </summary>
    /// <param name="newBaseDir">The directory to read/write
    /// <see cref="PreferencesPath"/> from now on.</param>
    /// <param name="reload">When true, <see cref="Load"/> the file at the new
    /// location, replacing <see cref="Current"/> and raising
    /// <see cref="PreferencesReloaded"/> so consumers re-apply — use this when
    /// adopting settings that already live at the target. When false,
    /// <see cref="Current"/> is preserved (its object graph stays intact for
    /// anything holding references to it) and written out to the new location;
    /// use this when the target was just seeded with the current settings, or
    /// for the per-machine state file whose sections are captured by
    /// view-models.</param>
    public void Relocate(string newBaseDir, bool reload)
    {
        lock (_gate)
        {
            _saveTimer?.Dispose();
            _saveTimer = null;
        }
        _watcher?.Dispose();
        _watcher = null;

        // Under the I/O gate, so a save or reload in progress finishes against one path, not half of each.
        lock (_ioGate)
        {
            BaseDirectory = newBaseDir;
            _prefsPath = _io.Path.Combine(newBaseDir, _fileName);
        }

        var dir = _io.Path.GetDirectoryName(_prefsPath);
        if (!string.IsNullOrEmpty(dir)) _io.Directory.CreateDirectory(dir);

        // Watch before writing, so the write below is suppressed as our own.
        StartWatching();

        if (reload) Load();
        else SaveNow(Current);
    }

    /// <summary>If non-null, the most recent <see cref="Load"/> couldn't parse
    /// the file and defaults were used instead.</summary>
    public Exception? LastLoadError { get; private set; }

    /// <summary>Creates the base directory if missing and loads (or seeds)
    /// preferences.json. Starts the watcher.</summary>
    public void Initialize()
    {
        // The file may live in a subdirectory of BaseDirectory (e.g. the
        // per-machine state file under machines/); create the immediate parent
        // rather than only BaseDirectory.
        var dir = _io.Path.GetDirectoryName(_prefsPath);
        if (!string.IsNullOrEmpty(dir)) _io.Directory.CreateDirectory(dir);
        // Watch before Load, which writes defaults when the file is missing:
        // that write has to be suppressed as our own like any other save.
        StartWatching();
        Load();
    }

    /// <summary>
    /// Reload from disk, replacing <see cref="Current"/>. Forgiving — if the
    /// file is missing, empty, malformed, or has an invalid enum value,
    /// <see cref="Current"/> falls back to defaults rather than throwing.
    /// Errors are exposed via <see cref="LastLoadError"/>.
    /// </summary>
    public void Load() => Reload(onlyIfChanged: false);

    /// <summary>
    /// What the file holds, without writing, watching or replacing <see cref="Current"/>: null when there's no
    /// file, defaults when it's blank. Unlike <see cref="Load"/>, a file that can't be read or parsed throws.
    /// </summary>
    public T? Peek()
    {
        if (!_io.File.Exists(_prefsPath)) return default;
        var text = _io.File.ReadAllText(_prefsPath);
        return string.IsNullOrWhiteSpace(text) ? new T() : JsonSerializer.Deserialize(text, _readTypeInfo) ?? new T();
    }

    /// <param name="onlyIfChanged">When true (an external-change notification),
    /// do nothing if the file still holds what this service last wrote or read.</param>
    private void Reload(bool onlyIfChanged)
    {
        T next = new();
        Exception? error = null;

        lock (_ioGate)
        {
            if (onlyIfChanged && _disposed) return;

            if (_io.File.Exists(_prefsPath))
            {
                string? text = null;
                try
                {
                    text = _io.File.ReadAllText(_prefsPath);
                }
                catch when (onlyIfChanged)
                {
                    // Caught mid-write. There is nothing to learn from a partial file, and reloading
                    // one is actively harmful — a truncated document does not parse, and this would
                    // fall back to defaults. The watcher polls, so a settled file raises the question
                    // again.
                    return;
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                if (onlyIfChanged && text == _syncedContent) return;
                if (error is null && !string.IsNullOrWhiteSpace(text))
                {
                    try
                    {
                        next = JsonSerializer.Deserialize(text, _readTypeInfo) ?? new T();
                    }
                    catch (Exception ex)
                    {
                        // Malformed JSON, invalid enum — fall back to defaults.
                        error = ex;
                    }
                }
                _syncedContent = text;
            }
            else
            {
                SaveNow(next);
            }

            LastLoadError = error;
            UnwireMutationTracking(Current);
            Current = next;
            WireMutationTracking(Current);
        }
        PreferencesReloaded?.Invoke(this, EventArgs.Empty);
    }

    private void WireMutationTracking(T prefs)
    {
        _sectionHandler = (_, _) =>
        {
            RequestSave();
            PreferencesMutated?.Invoke(this, EventArgs.Empty);
        };
        prefs.RegisterMutationHandler(_sectionHandler);
    }

    private void UnwireMutationTracking(T prefs)
    {
        if (_sectionHandler is null) return;
        prefs.UnregisterMutationHandler(_sectionHandler);
        _sectionHandler = null;
    }

    /// <summary>Schedule a debounced save. Multiple rapid calls coalesce into
    /// one write.</summary>
    public void RequestSave()
    {
        lock (_gate)
        {
            _saveTimer?.Dispose();
            var model = Current;
            _saveTimer = new Timer(_ => SaveIfStillCurrent(model), null, _saveDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>A debounced save of <paramref name="model"/>, dropped when a reload has replaced it in the
    /// meantime: writing it then would put the stale model over the external edit the reload just read.</summary>
    internal void SaveIfStillCurrent(T model)
    {
        lock (_ioGate)
        {
            if (_disposed || !ReferenceEquals(model, Current)) return;
            SaveNow(model);
        }
    }

    /// <summary>Write the current model to disk immediately, suppressing the
    /// watcher event for the duration.</summary>
    public void SaveNow()
    {
        lock (_ioGate) SaveNow(Current);
    }

    private void SaveNow(T prefs)
    {
        // Serialized under the gate too, so what is written is the model as it stands when the write happens.
        lock (_ioGate)
        using (_watcher?.SuppressEvents())
        {
            var json = JsonSerializer.Serialize(prefs, _writeTypeInfo);
            // Atomic write: write to temp, then rename. Guards against partial
            // files on crash.
            var temp = _prefsPath + ".tmp";
            var exists = _io.File.Exists(_prefsPath);

            // The temp file becomes the file, so it must carry the file's permissions. Created
            // fresh it gets the umask's (typically 0644): a preferences file an app had restricted
            // to its owner because it holds secrets would turn world-readable on the next save,
            // and a debounced save gives the app no moment to restrict it again. Applied before
            // the content is written, so the secrets are never on disk under the looser mode.
            if (exists && FileModeOf(_prefsPath) is { } mode)
            {
                _io.File.WriteAllText(temp, string.Empty);
                SetFileMode(temp, mode);
            }

            _io.File.WriteAllText(temp, json);
            if (exists) _io.File.Replace(temp, _prefsPath, null);
            else _io.File.Move(temp, _prefsPath);
            _syncedContent = json;
        }
    }

    /// <summary>The file's Unix permissions, or null on Windows or where they cannot be read.</summary>
    private UnixFileMode? FileModeOf(string path)
    {
        if (OperatingSystem.IsWindows()) return null;
        try { return _io.File.GetUnixFileMode(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;   // best effort: an unreadable mode just means today's behaviour
        }
    }

    private void SetFileMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { _io.File.SetUnixFileMode(path, mode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Best effort, as above — never a reason to fail the save itself.
        }
    }

    private void StartWatching()
    {
        // Caller opted out of external-change tracking (per-machine state file).
        if (!_watch) return;
        _watcher?.Dispose();
        _watcher = _watcherFactory(_prefsPath, OnFileExternallyChanged);
    }

    private IFileChangeWatcher? DefaultWatcher(string path, Action onChanged)
    {
        // DebouncedFileWatcher wraps System.IO.FileSystemWatcher which can
        // only observe real disk paths. When tests run on MockFileSystem
        // the path exists only in-memory — skip the watcher rather than
        // throwing on the constructor's CheckPathValidity. External-edit
        // hot-reload is a production feature; tests exercising prefs
        // semantics don't need it.
        if (_io is not System.IO.Abstractions.FileSystem) return null;
        return new DebouncedFileWatcher(path, onChanged);
    }

    private void OnFileExternallyChanged()
    {
        try { Reload(onlyIfChanged: true); }
        catch
        {
            // Swallow — the editor may have written a half-formed file; next
            // save will recover.
        }
    }

    /// <summary>Stops watching and cancels a pending save. An external-change
    /// reload that hasn't started reading is cancelled and no longer replaces
    /// <see cref="Current"/>; one already reading holds the I/O gate, so it
    /// finishes before this returns.</summary>
    public void Dispose()
    {
        lock (_ioGate) _disposed = true;
        _watcher?.Dispose();
        lock (_gate)
        {
            _saveTimer?.Dispose();
            _saveTimer = null;
        }
    }
}
