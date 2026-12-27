using System.Runtime.InteropServices;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>What shuffle picks at random.</summary>
public enum ShuffleBy
{
    /// <summary>Single <b>Tracks</b>, and as one the Tracks of an album that are tagged to be kept in sequence.</summary>
    Track,

    /// <summary>Whole albums.</summary>
    Album,
}

/// <summary>What shuffle prefers to pick.</summary>
public enum ShuffleMode
{
    /// <summary>Nothing: all are equally likely.</summary>
    Random,

    /// <summary>Higher rated <b>Tracks</b>, or albums with <see cref="ShuffleBy.Album"/>, tend to come first. A loved Track counts as rated the highest.</summary>
    HigherRated,

    /// <summary>Tracks, or albums, added to the <b>Library</b> recently tend to come first.</summary>
    RecentlyAdded,

    /// <summary>The same artist again or another, as <see cref="ShuffleSettings.SameArtistBias"/> says; always picks single Tracks.</summary>
    Artist,
}

/// <summary>How shuffle orders the <b>Now Playing list</b>.</summary>
/// <param name="By">What it picks.</param>
/// <param name="ShuffleAlbumTracks">With <see cref="ShuffleBy.Album"/>: an album's Tracks play together in random order, not by disc and track number.</param>
/// <param name="Mode">What it prefers.</param>
/// <param name="SameArtistBias">
/// With <see cref="ShuffleMode.Artist"/>: from -1, an artist is drawn at random for every pick, to 1, the
/// same artist goes on while it has Tracks.
/// </param>
public sealed record ShuffleSettings(
    ShuffleBy By = ShuffleBy.Track, bool ShuffleAlbumTracks = false, ShuffleMode Mode = ShuffleMode.Random, double SameArtistBias = 0);

/// <summary>
/// The random order that plays while shuffle is on: the <b>Entries</b> that played, the playing one and
/// those still to play. <b>Queued entries</b> are in it only once they played. Like
/// <see cref="EntryList"/>, which keeps it in step with the list, it has no thread of its own.
/// </summary>
/// <param name="fieldsOf">Reads the given <b>Fields</b> of each of the given Entries, in order.</param>
/// <param name="keptInSequence">Reads which <b>Tracks</b> are tagged to be kept in sequence.</param>
internal sealed partial class ShuffleOrder(
    Random random,
    Func<IReadOnlyList<Entry>, IReadOnlyList<FieldCode>, IReadOnlyList<FieldValues>> fieldsOf,
    Func<IReadOnlyList<TrackId>> keptInSequence)
{
    private const int PreviousAlbumReach = 250;
    private const int PreferenceBands = 15;
    private const int HighestRating = 100;

    private static readonly FieldCode[] AlbumTrackFields = [.. Album.Fields, FieldCode.DiscNo, FieldCode.TrackNo];

    private Lazy<Entry[]> _making = Made([]); // replaced, never changed in place: sequences read it later
    private int _place = -1; // the playing Entry's in it; -1 when none plays
    private Entry[]? _nextRound;
    private IReadOnlyList<Entry>? _nextRoundOf; // the list it was made for
    private Entry? _nextRoundAfter; // the Entry it was made to follow

    /// <summary>Used by the next order that is made; see <see cref="Rearrange"/>.</summary>
    public ShuffleSettings Settings { get; set; } = new();

    /// <summary>What <see cref="Arrange"/> reads of every Entry with the <see cref="Settings"/>, all in one go.</summary>
    public IReadOnlyList<FieldCode> FieldsNeeded =>
        Settings.Mode == ShuffleMode.Artist ? [FieldCode.Artist]
        : Settings.By == ShuffleBy.Album ? [.. AlbumTrackFields, .. RankFields]
        : RankFields;

    /// <summary>What <see cref="PreferBest"/> goes by.</summary>
    private FieldCode[] RankFields => Settings.Mode switch
    {
        ShuffleMode.RecentlyAdded => [FieldCode.FileDateAdded],
        ShuffleMode.HigherRated when Settings.By == ShuffleBy.Album => [FieldCode.RatingAlbum],
        ShuffleMode.HigherRated => [FieldCode.Rating, FieldCode.RatingLoveBan],
        _ => [],
    };

    /// <summary>
    /// The Entries that played, the playing one and those still to play. A new order is only made when
    /// something asks for it, so the Entry it begins with can start before: with a big list it takes a while.
    /// </summary>
    private Entry[] Order
    {
        get => _making.Value;
        set => _making = Made(value);
    }

    /// <summary>The Entries on the <b>Skip list</b>. They are in the order like all others; whoever plays it passes over them.</summary>
    public IReadOnlySet<EntryId> Skipped
    {
        get;
        set
        {
            field = value;
            _nextRound = null;
        }
    } = new HashSet<EntryId>();

    /// <summary>The Entries still to play, in order.</summary>
    public IEnumerable<Entry> ToPlay
    {
        get
        {
            var (from, next) = (_making, _place + 1);
            return Rest();

            IEnumerable<Entry> Rest()
            {
                foreach (var entry in from.Value.Skip(next)) yield return entry;
            }
        }
    }

    /// <summary>The Entries that played before the playing one, latest first.</summary>
    public IEnumerable<Entry> Played => Order.Take(Math.Max(_place, 0)).Reverse();

    /// <summary>
    /// Makes a new order of <paramref name="entries"/>, in which nothing has played before
    /// <paramref name="playing"/>. With nothing queued, the rest of its album or sequence plays first.
    /// </summary>
    public void Begin(IReadOnlyList<Entry> entries, Entry? playing, IReadOnlyList<Entry> queued)
    {
        _making = new Lazy<Entry[]>(
            () =>
            {
                var waiting = queued.Select(entry => entry.Id).ToHashSet();
                return Arrange([.. entries.Where(entry => !waiting.Contains(entry.Id))], playing, finishesUnit: queued.Count == 0);
            },
            LazyThreadSafetyMode.PublicationOnly); // a read that failed is tried again
        _place = playing is null ? -1 : 0;
        _nextRound = null;
    }

    /// <summary>Orders the Entries still to play again, for new <see cref="Settings"/>.</summary>
    /// <param name="finishesUnit">As for <see cref="Arrange"/>.</param>
    public void Rearrange(bool finishesUnit)
    {
        var playing = _place < 0 ? null : Order[_place];
        Order = [.. Order.Take(_place), .. Arrange([.. Order.Skip(Math.Max(_place, 0)).DistinctBy(entry => entry.Id)], playing, finishesUnit)];
        _nextRound = null;
    }

    /// <summary>Adds Entries that are new in the list; they play after all others.</summary>
    public void Append(IReadOnlyList<Entry> added) => Order = [.. Order, .. added];

    /// <summary>
    /// The order that follows when this one has run out: all of <paramref name="entries"/>, the list. It stays the same
    /// until it begins, another Entry plays or the list changes. When it can, it begins with another album, sequence or
    /// Track than this one ends with. The skipped ones come last.
    /// </summary>
    public IReadOnlyList<Entry> NextRound(IReadOnlyList<Entry> entries)
    {
        var last = Current;
        if (_nextRound is null || !ReferenceEquals(entries, _nextRoundOf) || last?.Id != _nextRoundAfter?.Id)
        {
            _nextRound = Skipped.Count == 0
                ? Arrange(entries, first: null, last: last)
                : [.. Arrange([.. entries.Where(entry => !IsSkipped(entry))], first: null, last: last), .. Arrange([.. entries.Where(IsSkipped)], first: null)];
            _nextRoundOf = entries;
            _nextRoundAfter = last;
        }

        return _nextRound;
    }

    /// <summary>Whether the playing <paramref name="entry"/> plays again because this order ran out and the next begins with it.</summary>
    public bool BeginsAgainWith(Entry entry) => _nextRound is [var first, ..] && first.Id == entry.Id && _nextRoundAfter?.Id == entry.Id && ToPlay.All(IsSkipped);

    /// <summary>
    /// Moves on to <paramref name="entry"/>: one still to play, one of the next round, or a <b>Queued
    /// entry</b>. Those it passes over do not play any more in this round, but the skipped ones play at
    /// its end if they are taken off the <b>Skip list</b> before.
    /// </summary>
    /// <param name="isQueued">It is a Queued entry, so it uses up nothing of this round, also when the next one holds it too.</param>
    public void MoveOnTo(Entry entry, bool isQueued)
    {
        var played = Order[..(_place + 1)];
        if (IndexOf(entry, Order, _place + 1) is >= 0 and var next)
        {
            if (next > _place + 1) Order = [.. played, .. Order[next..], .. Order[(_place + 1)..next].Where(IsSkipped)];
        }
        else if (!isQueued && _nextRound is not null && IndexOf(entry, _nextRound, 0) is >= 0 and var start)
        {
            played = played[^Math.Min(played.Length, _nextRound.Length)..]; // or repeating a list would keep ever more
            Order = [.. played, .. _nextRound[start..]];
            _nextRound = null;
        }
        else
        {
            Order = [.. played, entry, .. ToPlay];
        }

        _place = played.Length;
    }

    /// <summary>Moves on to <paramref name="entry"/>, any in the list, ahead of all still to play, which stay in their order without it.</summary>
    /// <param name="forgetsPlayed">Nothing has played before it any more.</param>
    public void JumpTo(Entry entry, bool forgetsPlayed)
    {
        Entry[] played = forgetsPlayed ? [] : Order[..(_place + 1)];
        Order = [.. played, entry, .. ToPlay.Where(other => other.Id != entry.Id)];
        _place = played.Length;
        _nextRound = null;
    }

    /// <summary>Forgets the Entries that played longest ago, so that <paramref name="count"/> stay before the playing one.</summary>
    /// <returns>Those that are not in the order any more: none that plays again.</returns>
    public Entry[] ForgetPlayed(int count)
    {
        var surplus = _place - count;
        if (surplus <= 0) return [];
        var forgotten = Order[..surplus];
        Order = Order[surplus..];
        _place = count;
        return [.. forgotten.Except(Order)];
    }

    /// <summary>
    /// Goes back to <paramref name="entry"/>: one that played, or another of an album that played, which
    /// then takes the place of the album's latest. What it goes back over plays again after it, in the
    /// same order, except for those <paramref name="isQueued"/> holds for: they leave the order. Each
    /// Entry is only once among those still to play. An Entry of neither kind follows the playing one, and uses up nothing.
    /// </summary>
    /// <returns>Those that left it, in the order they played.</returns>
    public Entry[] GoBackTo(Entry entry, Func<Entry, bool> isQueued)
    {
        var hasPlayed = true;
        var target = _place <= 0 ? -1 : Array.FindLastIndex(Order, _place - 1, other => other.Id == entry.Id);
        if (target < 0)
        {
            hasPlayed = false;
            target = LatestOfAlbum(entry) is >= 0 and var latest ? latest : _place + 1;
        }

        var over = Order[(hasPlayed ? target + 1 : target)..(_place + 1)];
        Entry[] left = [.. over.Where(other => other.Id != entry.Id && isQueued(other)).DistinctBy(other => other.Id)];
        // Back in the round before, the round after it holds again what it goes back over, and the Entry itself.
        var seen = left.Append(entry).Select(other => other.Id).ToHashSet();
        Order = [.. Order[..target], entry, .. over.Concat(ToPlay).Where(other => seen.Add(other.Id))];
        _place = target;
        return left;
    }

    /// <summary>
    /// <paramref name="entries"/> in the random order the <see cref="Settings"/> ask for: albums, sequences
    /// or single Entries at random or with a preference, each by disc and track number or shuffled itself.
    /// </summary>
    /// <param name="first">One of the entries, which comes first whatever the numbers say.</param>
    /// <param name="finishesUnit">What comes after <paramref name="first"/> in its album or sequence follows it directly.</param>
    /// <param name="last">Its album, sequence or Track does not come first, if there is another.</param>
    /// <param name="fields">The <see cref="FieldsNeeded"/> of each of the entries; null to read them.</param>
    public Entry[] Arrange(IReadOnlyList<Entry> entries, Entry? first, bool finishesUnit = true, Entry? last = null, IReadOnlyList<FieldValues>? fields = null)
    {
        fields ??= FieldsNeeded.Count == 0 ? [] : fieldsOf(entries, FieldsNeeded);
        if (Settings.Mode == ShuffleMode.Artist) return ArrangeByArtist(entries, fields, first, last);

        var units = UnitsOf(entries, fields);
        var shufflesTracks = Settings is { By: ShuffleBy.Album, ShuffleAlbumTracks: true };
        if (shufflesTracks)
        {
            foreach (var unit in units) random.Shuffle(unit);
        }

        Entry[] beginning = [];
        if (first is not null && UnitWith(first) is >= 0 and var index)
        {
            var unit = units[index];
            var at = IndexOf(first, unit, 0);
            Entry[] others = [.. unit[..at], .. unit[(at + 1)..]];
            (beginning, units[index]) =
                !finishesUnit ? ([first], others)
                : shufflesTracks ? ([first, .. others], [])
                : (unit[at..], unit[..at]);
        }

        random.Shuffle(units);
        if (Settings.Mode is ShuffleMode.HigherRated or ShuffleMode.RecentlyAdded) units = PreferBest(units, entries, fields);
        if (last is not null && units.Length > 1 && UnitWith(last) == 0)
        {
            var other = Settings.Mode == ShuffleMode.Random ? random.Next(1, units.Length) : 1; // the next best
            (units[0], units[other]) = (units[other], units[0]);
        }

        return [.. beginning, .. units.SelectMany(unit => unit)];

        int UnitWith(Entry entry) => Array.FindIndex(units, unit => IndexOf(entry, unit, 0) >= 0);
    }

    /// <summary>
    /// The shuffled <paramref name="units"/> with the best tending to come first, in no strict order: from
    /// best to worst they fall into equal bands, and the lower a unit's band number times a random number, the earlier it comes.
    /// </summary>
    private Entry[][] PreferBest(Entry[][] units, IReadOnlyList<Entry> entries, IReadOnlyList<FieldValues> fields)
    {
        units = [.. units.Where(unit => unit.Length > 0)];
        var ranks = entries.Zip(fields).ToDictionary(pair => pair.First.Id, pair => RankOf(pair.Second));

        var bandSize = (units.Length + PreferenceBands - 1) / PreferenceBands;
        return
        [
            .. units
                .OrderByDescending(unit => unit.Max(entry => ranks[entry.Id])) // those equal stay shuffled
                .Select((unit, index) => (Unit: unit, Key: ((index / bandSize) + 1) * random.NextDouble()))
                .OrderBy(keyed => keyed.Key)
                .Select(keyed => keyed.Unit),
        ];

        // Without a rating or date an Entry is as good as the worst.
        long RankOf(FieldValues values) =>
            Settings.Mode == ShuffleMode.RecentlyAdded ? values[FieldCode.FileDateAdded].Date?.Ticks ?? 0
            : Settings.By == ShuffleBy.Album ? values[FieldCode.RatingAlbum].Rating ?? 0
            : values[FieldCode.RatingLoveBan].Text == "L" ? HighestRating
            : values[FieldCode.Rating].Rating ?? 0;
    }

    /// <summary>
    /// <paramref name="entries"/> one by one: before each, chance decides by the
    /// <see cref="ShuffleSettings.SameArtistBias"/> whether the artist goes on or one is drawn, which may be the same again.
    /// </summary>
    /// <param name="first">As for <see cref="Arrange"/>; its artist is the one that goes on.</param>
    /// <param name="last">As for <see cref="Arrange"/>.</param>
    private Entry[] ArrangeByArtist(IReadOnlyList<Entry> entries, IReadOnlyList<FieldValues> fields, Entry? first, Entry? last)
    {
        var artistOfFirst = "";
        var shuffled = new List<(Entry Entry, string Artist)>(entries.Count);
        foreach (var (entry, values) in entries.Zip(fields))
        {
            var artist = values[FieldCode.Artist].Text ?? "";
            if (entry.Id == first?.Id) artistOfFirst = artist;
            else shuffled.Add((entry, artist));
        }

        random.Shuffle(CollectionsMarshal.AsSpan(shuffled));
        var artists = shuffled.GroupBy(pair => pair.Artist, pair => pair.Entry, StringComparer.OrdinalIgnoreCase).ToList();
        var left = artists.ConvertAll(artist => StackOf([.. artist]));
        var current = first is null ? -1 : artists.FindIndex(artist => string.Equals(artist.Key, artistOfFirst, StringComparison.OrdinalIgnoreCase));

        var chanceOfSame = (Math.Clamp(Settings.SameArtistBias, -1, 1) + 1) / 2;
        var arranged = new List<Entry>(entries.Count);
        if (first is not null) arranged.Add(first);
        while (left.Count > 0)
        {
            if (current < 0 || random.NextDouble() >= chanceOfSame) current = random.Next(left.Count);
            arranged.Add(left[current].Pop());
            if (left[current].Count > 0) continue;
            left[current] = left[^1];
            left.RemoveAt(left.Count - 1);
            current = -1;
        }

        // The only one of its artist that would come first plays at the end instead.
        return last is not null && arranged is [var start, ..] && start.Id == last.Id ? [.. arranged.Skip(1), last] : [.. arranged];

        // Shuffled already; the last one is not picked first of several.
        Stack<Entry> StackOf(Entry[] ofArtist)
        {
            if (last is not null && ofArtist.Length > 1 && ofArtist[^1].Id == last.Id)
            {
                var other = random.Next(ofArtist.Length - 1);
                (ofArtist[^1], ofArtist[other]) = (ofArtist[other], ofArtist[^1]);
            }

            return new Stack<Entry>(ofArtist);
        }
    }

    /// <summary>What is picked as one, each by disc and track number (those without come first, then as they are listed).</summary>
    /// <param name="fields">As for <see cref="Arrange"/>, not null.</param>
    private Entry[][] UnitsOf(IReadOnlyList<Entry> entries, IReadOnlyList<FieldValues> fields)
    {
        var grouped = entries;
        IEnumerable<Entry> singles = [];
        if (Settings.By == ShuffleBy.Track)
        {
            grouped = KeptInSequence(entries);
            if (grouped.Count == 0) return [.. entries.Select(entry => new[] { entry })];
            fields = fieldsOf(grouped, AlbumTrackFields);
            singles = entries.ExceptBy(grouped.Select(entry => entry.Id), entry => entry.Id);
        }

        return
        [
            .. grouped.Zip(fields, (entry, values) => (Entry: entry, Fields: values))
                .GroupBy(track => Album.Of(track.Fields) is { } album ? album : (object)track.Entry.Id)
                .Select(unit => unit
                    .OrderBy(track => track.Fields[FieldCode.DiscNo].Number ?? 0)
                    .ThenBy(track => track.Fields[FieldCode.TrackNo].Number ?? 0)
                    .Select(track => track.Entry).ToArray()),
            .. singles.Select(entry => new[] { entry }),
        ];
    }

    /// <summary>The Entries whose Tracks are tagged to be kept in sequence; a file outside the <b>Library</b> cannot be.</summary>
    private Entry[] KeptInSequence(IReadOnlyList<Entry> entries)
    {
        var kept = keptInSequence().ToHashSet();
        return kept.Count == 0 ? [] : [.. entries.Where(entry => entry.Track is { } track && kept.Contains(track))];
    }

    /// <summary>The place of the latest Entry before the playing one that is of <paramref name="entry"/>'s album; -1 without one.</summary>
    private int LatestOfAlbum(Entry entry)
    {
        Entry[] played = [.. Played.Take(PreviousAlbumReach)];
        if (played.Length == 0) return -1;
        var albums = fieldsOf([entry, .. played], Album.Fields).Select(Album.Of).ToArray();
        return albums[0] is { } album && Array.IndexOf(albums, album, 1) is >= 0 and var found ? _place - found : -1;
    }

    private static Lazy<Entry[]> Made(Entry[] order) => new(order);

    private bool IsSkipped(Entry entry) => Skipped.Contains(entry.Id);

    private static int IndexOf(Entry entry, Entry[] entries, int from) =>
        from >= entries.Length ? -1 : Array.FindIndex(entries, from, other => other.Id == entry.Id);
}
