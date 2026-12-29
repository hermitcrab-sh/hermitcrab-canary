using System.Runtime.InteropServices;
using System.Text;

namespace HermitCrab.Engine.Exclusions;

/// <summary>
/// The list through <c>_MDCopyExclusionList</c> and <c>_MDSetExclusion</c>, the two functions System Settings' Spotlight
/// pane calls. Apple doesn't document them, so their signatures come from that pane's own calls, a macOS without them is
/// reported rather than crashed on, and callers read the list back after a change. They need no administrator and no
/// Full Disk Access (macOS 26.6). The documented-looking alternatives don't work there: a
/// <c>.metadata_never_index</c> file in a folder is ignored, and the list's own file is closed even to root.
/// </summary>
public sealed class MacSpotlightPrivacy : ISpotlightPrivacy
{
    private const string Metadata = "/System/Library/Frameworks/CoreServices.framework/Frameworks/Metadata.framework/Metadata";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;

    /// <inheritdoc/>
    public IReadOnlyList<string> List() => Call(() =>
    {
        var array = MDCopyExclusionList();
        if (array == 0)
        {
            throw new SearchUnavailableException("Spotlight didn't give its privacy list.");
        }

        try
        {
            var paths = new List<string>();
            for (nint i = 0; i < CFArrayGetCount(array); i++)
            {
                paths.Add(Text(CFArrayGetValueAtIndex(array, i)));
            }

            return paths;
        }
        finally
        {
            CFRelease(array);
        }
    });

    /// <inheritdoc/>
    public int Set(string path, bool excluded) => Call(() =>
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        var text = CFStringCreateWithBytes(0, bytes, bytes.Length, Utf8, 0);
        if (text == 0)
        {
            throw new SearchUnavailableException($"macOS can't read {path} as a path.");
        }

        try
        {
            return MDSetExclusion(text, excluded ? (byte)1 : (byte)0);
        }
        finally
        {
            CFRelease(text);
        }
    });

    private static T Call<T>(Func<T> native)
    {
        try
        {
            return native();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            throw new SearchUnavailableException("This macOS has no way HermitCrab knows to reach Spotlight's privacy list.", ex);
        }
    }

    private static string Text(nint text)
    {
        var buffer = new byte[CFStringGetMaximumSizeForEncoding(CFStringGetLength(text), Utf8) + 1];
        return CFStringGetCString(text, buffer, buffer.Length, Utf8) != 0
            ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0))
            : throw new SearchUnavailableException("Spotlight's privacy list has a path HermitCrab can't read.");
    }

    [DllImport(Metadata, EntryPoint = "_MDCopyExclusionList")]
    private static extern nint MDCopyExclusionList();

    [DllImport(Metadata, EntryPoint = "_MDSetExclusion")]
    private static extern int MDSetExclusion(nint path, byte excluded);

    [DllImport(CoreFoundation)]
    private static extern nint CFArrayGetCount(nint array);

    [DllImport(CoreFoundation)]
    private static extern nint CFArrayGetValueAtIndex(nint array, nint index);

    [DllImport(CoreFoundation)]
    private static extern nint CFStringCreateWithBytes(nint allocator, byte[] bytes, nint length, uint encoding, byte isExternal);

    [DllImport(CoreFoundation)]
    private static extern nint CFStringGetLength(nint text);

    [DllImport(CoreFoundation)]
    private static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern byte CFStringGetCString(nint text, byte[] buffer, nint size, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(nint value);
}
