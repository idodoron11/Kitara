// PROTOTYPE: fake in-memory library and the field catalogue the track list draws from.
// No files, no tags written: edits only change memory and set the "not written" mark.
using System.Globalization;

namespace KitaraProto;

public sealed class Track
{
    public int Id;                       // dense 0..N-1, indexes per-track arrays (selection, ranks)
    public string Title = "", Artist = "", AlbumArtist = "", Album = "", Genre = "", Path = "";
    public int Year, Disc, No, Plays;
    public int Seconds;
    public int Rating;                   // 0..10 half stars
    public bool Love;
    public DateTime Added;
    public bool NotWritten;              // edited in Kitara, tag write pending or failed
}

public enum FieldKind { Text, Number, Time, Date, Rating, Love }

public sealed class Field
{
    public required string Id { get; init; }
    public required string Caption { get; init; }
    public required FieldKind Kind { get; init; }
    public required Func<Track, string> Text { get; init; }
    public Func<Track, long>? Number { get; init; }          // numeric fields sort by this
    public Func<Track, string>? SortText { get; init; }      // text fields sort by this (ignore-words key)
    public Action<Track, string>? Set { get; init; }         // null = not editable inline
    public double DefaultWidth { get; init; } = 120;
    public bool Right => Kind is FieldKind.Number or FieldKind.Time;
}

public static class Fields
{
    static string Sk(string s) => Library.SortKey(s);

    public static readonly Field[] All =
    [
        new() { Id = "TrackNo", Caption = "#", Kind = FieldKind.Number, Text = t => t.No.ToString(), Number = t => t.No, DefaultWidth = 36,
                Set = (t, v) => { if (int.TryParse(v, out var n)) t.No = n; } },
        new() { Id = "Title", Caption = "Title", Kind = FieldKind.Text, Text = t => t.Title, DefaultWidth = 240, Set = (t, v) => t.Title = v },
        new() { Id = "Artist", Caption = "Artist", Kind = FieldKind.Text, Text = t => t.Artist, SortText = t => Sk(t.Artist), DefaultWidth = 160, Set = (t, v) => t.Artist = v },
        new() { Id = "Album", Caption = "Album", Kind = FieldKind.Text, Text = t => t.Album, SortText = t => Sk(t.Album), DefaultWidth = 180, Set = (t, v) => t.Album = v },
        new() { Id = "AlbumArtist", Caption = "Album Artist", Kind = FieldKind.Text, Text = t => t.AlbumArtist, SortText = t => Sk(t.AlbumArtist), DefaultWidth = 150, Set = (t, v) => t.AlbumArtist = v },
        new() { Id = "Year", Caption = "Year", Kind = FieldKind.Number, Text = t => t.Year.ToString(), Number = t => t.Year, DefaultWidth = 48,
                Set = (t, v) => { if (int.TryParse(v, out var n)) t.Year = n; } },
        new() { Id = "Genre", Caption = "Genre", Kind = FieldKind.Text, Text = t => t.Genre, DefaultWidth = 90, Set = (t, v) => t.Genre = v },
        new() { Id = "Time", Caption = "Time", Kind = FieldKind.Time, Text = t => $"{t.Seconds / 60}:{t.Seconds % 60:00}", Number = t => t.Seconds, DefaultWidth = 52 },
        new() { Id = "Rating", Caption = "Rating", Kind = FieldKind.Rating, Text = t => (t.Rating / 2.0).ToString("0.#", CultureInfo.InvariantCulture), Number = t => t.Rating, DefaultWidth = 76 },
        new() { Id = "Love", Caption = "Love", Kind = FieldKind.Love, Text = t => t.Love ? "loved" : "", Number = t => t.Love ? 1 : 0, DefaultWidth = 40 },
        new() { Id = "Plays", Caption = "Plays", Kind = FieldKind.Number, Text = t => t.Plays.ToString(), Number = t => t.Plays, DefaultWidth = 48 },
        new() { Id = "Added", Caption = "Date Added", Kind = FieldKind.Date, Text = t => t.Added.ToString("yyyy-MM-dd"), Number = t => t.Added.Ticks, DefaultWidth = 90 },
        new() { Id = "Disc", Caption = "Disc", Kind = FieldKind.Number, Text = t => t.Disc.ToString(), Number = t => t.Disc, DefaultWidth = 40,
                Set = (t, v) => { if (int.TryParse(v, out var n)) t.Disc = n; } },
        new() { Id = "Path", Caption = "File Path", Kind = FieldKind.Text, Text = t => t.Path, DefaultWidth = 320 },
    ];

    public static Field Get(string id) => All.First(f => f.Id == id);
}

public sealed class Library
{
    public List<Track> Tracks { get; } = new();
    /// <summary>Spec UI-08 sort key: leading "The " moves to the end; "The The" stays.</summary>
    public static string SortKey(string s) =>
        s.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && !s.Equals("The The", StringComparison.OrdinalIgnoreCase) ? s[4..] + "  The " : s;

    // V2: value pools per field. Each cached field keeps its distinct sort keys in order and an int rank per track.
    // An edit updates only the edited field, in place: an existing value reuses its rank; a new value is inserted
    // and every higher rank shifts by one (one pass over an int array). Ranks may have gaps; only their order matters.
    sealed class Pool
    {
        public int[] Rank = [];
        public List<string>? Texts;      // text fields: distinct sort keys, in culture order
        public List<long>? Numbers;      // number fields: distinct values, ascending
        public int Version;              // bumped when this field's ranks change
    }
    readonly Dictionary<string, Pool> _pools = new();
    static readonly StringComparer Culture = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);

    /// <summary>Changes to this field's ranks since start; derived caches (natural order, groups) compare it.</summary>
    public int FieldVersion(string id) => _pools.TryGetValue(id, out var p) ? p.Version : 0;
    public int Version;                                   // kept for the benchmark's "rebuild everything" case

    /// <summary>
    /// Per-field sort rank per track id. Text fields: distinct values sorted once with culture rules, so sorting the
    /// whole list compares ints, not strings. Numbers: order-preserving compression into ints.
    /// </summary>
    public int[] Rank(Field f) { lock (_pools) return RankLocked(f); }

    /// <summary>V2: build every field's ranks on worker threads after start, so even the first sort compares ints.</summary>
    public Task WarmUp() => Task.Run(() => Parallel.ForEach(Fields.All, f => { var r = BuildPool(f); lock (_pools) _pools.TryAdd(f.Id, r); }));

    int[] RankLocked(Field f)
    {
        if (_pools.TryGetValue(f.Id, out var c) && c.Rank.Length == Tracks.Count && _builtAt == Version) return c.Rank;
        if (_builtAt != Version) { _pools.Clear(); _builtAt = Version; }
        var pool = BuildPool(f); pool.Version = (c?.Version ?? 0) + 1;
        _pools[f.Id] = pool;
        return pool.Rank;
    }

    Pool BuildPool(Field f)
    {
        var pool = new Pool { Rank = new int[Tracks.Count], Version = 1 };
        var rank = pool.Rank;
        if (f.Number is { } num)
        {
            var vals = new long[Tracks.Count];
            for (int i = 0; i < vals.Length; i++) vals[i] = num(Tracks[i]);
            var distinct = vals.Distinct().ToArray(); Array.Sort(distinct);
            var map = new Dictionary<long, int>(distinct.Length);
            for (int i = 0; i < distinct.Length; i++) map[distinct[i]] = i;
            for (int i = 0; i < vals.Length; i++) rank[i] = map[vals[i]];
            pool.Numbers = [.. distinct];
        }
        else
        {
            var key = f.SortText ?? f.Text;
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new string[Tracks.Count];
            for (int i = 0; i < keys.Length; i++) { keys[i] = key(Tracks[i]); map.TryAdd(keys[i], 0); }
            var distinct = map.Keys.ToArray();
            Array.Sort(distinct, Culture);
            for (int i = 0; i < distinct.Length; i++) map[distinct[i]] = i;
            for (int i = 0; i < keys.Length; i++) rank[i] = map[keys[i]];
            pool.Texts = [.. distinct];
        }
        return pool;
    }
    int _builtAt;

    /// <summary>A tag edit of one field of one track: update that field's ranks in place (no rebuild).</summary>
    public void Edited(Track t, Field f) { lock (_pools) EditedLocked(t, f); lock (_widths) _widths.Remove(f.Id); }

    // Auto-size: widest displayed value of a field over ALL tracks. Only distinct strings are measured (a field has far
    // fewer of them than tracks), and the result is kept until an edit of that field or a library change drops it.
    readonly Dictionary<string, (double Width, int Version)> _widths = new();
    public static string LastStats = "";
    public double WidestText(Field f, Func<string, double> measure, Func<string, double> bound)
    {
        lock (_widths) if (_widths.TryGetValue(f.Id, out var c) && c.Version == Version) return c.Width;
        // Distinct strings, each with a cheap upper bound of its width. Measure the one with the largest bound, then only
        // the strings whose bound still exceeds the best width found, widest bound first: usually a handful.
        var sw0 = System.Diagnostics.Stopwatch.StartNew();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var strs = new List<string>(); var bounds = new List<double>();
        foreach (var t in Tracks) { var s = f.Text(t); if (seen.Add(s)) { strs.Add(s); bounds.Add(bound(s)); } }
        LastStats = $"{strs.Count} distinct, bounds {sw0.Elapsed.TotalMilliseconds:0} ms";
        double w = 0;
        if (strs.Count > 0)
        {
            int top = 0; for (int i = 1; i < bounds.Count; i++) if (bounds[i] > bounds[top]) top = i;
            w = measure(strs[top]);
            var rest = new List<int>(); for (int i = 0; i < bounds.Count; i++) if (i != top && bounds[i] > w) rest.Add(i);
            rest.Sort((a, b) => bounds[b].CompareTo(bounds[a]));
            int nm = 1; foreach (var i in rest) { if (bounds[i] <= w) break; w = Math.Max(w, measure(strs[i])); nm++; }
            LastStats += $", measured {nm}, total {sw0.Elapsed.TotalMilliseconds:0} ms";
        }
        lock (_widths) _widths[f.Id] = (w, Version);
        return w;
    }
    void EditedLocked(Track t, Field f)
    {
        if (!_pools.TryGetValue(f.Id, out var p)) return;          // not cached yet: built on first use
        int at;
        if (p.Numbers is { } nums)
        {
            long v = f.Number!(t);
            at = nums.BinarySearch(v);
            if (at < 0) { at = ~at; Shift(p.Rank, at, nums.Count); nums.Insert(at, v); }
        }
        else
        {
            string v = (f.SortText ?? f.Text)(t);
            var texts = p.Texts!;
            at = texts.BinarySearch(v, Culture);
            if (at < 0) { at = ~at; Shift(p.Rank, at, texts.Count); texts.Insert(at, v); }
        }
        p.Rank[t.Id] = at;
        p.Version++;
    }

    // A new value lands at index `at`: every rank at or above it moves up one. Order-equal culture keys share a rank.
    static void Shift(int[] rank, int at, int count) { if (at >= count) return; for (int i = 0; i < rank.Length; i++) if (rank[i] >= at) rank[i]++; }

    static readonly string[] People = ["Bill Withers", "Billy Idol", "Billy Joel", "The Beatles", "Beatles", "The The", "Blackfield", "Alicia Ramos", "Ana Torres", "Ben Hale", "Carla Moon", "Dexter Pike", "Elena Voss", "Felix Grey", "Gina Lowe", "Hugo Marsh", "Iris Bell", "Jonah Reed", "Kira Stone", "Leo Hart", "Maya Quinn", "Nico Vale", "Omar Field", "Petra Lund", "Rosa Lind", "Sam Kerr", "Tara Wells", "Victor Lane", "Wes Arden"];
    static readonly string[] HePeople = ["איה כורם", "גיל בר הדס", "אביגיל רוז", "יהלי סובול", "אלמה גוב"];
    static readonly string[] HeWords = ["עכשיו", "זה", "ברור", "מלחמה", "יומיומית", "בסוף", "אתה", "תחזור", "אליי", "מלון", "טנגו", "סוף", "האהבה", "באש", "המגדל", "שירים", "לילה", "ים"];
    static readonly string[] First = ["Big", "Red", "Black", "Silver", "Quiet", "Golden", "Paper", "Glass", "Velvet", "Electric", "Hollow", "Northern", "Wild", "Lonely", "Midnight", "Broken"];
    static readonly string[] Second = ["Machine", "Rivers", "Coffee", "Sparrows", "Lanterns", "Harbour", "Engines", "Orchard", "Tides", "Saints", "Echoes", "Wolves", "Hearts", "Signals"];
    static readonly string[] Genres = ["Indie", "R&B", "Rock", "Jazz", "Pop", "Electronic", "Folk", "Soul", "Classical", "Hip-Hop", "Blues", "Country"];
    static readonly string[] Words = ["Ain't", "No", "Sunshine", "Heartaches", "Steal", "Away", "Hush", "Save", "The", "Last", "Dance", "Cherry", "Hill", "Park", "I", "Won't", "Run", "From", "It", "Bitter", "Taste", "Lean", "On", "Me", "Lovely", "Day", "Morning", "Train", "River", "Song", "Stay", "Golden", "Hour", "Night", "Drive", "Slow", "Burn", "Home"];

    public static Library Generate(int trackCount, int seed = 7)
    {
        var lib = new Library();
        var rng = new Random(seed);
        int albumNo = 0;
        while (lib.Tracks.Count < trackCount)
        {
            bool he = rng.Next(8) == 0;
            string artist = he ? HePeople[rng.Next(HePeople.Length)]
                : rng.Next(3) == 0 ? $"{First[rng.Next(First.Length)]} {Second[rng.Next(Second.Length)]}"
                : People[rng.Next(People.Length)] + (albumNo > 400 ? $" {albumNo % 997}" : "");
            string album = he ? string.Join(' ', Enumerable.Range(0, 2 + rng.Next(2)).Select(_ => HeWords[rng.Next(HeWords.Length)]))
                : $"{First[rng.Next(First.Length)]} {Second[rng.Next(Second.Length)]}";
            int year = 1965 + rng.Next(60);
            string genre = Genres[rng.Next(Genres.Length)];
            int discs = rng.Next(10) == 0 ? 2 : 1;
            for (int d = 1; d <= discs && lib.Tracks.Count < trackCount; d++)
            {
                int n = 4 + rng.Next(10);
                for (int no = 1; no <= n && lib.Tracks.Count < trackCount; no++)
                {
                    var pool = he ? HeWords : Words;
                    string title = string.Join(' ', Enumerable.Range(0, 1 + rng.Next(4)).Select(_ => pool[rng.Next(pool.Length)]));
                    lib.Tracks.Add(new Track
                    {
                        Id = lib.Tracks.Count, Title = title, Artist = artist, AlbumArtist = artist, Album = album, Genre = genre, Year = year,
                        Disc = d, No = no, Seconds = 30 + rng.Next(420), Rating = rng.Next(11), Love = rng.Next(12) == 0, Plays = rng.Next(60),
                        Added = new DateTime(2012, 1, 1).AddDays(rng.Next(5000)),
                        Path = $@"M:\Music\{artist}\{album}\{no:00} {title}.flac",
                    });
                }
            }
            albumNo++;
        }
        return lib;
    }
}
