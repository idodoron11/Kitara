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
    private int playing = -1;
    private long lastId;

    /// <summary>The Entries in order; a new object after every change.</summary>
    public IReadOnlyList<Entry> Entries => entries;

    /// <summary>The playing Entry; null when none is.</summary>
    public Entry? Playing => playing < 0 ? null : entries[playing];

    /// <summary>The playing Entry's place in <see cref="Entries"/>; null when none plays.</summary>
    public int? PlayingIndex => playing < 0 ? null : playing;

    /// <summary>What starts by itself when an Entry ends.</summary>
    public RepeatMode Repeat { get; set; }

    /// <summary>
    /// The Entry at whose end playback stops, set by <see cref="SetStopAfter"/>; null when none is.
    /// The sequences to play from end with it, so nothing goes on past it.
    /// </summary>
    public Entry? StopAfter { get; private set; }

    /// <summary>Which Entry starts by itself when the playing one ends; null when playback ends with it.</summary>
    public Entry? AfterPlaying => AfterEnd.FirstOrDefault();

    /// <summary>
    /// The Entries to try, in order, when the playing one ends: with <see cref="RepeatMode.One"/> it
    /// comes first itself. Next instead goes through <see cref="Following"/>.
    /// </summary>
    public IEnumerable<Entry> AfterEnd =>
        Playing is not { } ended ? Following
        : ended.Id == StopAfter?.Id ? []
        : Repeat == RepeatMode.One ? Following.Prepend(ended)
        : Following;

    /// <summary>
    /// The Entries to move on to from the playing one, in order: the Upcoming ones, then with
    /// <see cref="RepeatMode.All"/> the list from its first Entry through the playing one.
    /// </summary>
    public IEnumerable<Entry> Following => From(playing + 1);

    /// <summary>The <b>Upcoming entries</b>, in the order they would play. Like every sequence here, it stays as it is when the list changes.</summary>
    public IEnumerable<Entry> Upcoming => entries.Skip(playing + 1);

    /// <summary>The Entries before the playing one, nearest first.</summary>
    public IEnumerable<Entry> Earlier => entries.Take(playing).Reverse();

    /// <summary>The playing Entry, then those to move on to when it cannot play.</summary>
    public IEnumerable<Entry> PlayingAndFollowing => From(Math.Max(playing, 0));

    /// <summary><paramref name="entry"/>, which is in the list, then the Entries to move on to when it cannot play.</summary>
    public IEnumerable<Entry> StartingAt(Entry entry) => From(IndexOf(entry));

    /// <summary>The Entries from <paramref name="index"/> on; with <see cref="RepeatMode.All"/>, those before it come after the last.</summary>
    private IEnumerable<Entry> From(int index) =>
        Through(StopAfter, Repeat == RepeatMode.All ? entries.Skip(index).Concat(entries.Take(index)) : entries.Skip(index));

    /// <summary><paramref name="sequence"/>, ending with <paramref name="last"/> when it holds it.</summary>
    private static IEnumerable<Entry> Through(Entry? last, IEnumerable<Entry> sequence)
    {
        foreach (var entry in sequence)
        {
            yield return entry;
            if (entry.Id == last?.Id) yield break;
        }
    }

    /// <summary>The first Entry of another album than the playing one, among the 128 that follow it; null without one.</summary>
    /// <param name="albumsOf">Reads the album of each of the given Entries, in order; null for one without.</param>
    public Entry? FindNextAlbum(Func<IReadOnlyList<Entry>, IReadOnlyList<Album?>> albumsOf) =>
        FindAnotherAlbum(Following.Take(NextAlbumReach), albumsOf)?.Entry;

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
        StopAfter = null;
        MoveTo(start);
    }

    /// <summary>Sets or clears (null) <see cref="StopAfter"/>; an Entry that is not in the list changes nothing.</summary>
    public void SetStopAfter(EntryId? id)
    {
        if (id is null) StopAfter = null;
        else if (Array.Find(entries, entry => entry.Id == id) is { } entry) StopAfter = entry;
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
    public void MoveTo(Entry entry) => playing = IndexOf(entry);

    private int IndexOf(Entry entry) => Array.FindIndex(entries, other => other.Id == entry.Id);
}
