using Kitara.Library;

namespace Kitara.App.Features.TrackList;

/// <summary>Where the track list names the <b>Track</b> it asks to play (the player bar).</summary>
public interface IPlayingTrackDisplay
{
    /// <summary>Names the Library Track about to open at <paramref name="path"/> as "Artist - Title".</summary>
    void ShowTrack(string path, string artist, string title);
}

/// <summary>What runs the <b>Scans</b> the track list starts when music is added (the scanner).</summary>
public interface IMusicScans
{
    /// <summary>Scans the folders (recursively) and files into the Library after any Scan already queued.</summary>
    /// <returns>The Scan's summary; null when the Scans stopped first.</returns>
    Task<ScanSummary?> ScanAsync(IReadOnlyList<string> paths);
}
