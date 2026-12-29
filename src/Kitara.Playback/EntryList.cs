using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>
/// The rules of the <b>Now Playing list</b>: its <b>Entries</b>, which one plays, and which plays
/// after it. It knows no player, no database and no thread; <see cref="NowPlaying"/> drives it from
/// one thread and does what it answers.
/// </summary>
/// <param name="shuffle">The order that plays instead of the list's while shuffle is on.</param>
internal sealed partial class EntryList(ShuffleOrder shuffle)
{
    private const int NextAlbumReach = 128;
    private const int WholeListChunk = 1_000; // how many Entries at a time are asked for their album, when it may take all

    /// <summary>How many Entries before the playing one going back an album looks at.</summary>
    public const int PreviousAlbumReach = 250;

    private Entry[] _entries = []; // replaced, never changed in place: snapshots hold it
    private Entry[] _queued = []; // in play order; replaced, as _entries is
    private readonly HashSet<EntryId> _onceQueued = []; // the Entries that are or were queued
    private int _queuedSinceStart; // how many of them, from the first, were queued since the playing Entry started
    private int _playing = -1; // or where the list goes on from while the playing Entry is outside it
    private Entry? _outside; // the playing Entry when the user took it out of the list while it plays
    private Entry? _selected; // what the user selected to play next; not in the list, which may hold its Track
    private long _lastId;

    /// <summary>The Entries in order; a new object after every change.</summary>
    public IReadOnlyList<Entry> Entries => _entries;

    /// <summary>The playing Entry; null when none is. It is not in the list when the user took it out while it plays.</summary>
    public Entry? Playing => _outside ?? Place;

    /// <summary>The playing Entry's place in <see cref="Entries"/>; null when none plays, or it is not in the list.</summary>
    public int? PlayingIndex => _outside is not null || _playing < 0 ? null : _playing;

    /// <summary>The Entry the list goes on from: the playing one if it is in the list.</summary>
    private Entry? Place => _playing < 0 ? null : _entries[_playing];

    /// <summary>The playing Entry stopped: when it is not in the list, playback is at <see cref="Place"/> then.</summary>
    public void LetGoOfRemoved() => _outside = null;

    /// <summary>The <b>Queued entries</b> in the order they play; a new object after every change.</summary>
    public IReadOnlyList<Entry> Queued => _queued;

    /// <summary>How many of <see cref="Queued"/>, from the first, were queued since the playing Entry started; <see cref="QueueNext"/> goes on after them.</summary>
    public int QueuedSinceStart => _queuedSinceStart;

    /// <summary>What starts by itself when an Entry ends.</summary>
    public RepeatMode Repeat { get; set; }

    /// <summary>Whether the Entries play in random order, set by <see cref="SetShuffled"/>. The list itself keeps its order.</summary>
    public bool IsShuffled { get; private set; }

    /// <summary>
    /// The Entry at whose end playback stops, set by <see cref="SetStopAfter"/>; null when none is.
    /// The sequences to play from end with it, so nothing goes on past it.
    /// </summary>
    public Entry? StopAfter { get; private set; }

    /// <summary>Which Entry starts by itself when the playing one ends (the first to play when none is); null when playback ends with it.</summary>
    public Entry? AfterPlaying => AfterEnd.FirstOrDefault();

    /// <summary>
    /// The Entries to try, in order, when the playing one ends: with <see cref="RepeatMode.One"/> it
    /// comes first itself. Next instead goes through <see cref="AfterNext"/>.
    /// </summary>
    public IEnumerable<Entry> AfterEnd =>
        Playing is not { } ended ? Following
        : ended.Id == StopAfter?.Id ? []
        : Repeat == RepeatMode.One ? Following.Prepend(ended)
        : AfterNext;

    /// <summary>The Entries to try, in order, with Next: what the user selected when nothing is queued and it is not skipped, then <see cref="Following"/>.</summary>
    public IEnumerable<Entry> AfterNext
    {
        get
        {
            if (_selected is not { } wanted || _queued.Length > 0 || wanted.Track == Playing?.Track) return Following;
            var next = Array.Find(_entries, entry => entry.Track == wanted.Track && !IsSkipped(entry));
            if (next is null && Array.Exists(_entries, entry => entry.Track == wanted.Track)) return Following;
            next ??= wanted;
            return Pass(InOrder.Where(entry => entry.Id != next.Id).Prepend(next));
        }
    }

    /// <summary>
    /// The Entries to move on to from the playing one, in order: the Upcoming ones, then with
    /// <see cref="RepeatMode.All"/> the rest of the list from its first Entry, or when shuffled of a new random order.
    /// </summary>
    public IEnumerable<Entry> Following => Pass(InOrder);

    /// <summary>
    /// The <b>Upcoming entries</b>, in the order they would play: the <b>Queued entries</b>, then the list
    /// after the last of them, or when shuffled what is left of the random order. Those on the <b>Skip list</b>
    /// are left out, and so is the playing one when the last Queued entry is before it in the list. Like every sequence here, it stays as it is when the list changes.
    /// </summary>
    public IEnumerable<Entry> Upcoming => WithoutSkipped(InOrder);

    /// <summary>As <see cref="Upcoming"/>, with the skipped Entries where they would play.</summary>
    private IEnumerable<Entry> InOrder => IsShuffled ? _queued.Concat(shuffle.ToPlay)
        : _queued.Length == 0
        ? _entries.Skip(_playing + 1)
        : _queued.Concat(_entries.Skip(IndexOf(_queued[^1]) + 1).ExceptBy(_queued.Select(entry => (EntryId?)entry.Id).Append(Playing?.Id), entry => entry.Id));

    /// <summary>The Entries before the playing one, nearest first; when shuffled those that played before it, latest first. Without the skipped ones.</summary>
    public IEnumerable<Entry> Earlier
    {
        get
        {
            var before = IsShuffled ? shuffle.Played : _entries.Take(_playing).Reverse();
            return WithoutSkipped(_outside is not null && Place is { } last ? before.Prepend(last) : before);
        }
    }

    /// <summary>Whether <paramref name="entry"/> is the playing one or before it in the list; never when shuffled, as the list then does not say what played.</summary>
    public bool IsUpToPlaying(Entry entry) => !IsShuffled && IndexOf(entry) <= _playing;

    /// <summary>The playing Entry, then those to move on to when it cannot play.</summary>
    public IEnumerable<Entry> PlayingAndFollowing => Playing is { } entry ? Pass(InOrder.Prepend(entry), entry) : Following;

    /// <summary>
    /// <paramref name="entry"/>, which is in the list, then the Entries to move on to when it cannot play:
    /// after an <b>Upcoming entry</b> in the order they would play, after an earlier one in list order, or
    /// when shuffled all that are left. It may be skipped itself.
    /// </summary>
    public IEnumerable<Entry> StartingAt(Entry entry) => Pass(
        InOrder.Any(other => other.Id == entry.Id) ? InOrder.SkipWhile(other => other.Id != entry.Id)
        : IsShuffled ? InOrder.Prepend(entry)
        : _entries.SkipWhile(other => other.Id != entry.Id), entry);

    /// <summary>
    /// <paramref name="entry"/>, which the user chose in the list, then the Entries to move on to when it
    /// cannot play: as <see cref="StartingAt"/>, but when shuffled all others that are left.
    /// </summary>
    public IEnumerable<Entry> Choosing(Entry entry) =>
        IsShuffled ? Pass(InOrder.Where(other => other.Id != entry.Id).Prepend(entry), entry) : StartingAt(entry);

    /// <summary>
    /// One pass over what plays: <paramref name="order"/>, then with <see cref="RepeatMode.All"/> the rest of the
    /// list from its first Entry, or of a new random order; no further than <see cref="StopAfter"/>, also if that is
    /// skipped. Skipped Entries are left out, but for <paramref name="started"/>.
    /// </summary>
    private IEnumerable<Entry> Pass(IEnumerable<Entry> order, Entry? started = null) =>
        WithoutSkipped(Through(StopAfter, Repeat == RepeatMode.All ? order.UnionBy(NextRound(), entry => entry.Id) : order), started);

    /// <summary>All Entries as they play once <see cref="Upcoming"/> has run out. A new random order is made only when it is read.</summary>
    private IEnumerable<Entry> NextRound()
    {
        foreach (var entry in IsShuffled ? shuffle.NextRound(_entries) : _entries) yield return entry;
    }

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
    /// The list's first Entry of the album before that is not skipped: that of the nearest of the 250 Entries before the
    /// playing one with another album than it; null without one.
    /// </summary>
    /// <param name="albumsOf">As for <see cref="FindNextAlbum"/>.</param>
    public Entry? FindPreviousAlbum(Func<IReadOnlyList<Entry>, IReadOnlyList<Album?>> albumsOf)
    {
        if (FindAnotherAlbum(Earlier.Take(PreviousAlbumReach), albumsOf) is not { } before) return null;
        foreach (var chunk in WithoutSkipped(_entries).Chunk(WholeListChunk))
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
    public Entry Create(TrackId? track, string path, FieldValues? fileFields = null) => new(new EntryId(++_lastId), track, path, fileFields);

    /// <summary>Replaces every Entry; <paramref name="start"/>, one of the new ones, is the playing Entry.</summary>
    public void Replace(Entry[] newEntries, Entry start)
    {
        Remember(ListChangeKind.Replace, newEntries.Length);
        _entries = newEntries;
        _outside = null;
        StopAfter = null;
        _queued = [];
        if (_skipped.Count > 0) SetSkipped([]);
        _onceQueued.Clear();
        _queuedSinceStart = 0;
        _playing = IndexOf(start);
        if (IsShuffled) shuffle.Begin(_entries, start, _queued);
    }

    /// <summary>
    /// Turns shuffle on, with a new random order in which nothing but the playing Entry has played, or
    /// off, so the list goes on from the playing Entry.
    /// </summary>
    public void SetShuffled(bool on)
    {
        IsShuffled = on;
        ForgetOrderBefore();
        if (on) shuffle.Begin(_entries, Place, _queued);
    }

    /// <summary>Takes new settings for the random order; what is still to play is ordered again.</summary>
    public void SetShuffleSettings(ShuffleSettings settings)
    {
        shuffle.Settings = settings;
        if (!IsShuffled) return;
        ForgetOrderBefore();
        shuffle.Rearrange(finishesUnit: _queued.Length == 0);
    }

    /// <summary>Sets or clears (null) <see cref="StopAfter"/>; an Entry that is not in the list changes nothing.</summary>
    public void SetStopAfter(EntryId? id)
    {
        if (id is null) StopAfter = null;
        else if (Playing?.Id == id) StopAfter = Playing;
        else if (Array.Find(_entries, entry => entry.Id == id) is { } entry) StopAfter = entry;
    }

    /// <summary>
    /// Takes a saved list with its <b>Queued entries</b> and <b>Skip list</b>. The playing Entry is the one at <paramref name="savedIndex"/> if it still has
    /// <paramref name="savedPath"/>, else the first with that path, else none.
    /// </summary>
    /// <param name="savedSinceStart">The <see cref="QueuedSinceStart"/> then.</param>
    public void Restore(Entry[] savedEntries, int? savedIndex, string? savedPath, Entry[] savedQueued, int savedSinceStart, Entry[] savedSkipped)
    {
        _entries = savedEntries;
        _playing = savedIndex is { } index && index >= 0 && index < _entries.Length && _entries[index].Path == savedPath
            ? index
            : Array.FindIndex(_entries, entry => entry.Path == savedPath);
        SetSkipped([.. savedSkipped.Select(entry => entry.Id)]);
        bool StaysQueued(Entry entry) => entry != Playing && !IsSkipped(entry);
        _queued = [.. savedQueued.Where(StaysQueued)];
        _queuedSinceStart = savedQueued.Take(savedSinceStart).Count(StaysQueued);
        _onceQueued.UnionWith(_queued.Select(entry => entry.Id));
        // Going back from the playing Entry must not lose it to what is queued after it.
        if (_queued.Length > 0 && Playing is { } current && !IsSkipped(current)) _onceQueued.Add(current.Id);
    }

    /// <summary>
    /// Sets the <b>Track</b> the user selected to play next, as a new Entry; null for none. It lasts
    /// until its Track plays, or the playing Entry moves other than back or to a <b>Queued entry</b>.
    /// </summary>
    public void Select(Entry? entry) => _selected = entry;

    /// <summary>
    /// Removes Entries from the start of the list, so that <paramref name="count"/> stay before the playing
    /// one; when shuffled those that played longest ago, wherever they are. Those still queued stay.
    /// </summary>
    public void KeepPlayed(int count)
    {
        var played = IsShuffled ? shuffle.ForgetPlayed(count) : _entries[..Math.Max(0, _playing - count)];
        var removed = played.Except(_queued).Select(entry => entry.Id).ToHashSet();
        if (removed.Count == 0) return;
        _playing -= _entries.Take(_playing).Count(entry => removed.Contains(entry.Id));
        _entries = [.. _entries.Where(entry => !removed.Contains(entry.Id))];
        KeepSkipped(id => !removed.Contains(id));
        ForgetStopAfterIfGone();
    }

    /// <summary>
    /// Makes <paramref name="entry"/> the playing one: one in the list, or the one the user selected,
    /// which then joins it at the end. Moving on uses up the <b>Queued entries</b> up to it, played or passed over; moving back puts those it goes back over at
    /// the front of the queue again, so they still play next.
    /// </summary>
    /// <param name="goesBack">The user goes back to it, or starts the playing one again; false when it comes after the playing one, also from the end of the list to its start.</param>
    /// <param name="isChosen">The user chose it in the list: when shuffled nothing has played before it any more, and the rest of the order stays. It leaves the <b>Skip list</b>.</param>
    public void MoveTo(Entry entry, bool goesBack = false, bool isChosen = false)
    {
        if (entry.Id == _outside?.Id) return;
        _outside = null;
        if (isChosen) KeepSkipped(id => id != entry.Id);
        var place = Array.FindIndex(_queued, other => other.Id == entry.Id);
        if (entry.Id == _selected?.Id) _entries = [.. _entries, entry];
        // When shuffled, neither what the user chose in the list nor what they selected uses up what comes before it.
        var jumps = isChosen || (place < 0 && !goesBack && _selected is not null && entry.Track == _selected.Track);
        if ((place < 0 && !goesBack) || entry.Track == _selected?.Track) _selected = null;
        var index = IndexOf(entry);
        Entry[] goneBackOver = [];
        if (jumps && IsShuffled) shuffle.JumpTo(entry, forgetsPlayed: isChosen);
        // A queued one can be the playing one already: when shuffled, after what played since was taken out of the list.
        else if (index == _playing && (goesBack || (place < 0 && !(IsShuffled && shuffle.BeginsAgainWith(entry))))) return;
        else if (IsShuffled && goesBack) goneBackOver = shuffle.GoBackTo(entry, other => _onceQueued.Contains(other.Id));
        else if (IsShuffled) shuffle.MoveOnTo(entry, isQueued: place >= 0);
        else if (goesBack) goneBackOver = [.. _entries[(index + 1)..(_playing + 1)].Where(other => _onceQueued.Contains(other.Id))];
        if (jumps && index == _playing) return;

        var stillQueued = place >= 0 ? _queued[(place + 1)..] : goesBack ? _queued : [];
        _queued = [.. goneBackOver.Except(stillQueued), .. stillQueued];
        _queuedSinceStart = 0;
        _playing = index;
    }

    /// <summary>
    /// Inserts new Entries as <b>Queued entries</b> after the playing one and all that were queued since
    /// it started, so several go in the order they were queued. They play before any queued earlier,
    /// except when shuffled: then they play after everything queued.
    /// </summary>
    public void QueueNext(IReadOnlyList<Entry> added)
    {
        Remember(ListChangeKind.Add, added.Count);
        if (IsShuffled) _queuedSinceStart = _queued.Length;
        InsertQueued(added);
    }

    /// <summary>Queues and inserts new Entries after those queued since the playing one started.</summary>
    private void InsertQueued(IReadOnlyList<Entry> added)
    {
        var last = _queuedSinceStart == 0 ? _playing : IndexOf(_queued[_queuedSinceStart - 1]);
        _entries = [.. _entries[..(last + 1)], .. added, .. _entries[(last + 1)..]];
        if (last < _playing) _playing += added.Count; // the last queued one was moved before it
        _queued = [.. _queued[.._queuedSinceStart], .. added, .. _queued[_queuedSinceStart..]];
        _queuedSinceStart += added.Count;
        _onceQueued.UnionWith(added.Select(entry => entry.Id));
    }

    /// <summary>
    /// Inserts new Entries as <b>Queued entries</b> directly after the playing one, before all that are
    /// queued: moving to the first of them uses up none of those.
    /// </summary>
    public void QueueFirst(IReadOnlyList<Entry> added)
    {
        Remember(ListChangeKind.Add, added.Count);
        _queuedSinceStart = 0;
        InsertQueued(added);
    }

    /// <summary>Appends new Entries to the list, and to the random order when shuffled; they are not queued.</summary>
    public void QueueLast(IReadOnlyList<Entry> added)
    {
        Remember(ListChangeKind.Add, added.Count);
        _entries = [.. _entries, .. added];
        if (IsShuffled) shuffle.Append(added);
    }

    /// <summary>
    /// As <see cref="QueueNext"/>, but with nothing queued yet and not shuffled, the <paramref name="playFirst"/> Entries
    /// that play after the playing one become <b>Queued entries</b> before the new ones, where they are.
    /// </summary>
    public void QueueAlbumNext(IReadOnlyList<Entry> added, int playFirst)
    {
        if (_queued.Length == 0 && !IsShuffled)
        {
            _queued = [.. Upcoming.Take(playFirst)];
            _queuedSinceStart = playFirst;
            _onceQueued.UnionWith(_queued.Select(entry => entry.Id));
        }

        QueueNext(added);
    }

    private int IndexOf(Entry entry) => Array.FindIndex(_entries, other => other.Id == entry.Id);
}
