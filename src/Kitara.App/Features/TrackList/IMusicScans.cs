using Kitara.Library;

namespace Kitara.App.Features.TrackList;

/// <summary>What runs the <b>Scans</b> the track list starts when music is added (the scanner).</summary>
public interface IMusicScans
{
    /// <summary>Scans the folders (recursively) and files into the Library after any Scan already queued.</summary>
    /// <returns>The Scan's summary; null when the Scans stopped first.</returns>
    Task<ScanSummary?> ScanAsync(IReadOnlyList<string> paths);
}
