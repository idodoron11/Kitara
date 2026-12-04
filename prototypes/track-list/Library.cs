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
    public int Version;                                   // bumped on any edit, invalidates rank caches
    readonly Dictionary<string, (int ver, int[] rank)> _ranks = new();

    /// <summary>Spec UI-08 sort key: leading "The " moves to the end; "The The" stays.</summary>
    public static string SortKey(string s) =>
        s.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && !s.Equals("The The", StringComparison.OrdinalIgnoreCase) ? s[4..] + "  The " : s;

    /// <summary>
    /// Per-field sort rank per track id. Text fields: distinct values sorted once with culture rules, so sorting the
    /// whole list compares ints, not strings. Numbers: the value itself. Rebuilt when the library changes.
    /// </summary>
    public int[] Rank(Field f)
    {
        if (_ranks.TryGetValue(f.Id, out var c) && c.ver == Version) return c.rank;
        var rank = new int[Tracks.Count];
        if (f.Number is { } num)
        {
            // Order-preserving compression of long values into ints.
            var vals = new long[Tracks.Count];
            for (int i = 0; i < vals.Length; i++) vals[i] = num(Tracks[i]);
            var distinct = vals.Distinct().ToArray(); Array.Sort(distinct);
            var map = new Dictionary<long, int>(distinct.Length);
            for (int i = 0; i < distinct.Length; i++) map[distinct[i]] = i;
            for (int i = 0; i < vals.Length; i++) rank[i] = map[vals[i]];
        }
        else
        {
            var key = f.SortText ?? f.Text;
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new string[Tracks.Count];
            for (int i = 0; i < keys.Length; i++) { keys[i] = key(Tracks[i]); map.TryAdd(keys[i], 0); }
            var distinct = map.Keys.ToArray();
            Array.Sort(distinct, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase));
            for (int i = 0; i < distinct.Length; i++) map[distinct[i]] = i;
            for (int i = 0; i < keys.Length; i++) rank[i] = map[keys[i]];
        }
        _ranks[f.Id] = (Version, rank);
        return rank;
    }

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
