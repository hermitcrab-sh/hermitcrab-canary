namespace HermitCrab.Engine.Exclusions;

/// <summary>One of Windows Search's rules that keeps a place out of its index.</summary>
/// <param name="Path">The folder. Windows' own rules can have a <c>*</c> in it, as <c>C:\Users\*\AppData</c> does.</param>
/// <param name="IsDefault">Whether it came with Windows or an app, rather than from the person or HermitCrab.</param>
public sealed record WindowsSearchRule(string Path, bool IsDefault);

/// <summary>What Windows Search indexes on the machine HermitCrab runs on. There's no command for it, so like
/// <see cref="ISpotlightPrivacy"/> it can't go through a transport. Everything here throws
/// <see cref="SearchUnavailableException"/> when Windows can't be asked.</summary>
public interface IWindowsSearch
{
    /// <summary>The folder at <paramref name="path"/> as the disk has it, links followed, or null when no folder is
    /// there.</summary>
    string? Find(string path);

    /// <summary>Whether Windows Search indexes what's in <paramref name="folder"/>.</summary>
    bool Indexes(string folder);

    /// <summary>Every rule that keeps a place out.</summary>
    IReadOnlyList<WindowsSearchRule> Excluded();

    /// <summary>Make the rule that keeps <paramref name="folder"/> out, or take it away.</summary>
    void Set(string folder, bool excluded);
}
