namespace HermitCrab.Engine.Exclusions;

/// <summary>Spotlight's Search Privacy list, the one System Settings shows, on the Mac HermitCrab runs on: there's no
/// command for it, so unlike the rest of the engine it can't go through a transport.</summary>
public interface ISpotlightPrivacy
{
    /// <summary>The folders on the list. Throws <see cref="SearchUnavailableException"/> when macOS won't say.</summary>
    IReadOnlyList<string> List();

    /// <summary>Put <paramref name="path"/> on the list or take it off. Returns macOS's own status, 0 for done; the list
    /// itself is the proof. Throws <see cref="SearchUnavailableException"/> when it can't be asked.</summary>
    int Set(string path, bool excluded);
}
