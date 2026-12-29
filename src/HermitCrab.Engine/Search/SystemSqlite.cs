using System.Reflection;
using System.Runtime.InteropServices;

namespace HermitCrab.Engine.Search;

/// <summary>
/// Reads a SQLite file through the SQLite the operating system ships, so HermitCrab carries no SQLite of its own:
/// macOS's <c>/usr/lib/libsqlite3.dylib</c>, Windows's <c>winsqlite3.dll</c> (Windows 10 and later), and Linux's
/// <c>libsqlite3.so.0</c> where it's installed. Only reading: every file is opened read-only, as untrusted data
/// (<see cref="Open(string)"/>). Where there's no SQLite, <see cref="Open(string)"/> returns null and whatever needed it does without.
/// </summary>
internal static partial class SystemSqlite
{
    private const string Library = "hermitcrab-sqlite3";

    private const int Ok = 0;
    internal const int Row = 100;
    internal const int Done = 101;
    private const int OpenReadOnly = 0x00000001;
    private const int OpenNoMutex = 0x00008000;
    private const int ColumnNull = 5;

    private static readonly Lock Gate = new();
    private static bool _resolverSet;

    /// <summary>Open <paramref name="path"/> read-only, or null when it can't be: no system SQLite, or not a database.
    /// Views and triggers in the file can't run SQL functions with side effects (<c>trusted_schema</c> off).</summary>
    public static SqliteFile? Open(string path) => Open(path, out _);

    /// <summary><see cref="Open(string)"/>, saying why when it can't: the library that didn't load, or SQLite's result
    /// code and message, with its version.</summary>
    public static SqliteFile? Open(string path, out string? problem)
    {
        problem = null;
        if (!EnsureResolver())
        {
            problem = $"the system's SQLite ({LibraryFile}) can't be loaded: another library resolver was set first";
            return null;
        }

        try
        {
            var opened = sqlite3_open_v2(path, out var db, OpenReadOnly | OpenNoMutex, IntPtr.Zero);
            if (opened != Ok)
            {
                problem = $"SQLite {Version()} couldn't open it: result {opened}{Message(db)}";
                if (db != IntPtr.Zero)
                {
                    sqlite3_close_v2(db);
                }

                return null;
            }

            // Opening reads nothing: reading the schema is what finds a file that isn't a database.
            var file = new SqliteFile(db);
            if (!file.Execute("PRAGMA trusted_schema = OFF") || !file.Execute("PRAGMA query_only = ON")
                || file.Query("SELECT count(*) FROM sqlite_schema", r => r.Int64(0), 1) is null)
            {
                problem = file.Problem;
                file.Dispose();
                return null;
            }

            return file;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            problem = $"the system's SQLite ({LibraryFile}) didn't load: {e.GetType().Name}: {e.Message}";
            return null;
        }
    }

    /// <summary>The library this OS's SQLite is read from.</summary>
    internal static string LibraryFile =>
        OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : OperatingSystem.IsWindows() ? "winsqlite3.dll" : "libsqlite3.so.0";

    /// <summary>SQLite's message for the last thing that failed on <paramref name="db"/>, as <c>: no such table: x</c>;
    /// empty when there's none.</summary>
    internal static string Message(IntPtr db) =>
        db != IntPtr.Zero && Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) is { Length: > 0 } message ? $" ({message})" : "";

    /// <summary>The system SQLite's version, or null when there's none to load.</summary>
    public static string? Version()
    {
        if (!EnsureResolver())
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(sqlite3_libversion());
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    // One name for every OS, resolved here: a library's name isn't the same on any two of them. Only this name is
    // resolved; every other library in the assembly is left to the runtime.
    private static bool EnsureResolver()
    {
        lock (Gate)
        {
            if (_resolverSet)
            {
                return true;
            }

            try
            {
                NativeLibrary.SetDllImportResolver(typeof(SystemSqlite).Assembly, Resolve);
                _resolverSet = true;
            }
            catch (InvalidOperationException)
            {
                // Something else set the assembly's resolver first: SQLite can't be found, so nothing reads with it.
            }

            return _resolverSet;
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library)
        {
            return IntPtr.Zero;
        }

        string[] candidates = OperatingSystem.IsMacOS() ? ["/usr/lib/libsqlite3.dylib", "libsqlite3.dylib"]
            : OperatingSystem.IsWindows() ? ["winsqlite3.dll"]
            : ["libsqlite3.so.0", "libsqlite3.so"];
        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out var handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open_v2(string filename, out IntPtr db, int flags, IntPtr vfs);

    [LibraryImport(Library)]
    internal static partial int sqlite3_close_v2(IntPtr db);

    [LibraryImport(Library)]
    private static partial IntPtr sqlite3_libversion();

    [LibraryImport(Library)]
    private static partial IntPtr sqlite3_errmsg(IntPtr db);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int sqlite3_prepare_v2(IntPtr db, string sql, int bytes, out IntPtr statement, IntPtr tail);

    [LibraryImport(Library)]
    internal static partial int sqlite3_step(IntPtr statement);

    [LibraryImport(Library)]
    internal static partial int sqlite3_finalize(IntPtr statement);

    [LibraryImport(Library)]
    internal static partial int sqlite3_column_type(IntPtr statement, int column);

    [LibraryImport(Library)]
    internal static partial IntPtr sqlite3_column_text(IntPtr statement, int column);

    [LibraryImport(Library)]
    internal static partial IntPtr sqlite3_column_blob(IntPtr statement, int column);

    [LibraryImport(Library)]
    internal static partial int sqlite3_column_bytes(IntPtr statement, int column);

    [LibraryImport(Library)]
    internal static partial long sqlite3_column_int64(IntPtr statement, int column);

    internal static bool IsNull(IntPtr statement, int column) => sqlite3_column_type(statement, column) == ColumnNull;
}

/// <summary>An open, read-only SQLite file (<see cref="SystemSqlite.Open(string)"/>).</summary>
internal sealed class SqliteFile(IntPtr db) : IDisposable
{
    private IntPtr _db = db;

    /// <summary>Why the last <see cref="Query"/> that gave null did: the statement, SQLite's result code and message,
    /// and its version.</summary>
    public string? Problem { get; private set; }

    /// <summary>Each row of <paramref name="sql"/>, read by <paramref name="read"/>; null when the statement can't be
    /// prepared or a step fails, so a file that isn't what it claims gives nothing rather than half.</summary>
    public List<T>? Query<T>(string sql, Func<SqliteRow, T> read, int maxRows = int.MaxValue)
    {
        var prepared = SystemSqlite.sqlite3_prepare_v2(_db, sql, -1, out var statement, IntPtr.Zero);
        if (prepared != 0 || statement == IntPtr.Zero)
        {
            Problem = Failed("couldn't prepare", sql, prepared);
            return null;
        }

        try
        {
            var rows = new List<T>();
            var row = new SqliteRow(statement);
            while (true)
            {
                var step = SystemSqlite.sqlite3_step(statement);
                if (step == SystemSqlite.Done)
                {
                    return rows;
                }

                if (step != SystemSqlite.Row || rows.Count >= maxRows)
                {
                    Problem = step != SystemSqlite.Row ? Failed($"failed after {rows.Count} rows of", sql, step) : $"more than {maxRows} rows from \"{sql}\"";
                    return null;
                }

                rows.Add(read(row));
            }
        }
        finally
        {
            SystemSqlite.sqlite3_finalize(statement);
        }
    }

    public bool Execute(string sql) => Query(sql, _ => 0) is not null;

    private string Failed(string what, string sql, int result) =>
        $"SQLite {SystemSqlite.Version()} {what} \"{sql}\": result {result}{SystemSqlite.Message(_db)}";

    public void Dispose()
    {
        if (_db != IntPtr.Zero)
        {
            SystemSqlite.sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
        }
    }
}

/// <summary>The current row of a statement: valid only inside the read callback.</summary>
internal readonly struct SqliteRow(IntPtr statement)
{
    /// <summary>A text column as UTF-8, or null when it's NULL or longer than <paramref name="maxBytes"/>.</summary>
    public string? Text(int column, int maxBytes = 4096)
    {
        if (SystemSqlite.IsNull(statement, column))
        {
            return null;
        }

        var text = SystemSqlite.sqlite3_column_text(statement, column);
        var length = SystemSqlite.sqlite3_column_bytes(statement, column);
        return text == IntPtr.Zero || length > maxBytes ? null : Marshal.PtrToStringUTF8(text, length);
    }

    public long Int64(int column) => SystemSqlite.sqlite3_column_int64(statement, column);

    /// <summary>A blob column, or null when it's NULL or longer than <paramref name="maxBytes"/>.</summary>
    public byte[]? Blob(int column, int maxBytes = 64)
    {
        if (SystemSqlite.IsNull(statement, column))
        {
            return null;
        }

        var blob = SystemSqlite.sqlite3_column_blob(statement, column);
        var length = SystemSqlite.sqlite3_column_bytes(statement, column);
        if (blob == IntPtr.Zero || length > maxBytes)
        {
            return null;
        }

        var bytes = new byte[length];
        Marshal.Copy(blob, bytes, 0, length);
        return bytes;
    }
}
