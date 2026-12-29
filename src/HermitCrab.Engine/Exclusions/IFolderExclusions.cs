namespace HermitCrab.Engine.Exclusions;

/// <summary>What a folder is kept out of.</summary>
public enum ExclusionKind
{
    /// <summary>Time Machine's backups. HermitCrab has no way to do Windows' yet.</summary>
    Backup,

    /// <summary>Spotlight's search, or Windows Search's.</summary>
    Search,
}

/// <summary>Where one folder stands with one <see cref="ExclusionKind"/>.</summary>
public enum ExclusionState
{
    Excluded,
    Included,

    /// <summary>There's nothing at the path (on Windows, no folder), and none of them takes one with nothing there.</summary>
    NotThere,

    /// <summary>The OS couldn't be asked, or didn't answer.</summary>
    Unknown,
}

/// <summary>One answer.</summary>
/// <param name="Path">The folder, as it was given.</param>
/// <param name="Kind">See <see cref="ExclusionKind"/>.</param>
/// <param name="State">Where it stands now, after any change.</param>
/// <param name="Summary">That, in a sentence.</param>
public sealed record ExclusionResult(string Path, ExclusionKind Kind, ExclusionState State, string Summary);

/// <summary>Folders kept out of backups and search on this machine, for <c>hermitcrab exclude</c>:
/// <see cref="FolderExclusions"/> on a Mac, <see cref="WindowsSearchExclusions"/> on Windows.</summary>
public interface IFolderExclusions
{
    /// <summary>Whether <paramref name="path"/> is excluded, by itself or by a folder above it.</summary>
    Task<ExclusionResult> CheckAsync(string path, ExclusionKind kind, CancellationToken ct = default);

    /// <summary>Exclude <paramref name="path"/>, or stop excluding it, and say where it stands afterwards. One that
    /// already stands there is left alone.</summary>
    Task<ExclusionResult> SetAsync(string path, ExclusionKind kind, bool excluded, CancellationToken ct = default);
}

/// <summary>Spotlight's privacy list, or Windows Search, can't be reached here.</summary>
public sealed class SearchUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
