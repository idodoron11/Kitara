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

    /// <summary>Which Entry plays after the playing one; null when playback ends with it.</summary>
    public Entry? AfterPlaying => Upcoming.FirstOrDefault();

    /// <summary>The <b>Upcoming entries</b>, in the order they would play. Like every sequence here, it stays as it is when the list changes.</summary>
    public IEnumerable<Entry> Upcoming => entries.Skip(playing + 1);

    /// <summary>The Entries before the playing one, nearest first.</summary>
    public IEnumerable<Entry> Earlier => entries.Take(playing).Reverse();

    /// <summary>The playing Entry, then the Upcoming ones.</summary>
    public IEnumerable<Entry> PlayingAndUpcoming => entries.Skip(Math.Max(playing, 0));

    /// <summary>A new Entry, not yet in the list.</summary>
    public Entry Create(TrackId? track, string path, FieldValues? fileFields = null) => new(new EntryId(++lastId), track, path, fileFields);

    /// <summary>Replaces every Entry; <paramref name="start"/>, one of the new ones, is the playing Entry.</summary>
    public void Replace(Entry[] newEntries, Entry start)
    {
        entries = newEntries;
        MoveTo(start);
    }

    /// <summary>Makes <paramref name="entry"/>, which is in the list, the playing one.</summary>
    public void MoveTo(Entry entry) => playing = Array.FindIndex(entries, other => other.Id == entry.Id);
}
