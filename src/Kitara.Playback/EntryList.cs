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
    private Entry[] queued = []; // in play order; replaced, as entries is
    private int queuedSinceStart; // how many of them, from the first, were queued since the playing Entry started
    private int playing = -1;
    private long lastId;

    /// <summary>The Entries in order; a new object after every change.</summary>
    public IReadOnlyList<Entry> Entries => entries;

    /// <summary>The playing Entry; null when none is.</summary>
    public Entry? Playing => playing < 0 ? null : entries[playing];

    /// <summary>The <b>Queued entries</b> in the order they play; a new object after every change.</summary>
    public IReadOnlyList<Entry> Queued => queued;

    /// <summary>
    /// Which Entry plays after the playing one: the first <b>Queued entry</b>, else the next in the
    /// list (its first when nothing plays); null when playback ends with it.
    /// </summary>
    public Entry? AfterPlaying => queued.Length > 0 ? queued[0]
        : playing + 1 < entries.Length ? entries[playing + 1] : null;

    /// <summary>A new Entry, not yet in the list.</summary>
    public Entry Create(TrackId? track, string path, FieldValues? fileFields = null) => new(new EntryId(++lastId), track, path, fileFields);

    /// <summary>Replaces every Entry; <paramref name="start"/>, one of the new ones, is the playing Entry.</summary>
    public void Replace(Entry[] newEntries, Entry start)
    {
        entries = newEntries;
        queued = [];
        queuedSinceStart = 0;
        playing = -1;
        MoveTo(start);
    }

    /// <summary>Makes <paramref name="entry"/>, which is in the list, the playing one; it is then no longer queued.</summary>
    public void MoveTo(Entry entry)
    {
        var index = IndexOf(entry);
        if (index != playing) queuedSinceStart = 0;
        playing = index;
        if (queued.Any(other => other.Id == entry.Id)) queued = [.. queued.Where(other => other.Id != entry.Id)];
    }

    /// <summary>
    /// Inserts new Entries as <b>Queued entries</b> after the playing one and all that were queued since
    /// it started, so several go in the order they were queued. They play before any queued earlier.
    /// </summary>
    public void QueueNext(IReadOnlyList<Entry> added)
    {
        var last = queuedSinceStart == 0 ? playing : IndexOf(queued[queuedSinceStart - 1]);
        entries = [.. entries[..(last + 1)], .. added, .. entries[(last + 1)..]];
        queued = [.. queued[..queuedSinceStart], .. added, .. queued[queuedSinceStart..]];
        queuedSinceStart += added.Count;
    }

    private int IndexOf(Entry entry) => Array.FindIndex(entries, other => other.Id == entry.Id);
}
