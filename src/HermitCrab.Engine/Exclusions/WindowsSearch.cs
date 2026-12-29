using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32.SafeHandles;

namespace HermitCrab.Engine.Exclusions;

/// <summary>
/// Windows Search through its Search Manager
/// (https://learn.microsoft.com/windows/win32/search/-search-3x-wds-extidx-csm), the API Indexing Options is on top of.
/// The interfaces are compiled from their declarations here rather than at run time, which Native AOT can't do; the
/// methods HermitCrab doesn't call are only there to hold their places, since COM finds a method by its position.
/// </summary>
public sealed partial class WindowsSearch : IWindowsSearch
{
    private const string FileUrl = "file:///";

    private const int ClassNotRegistered = unchecked((int)0x80040154);
    private const int ServiceDisabled = unchecked((int)0x80070422);

    private const uint InProcessOrLocalServer = 0x1 | 0x4;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000; // what lets CreateFile open a folder

    private static readonly Guid SearchManagerClass = new("7D096C5F-AC08-4F1F-BEB7-5C22C517CE39");
    private static readonly Guid SearchManagerInterface = new("AB310581-AC80-11D1-8DF3-00C04FB6EF69");

    /// <inheritdoc/>
    public string? Find(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return null;
        }

        // \\?\ lets a path be longer than 260 characters.
        using var folder = CreateFile(full.StartsWith(@"\\", StringComparison.Ordinal) ? full : @"\\?\" + full, 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (folder.IsInvalid)
        {
            // File, path or drive not found, or a name Windows doesn't allow.
            var error = Marshal.GetLastPInvokeError();
            return error is 2 or 3 or 15 or 123 ? null : throw CantLookUp(error);
        }

        if (!File.GetAttributes(folder).HasFlag(FileAttributes.Directory))
        {
            return null;
        }

        var buffer = new char[short.MaxValue];
        var length = GetFinalPathNameByHandle(folder, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length > buffer.Length)
        {
            throw CantLookUp(Marshal.GetLastPInvokeError());
        }

        var real = new string(buffer, 0, (int)length);
        return real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            ? throw new SearchUnavailableException("it's on another machine, and exclude covers only this one's drives.")
            : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;

        static SearchUnavailableException CantLookUp(int error) => new($"it couldn't be looked up: {new Win32Exception(error).Message}");
    }

    /// <inheritdoc/>
    public bool Indexes(string folder) => Call(scopes => scopes.IncludedInCrawlScope(UrlOf(folder)));

    /// <inheritdoc/>
    public IReadOnlyList<WindowsSearchRule> Excluded() => Call(scopes =>
    {
        var found = new List<WindowsSearchRule>();
        var rules = scopes.EnumerateScopeRules();
        int result;
        while ((result = rules.Next(1, out var rule, out _)) == 0 && rule is not null)
        {
            if (!rule.GetIsIncluded() && FolderIn(rule.GetPatternOrUrl()) is { } folder)
            {
                found.Add(new(folder, rule.GetIsDefault()));
            }
        }

        Marshal.ThrowExceptionForHR(result);
        return found;
    });

    /// <inheritdoc/>
    public void Set(string folder, bool excluded) => Call(scopes =>
    {
        // Windows keeps one rule for a folder, whether it was written with the *, without it, or without the last \.
        var rule = UrlOf(folder) + "*";
        if (excluded)
        {
            scopes.AddUserScopeRule(rule, include: false, overrideChildRules: true, followFlags: 0);
        }
        else
        {
            scopes.RemoveScopeRule(rule);
        }

        scopes.SaveAll();
        return true;
    });

    /// <summary>The folder as Windows Search writes it, which is not escaped: <c>file:///C:\My files\</c>.</summary>
    internal static string UrlOf(string folder) => $"{FileUrl}{folder.TrimEnd('\\')}\\";

    /// <summary>The folder a rule is about, or null when it isn't about files (mail and browser history have rules too).</summary>
    internal static string? FolderIn(string url)
    {
        if (!url.StartsWith(FileUrl, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = url[FileUrl.Length..];
        path = path.EndsWith(@"\*", StringComparison.Ordinal) ? path[..^2] : path.TrimEnd('\\');
        return path is [_, ':'] ? path + "\\" : path;
    }

    private static T Call<T>(Func<ISearchCrawlScopeManager, T> ask)
    {
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(SearchManagerClass, 0, InProcessOrLocalServer, SearchManagerInterface, out var manager));
            return ask(manager!.GetCatalog("SystemIndex").GetCrawlScopeManager());
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or ArgumentException or DllNotFoundException)
        {
            throw new SearchUnavailableException(ex.HResult switch
            {
                ClassNotRegistered => "Windows Search isn't installed on this machine.",
                ServiceDisabled => "Windows Search is turned off on this machine (its service, WSearch, is disabled).",
                _ => $"Windows Search couldn't be asked: {ex.Message}",
            }, ex);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out ISearchManager? instance);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [GeneratedComInterface]
    [Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF69")]
    internal partial interface ISearchManager
    {
        void GetIndexerVersionStr();
        void GetIndexerVersion();
        void GetParameter();
        void SetParameter();
        void GetProxyName();
        void GetBypassList();
        void SetProxy();
        ISearchCatalogManager GetCatalog([MarshalAs(UnmanagedType.LPWStr)] string catalog);
    }

    [GeneratedComInterface]
    [Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF50")]
    internal partial interface ISearchCatalogManager
    {
        void GetName();
        void GetParameter();
        void SetParameter();
        void GetCatalogStatus();
        void Reset();
        void Reindex();
        void ReindexMatchingUrls();
        void ReindexSearchRoot();
        void SetConnectTimeout();
        void GetConnectTimeout();
        void SetDataTimeout();
        void GetDataTimeout();
        void NumberOfItems();
        void NumberOfItemsToIndex();
        void UrlBeingIndexed();
        void GetUrlIndexingState();
        void GetPersistentItemsChangedSink();
        void RegisterViewForNotification();
        void GetItemsChangedSink();
        void UnregisterViewForNotification();
        void SetExtensionClusion();
        void EnumerateExcludedExtensions();
        void GetQueryHelper();
        void SetDiacriticSensitivity();
        void GetDiacriticSensitivity();
        ISearchCrawlScopeManager GetCrawlScopeManager();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF55")]
    internal partial interface ISearchCrawlScopeManager
    {
        void AddDefaultScopeRule();
        void AddRoot();
        void RemoveRoot();
        void EnumerateRoots();
        void AddHierarchicalScope();
        void AddUserScopeRule(string url, [MarshalAs(UnmanagedType.Bool)] bool include, [MarshalAs(UnmanagedType.Bool)] bool overrideChildRules, uint followFlags);
        void RemoveScopeRule(string url);
        IEnumSearchScopeRules EnumerateScopeRules();
        void HasParentScopeRule();
        void HasChildScopeRule();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IncludedInCrawlScope(string url);
        void IncludedInCrawlScopeEx();
        void RevertToDefaultScopes();
        void SaveAll();
    }

    [GeneratedComInterface]
    [Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF54")]
    internal partial interface IEnumSearchScopeRules
    {
        [PreserveSig]
        int Next(uint count, out ISearchScopeRule? rule, out uint fetched);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("AB310581-AC80-11D1-8DF3-00C04FB6EF53")]
    internal partial interface ISearchScopeRule
    {
        string GetPatternOrUrl();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetIsIncluded();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetIsDefault();
    }
}
