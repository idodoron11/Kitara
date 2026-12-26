using Kitara.Library;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// The selected <b>Tracks</b> of the track list: a set of Tracks plus a "select all" flag, so
/// selecting everything is one step at any size. With the flag set, the set holds the Tracks taken out of the selection. Kept by Track, so
/// it survives a re-read or re-sort of the rows. UI-thread-only.
/// </summary>
internal sealed class TrackSelection
{
    private HashSet<TrackId> tracks = [];
    private bool all;

    /// <summary>Whether <paramref name="track"/> is selected.</summary>
    public bool Contains(TrackId track) => all != tracks.Contains(track);

    /// <summary>Whether every Track is selected, with none taken out.</summary>
    public bool IsAll => all && tracks.Count == 0;

    /// <summary>Whether nothing is selected.</summary>
    public bool IsEmpty => !all && tracks.Count == 0;

    /// <summary>A selection of the same Tracks that later changes to this one do not touch.</summary>
    public TrackSelection Copy() => new() { all = all, tracks = [.. tracks] };

    /// <summary>Selects <paramref name="track"/> alone.</summary>
    public void SelectOnly(TrackId track)
    {
        all = false;
        tracks.Clear();
        tracks.Add(track);
    }

    /// <summary>Adds <paramref name="track"/> to the selection or takes it out.</summary>
    public void Toggle(TrackId track)
    {
        if (!tracks.Add(track)) tracks.Remove(track);
    }

    /// <summary>
    /// Selects <paramref name="range"/> (a Shift-click or Shift+key range): in place of the
    /// selection, or, with <paramref name="add"/>, as well as it.
    /// </summary>
    public void SelectRange(IEnumerable<TrackId> range, bool add)
    {
        if (!add) Clear();
        foreach (var track in range)
        {
            if (all) tracks.Remove(track);
            else tracks.Add(track);
        }
    }

    /// <summary>Selects every Track, whatever the list holds now or later.</summary>
    public void SelectAll()
    {
        all = true;
        tracks.Clear();
    }

    /// <summary>Selects nothing.</summary>
    public void Clear()
    {
        all = false;
        tracks.Clear();
    }
}
