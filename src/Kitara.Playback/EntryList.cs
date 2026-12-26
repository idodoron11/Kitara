using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>
/// The rules of the <b>Now Playing list</b>: its <b>Entries</b>, which one plays, and which plays
/// after it. It knows no player, no database and no thread; <see cref="NowPlaying"/> drives it from
/// one thread and does what it answers.
/// </summary>
internal sealed class EntryList
{
    private Entry[] entries = []; // replaced, never changed in place: snapshots hold it
    private int playing = -1;
    private long lastId;

    /// <summary>The Entries in order; a new object after every change.</summary>
    public IReadOnlyList<Entry> Entries => entries;

    /// <summary>The playing Entry; null when none is.</summary>
    public Entry? Playing => playing < 0 ? null : entries[playing];

    /// <summary>The playing Entry's place in <see cref="Entries"/>; null when none plays.</summary>
    public int? PlayingIndex => playing < 0 ? null : playing;

    /// <summary>Which Entry plays after the playing one; null when playback ends with it.</summary>
    public Entry? AfterPlaying => playing + 1 < entries.Length ? entries[playing + 1] : null;

    /// <summary>A new Entry, not yet in the list.</summary>
    public Entry Create(TrackId? track, string path, FieldValues? fileFields = null) => new(new EntryId(++lastId), track, path, fileFields);

    /// <summary>Replaces every Entry; <paramref name="start"/>, one of the new ones, is the playing Entry.</summary>
    public void Replace(Entry[] newEntries, Entry start)
    {
        entries = newEntries;
        MoveTo(start);
    }

    /// <summary>
    /// Takes a saved list. The playing Entry is the one at <paramref name="savedIndex"/> if it still has
    /// <paramref name="savedPath"/>, else the first with that path, else none.
    /// </summary>
    public void Restore(Entry[] savedEntries, int? savedIndex, string? savedPath)
    {
        entries = savedEntries;
        playing = savedIndex is { } index && index >= 0 && index < entries.Length && entries[index].Path == savedPath
            ? index
            : Array.FindIndex(entries, entry => entry.Path == savedPath);
    }

    /// <summary>Makes <paramref name="entry"/>, which is in the list, the playing one.</summary>
    public void MoveTo(Entry entry) => playing = Array.FindIndex(entries, other => other.Id == entry.Id);
}
