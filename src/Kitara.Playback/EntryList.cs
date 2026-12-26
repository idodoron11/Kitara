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
    private const int NextAlbumReach = 128;
    private const int PreviousAlbumReach = 250;
    private const int AlbumReadChunk = 1_000;

    private Entry[] entries = []; // replaced, never changed in place: snapshots hold it
    private Entry[] queued = []; // in play order; replaced, as entries is
    private readonly HashSet<EntryId> onceQueued = []; // the Entries that are or were queued
    private int queuedSinceStart; // how many of them, from the first, were queued since the playing Entry started
    private int playing = -1;
    private long lastId;

    /// <summary>The Entries in order; a new object after every change.</summary>
    public IReadOnlyList<Entry> Entries => entries;

    /// <summary>The playing Entry; null when none is.</summary>
    public Entry? Playing => playing < 0 ? null : entries[playing];

    /// <summary>The playing Entry's place in <see cref="Entries"/>; null when none plays.</summary>
    public int? PlayingIndex => playing < 0 ? null : playing;

    /// <summary>The <b>Queued entries</b> in the order they play; a new object after every change.</summary>
    public IReadOnlyList<Entry> Queued => queued;

    /// <summary>Which Entry plays after the playing one (the first to play when none is); null when playback ends with it.</summary>
    public Entry? AfterPlaying => Upcoming.FirstOrDefault();

    /// <summary>
    /// The <b>Upcoming entries</b>, in the order they would play: the <b>Queued entries</b>, then the list
    /// after the last of them. Like every sequence here, it stays as it is when the list changes.
    /// </summary>
    public IEnumerable<Entry> Upcoming => queued.Length == 0
        ? entries.Skip(playing + 1)
        : queued.Concat(entries.Skip(IndexOf(queued[^1]) + 1).ExceptBy(queued.Select(entry => entry.Id), entry => entry.Id));

    /// <summary>The Entries before the playing one, nearest first.</summary>
    public IEnumerable<Entry> Earlier => entries.Take(playing).Reverse();

    /// <summary>The playing Entry, then the Upcoming ones.</summary>
    public IEnumerable<Entry> PlayingAndUpcoming => Playing is { } entry ? Upcoming.Prepend(entry) : Upcoming;

    /// <summary>
    /// <paramref name="entry"/>, which is in the list, and the Entries after it: an <b>Upcoming entry</b> in
    /// the order they would play, an earlier one in list order.
    /// </summary>
    public IEnumerable<Entry> StartingAt(Entry entry) =>
        (Upcoming.Any(other => other.Id == entry.Id) ? Upcoming : entries).SkipWhile(other => other.Id != entry.Id);

    /// <summary>The first <b>Upcoming entry</b> of another album than the playing one, among the next 128; null without one.</summary>
    /// <param name="albumsOf">Reads the album of each of the given Entries, in order; null for one without.</param>
    public Entry? FindNextAlbum(Func<IReadOnlyList<Entry>, IReadOnlyList<Album?>> albumsOf) =>
        FindAnotherAlbum(Upcoming.Take(NextAlbumReach), albumsOf)?.Entry;

    /// <summary>
    /// The list's first Entry of the album before: that of the nearest of the 250 Entries before the
    /// playing one with another album than it; null without one.
    /// </summary>
    /// <param name="albumsOf">As for <see cref="FindNextAlbum"/>.</param>
    public Entry? FindPreviousAlbum(Func<IReadOnlyList<Entry>, IReadOnlyList<Album?>> albumsOf)
    {
        if (FindAnotherAlbum(Earlier.Take(PreviousAlbumReach), albumsOf) is not { } before) return null;
        foreach (var chunk in entries.Chunk(AlbumReadChunk))
        {
            var at = albumsOf(chunk).ToList().IndexOf(before.Album);
            if (at >= 0) return chunk[at];
        }

        return before.Entry;
    }

    private (Entry Entry, Album Album)? FindAnotherAlbum(IEnumerable<Entry> candidates, Func<IReadOnlyList<Entry>, IReadOnlyList<Album?>> albumsOf)
    {
        if (Playing is not { } from) return null;
        Entry[] read = [from, .. candidates];
        var albums = albumsOf(read);
        for (var i = 1; i < read.Length; i++)
        {
            if (albums[i] is { } album && album != albums[0]) return (read[i], album);
        }

        return null;
    }

    /// <summary>A new Entry, not yet in the list.</summary>
    public Entry Create(TrackId? track, string path, FieldValues? fileFields = null) => new(new EntryId(++lastId), track, path, fileFields);

    /// <summary>Replaces every Entry; <paramref name="start"/>, one of the new ones, is the playing Entry.</summary>
    public void Replace(Entry[] newEntries, Entry start)
    {
        entries = newEntries;
        queued = [];
        onceQueued.Clear();
        queuedSinceStart = 0;
        playing = -1;
        MoveTo(start);
    }

    /// <summary>
    /// Takes a saved list with its <b>Queued entries</b>. The playing Entry is the one at <paramref name="savedIndex"/> if it still has
    /// <paramref name="savedPath"/>, else the first with that path, else none.
    /// </summary>
    public void Restore(Entry[] savedEntries, int? savedIndex, string? savedPath, Entry[] savedQueued)
    {
        entries = savedEntries;
        playing = savedIndex is { } index && index >= 0 && index < entries.Length && entries[index].Path == savedPath
            ? index
            : Array.FindIndex(entries, entry => entry.Path == savedPath);
        queued = [.. savedQueued.Where(entry => entry != Playing)];
        onceQueued.UnionWith(queued.Select(entry => entry.Id));
        // Going back from the playing Entry must not lose it to what is queued after it.
        if (queued.Length > 0 && Playing is { } current) onceQueued.Add(current.Id);
    }

    /// <summary>
    /// Makes <paramref name="entry"/>, which is in the list, the playing one. Moving on uses up the
    /// <b>Queued entries</b> up to it, played or passed over; moving back puts those it goes back over at
    /// the front of the queue again, so they still play next.
    /// </summary>
    public void MoveTo(Entry entry)
    {
        var index = IndexOf(entry);
        if (index == playing) return;
        var place = Array.FindIndex(queued, other => other.Id == entry.Id);
        if (place >= 0) queued = queued[(place + 1)..];
        else if (index > playing) queued = [];
        else queued = [.. entries[(index + 1)..(playing + 1)].Where(other => onceQueued.Contains(other.Id)).Except(queued), .. queued];
        queuedSinceStart = 0;
        playing = index;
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
        onceQueued.UnionWith(added.Select(entry => entry.Id));
    }

    /// <summary>
    /// Inserts new Entries as <b>Queued entries</b> directly after the playing one, before all that are
    /// queued: moving to the first of them uses up none of those.
    /// </summary>
    public void QueueFirst(IReadOnlyList<Entry> added)
    {
        queuedSinceStart = 0;
        QueueNext(added);
    }

    /// <summary>Appends new Entries to the list; they are not queued.</summary>
    public void QueueLast(IReadOnlyList<Entry> added) => entries = [.. entries, .. added];

    /// <summary>
    /// As <see cref="QueueNext"/>, but with nothing queued yet, the <paramref name="playFirst"/> Entries
    /// after the playing one become <b>Queued entries</b> before the new ones, where they are.
    /// </summary>
    public void QueueAlbumNext(IReadOnlyList<Entry> added, int playFirst)
    {
        if (queued.Length == 0)
        {
            queued = entries[(playing + 1)..(playing + 1 + playFirst)];
            queuedSinceStart = playFirst;
            onceQueued.UnionWith(queued.Select(entry => entry.Id));
        }

        QueueNext(added);
    }

    private int IndexOf(Entry entry) => Array.FindIndex(entries, other => other.Id == entry.Id);
}
