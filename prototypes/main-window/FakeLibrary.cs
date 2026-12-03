// PROTOTYPE: fake in-memory library. No persistence, no real files, no real cover art.
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;

namespace KitaraProto;

public sealed record Track(string Artist, string AlbumArtist, string Album, int Year, string Genre,
    int Disc, int No, string Title, TimeSpan Length, int Rating, string Format)
{
    public string LengthText => $"{(int)Length.TotalMinutes}:{Length.Seconds:00}";
    public string StarsText => new string('★', Rating) + new string('☆', 5 - Rating);
    public string StarsOnly => new string('★', Rating);
    int Seed => No * 37 + Year * 3 + Title.Length * 11;
    public string Bitrate => $"{680 + Seed % 330}k";
    public string Love => Seed % 9 == 0 ? "♥" : "";
    public string Date => $"{Year}-{1 + Seed % 12:00}-{1 + Seed % 28:00}";
}

public sealed class Album
{
    public required string AlbumArtist { get; init; }
    public required string Title { get; init; }
    public required string Genre { get; init; }
    public int Year { get; init; }
    public required IBrush Cover { get; init; }
    public Color Tint { get; init; }
    public bool HasCover { get; init; }
    public string Initials => string.Concat(Title.Split(' ').Take(2).Select(w => w[0]));
    public List<Track> Tracks { get; } = new();
    public string YearGenre => $"{Year} • {Genre}";
    public string Minutes => $"{(int)Math.Round(Tracks.Sum(t => t.Length.TotalMinutes))} mins";
    public IEnumerable<IGrouping<int, Track>> Discs => Tracks.GroupBy(t => t.Disc);
    public bool ShowDiscs => true;
}

public sealed class ArtistGroup
{
    public required string Name { get; init; }
    public List<Album> Albums { get; } = new();
    public string CountText => Albums.Count == 1 ? "1 album" : $"{Albums.Count} albums";
    public IBrush Thumb => Albums[0].Cover;
}

/// <summary>One row of the grouped track list: a group header or a track (headers flattened into the list).</summary>
public sealed class TrackRow
{
    public string? Header { get; init; }
    public string? SubHeader { get; init; }
    public Track? Track { get; init; }
    public int Index { get; init; }
    public bool IsPlaying { get; init; }
    public bool IsHeader => Header != null;
    public bool IsTrack => Track != null;
    public string No => Track is null ? "" : Track.No.ToString();
    public string Title => Track?.Title ?? "";
    public string Artist => Track?.Artist ?? "";
    public string Album => Track?.Album ?? "";
    public string Genre => Track?.Genre ?? "";
    public string Year => Track is null ? "" : Track.Year.ToString();
    public string Time => Track?.LengthText ?? "";
    public string Stars => Track?.StarsText ?? "";
    public string HeaderLine => Header is null ? "" : SubHeader is null ? Header : $"{Header}  ·  {SubHeader}";
}

public static class FakeLibrary
{
    static readonly string[] First = ["Big", "Red", "Black", "Silver", "Quiet", "Golden", "Paper", "Glass", "Velvet", "Electric", "Hollow", "Northern", "Wild", "Lonely", "Midnight", "Broken", "Bright", "Distant", "Little", "Blue"];
    static readonly string[] Second = ["Machine", "Rivers", "Coffee", "Pumas", "Sparrows", "Lanterns", "Harbour", "Engines", "Orchard", "Tides", "Saints", "Echoes", "Wolves", "Hearts", "Satellites", "Mountains", "Kings", "Signals", "Shadows", "Parade"];
    static readonly string[] People = ["Bill Withers", "Billy Idol", "Billy Joe Royal", "Billy Joel", "Billy Sharp", "Blackfield", "Alicia Ramos", "Ana Torres", "Ben Hale", "Carla Moon", "Dexter Pike", "Elena Voss", "Felix Grey", "Gina Lowe", "Hugo Marsh", "Iris Bell", "Jonah Reed", "Kira Stone", "Leo Hart", "Maya Quinn", "Nico Vale", "Omar Field", "Petra Lund", "Quinn Ashby", "Rosa Lind", "Sam Kerr", "Tara Wells", "Uma Price", "Victor Lane", "Wes Arden"];
    static readonly string[] HePeople = ["איה כורם", "גיל בר הדס", "אביגיל רוז", "יהלי סובול", "אלמה גוב"];
    static readonly string[] HeWords = ["עכשיו", "זה", "ברור", "מלחמה", "יומיומית", "בסוף", "אתה", "תחזור", "אליי", "מלון", "דמוקרטיה", "טנגו", "סוף", "האהבה", "מי", "באש", "המגדל", "שירים", "לילה", "ים"];
    static readonly string[] Genres = ["Indie", "R&B", "Rock", "Jazz", "Pop", "Electronic", "Folk", "Soul", "Classical", "Hip-Hop", "Blues", "Country"];
    static readonly string[] Words = ["Ain't", "No", "Sunshine", "Heartaches", "Steal", "Away", "Hush", "Save", "The", "Last", "Dance", "Cherry", "Hill", "Park", "I", "Won't", "Run", "From", "It", "Bitter", "Taste", "Lean", "On", "Me", "Lovely", "Day", "Grandma's", "Hands", "Morning", "Train", "River", "Song", "Stay", "Golden", "Hour", "Night", "Drive", "Slow", "Burn", "Home"];

    public static List<Album> Generate(int albumCount, int seed = 7)
    {
        var rng = new Random(seed);
        var albums = new List<Album>();
        int artistPool = Math.Max(10, albumCount * 2 / 3);
        for (int i = 0; i < albumCount; i++)
        {
            string artist = i < People.Length * 3
                ? (rng.Next(3) == 0 ? $"{First[rng.Next(First.Length)]} {Second[rng.Next(Second.Length)]}" : People[rng.Next(Math.Min(People.Length, artistPool))])
                : $"{People[rng.Next(People.Length)]} {i / People.Length}";
            bool he = rng.Next(6) == 0;
            if (he) artist = HePeople[rng.Next(HePeople.Length)];
            string title = he ? string.Join(' ', Enumerable.Range(0, 2 + rng.Next(3)).Select(_ => HeWords[rng.Next(HeWords.Length)]))
                : rng.Next(4) == 0 ? artist : $"{First[rng.Next(First.Length)]} {Second[rng.Next(Second.Length)]}";
            var hue = rng.NextDouble() * 360;
            var c1 = HsvColor.ToRgb(hue, 0.55, 0.85);
            var c2 = HsvColor.ToRgb((hue + 40) % 360, 0.75, 0.45);
            var a = new Album
            {
                AlbumArtist = artist, Title = title, Genre = Genres[rng.Next(Genres.Length)], Year = 1965 + rng.Next(60),
                HasCover = rng.Next(8) != 0,
                Tint = HsvColor.ToRgb(hue, 0.75, 0.62),
                Cover = new LinearGradientBrush
                {
                    StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
                    EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
                    GradientStops = { new GradientStop(c1, 0), new GradientStop(c2, 1) }
                },
            };
            int discs = rng.Next(10) == 0 ? 2 : 1;
            for (int d = 1; d <= discs; d++)
            {
                int n = 1 + rng.Next(12);
                for (int t = 1; t <= n; t++)
                {
                    var pool = he ? HeWords : Words;
                    var w = Enumerable.Range(0, 1 + rng.Next(4)).Select(_ => pool[rng.Next(pool.Length)]);
                    a.Tracks.Add(new Track(artist, artist, title, a.Year, a.Genre, d, t, string.Join(' ', w),
                        TimeSpan.FromSeconds(20 + rng.Next(400)), rng.Next(6), rng.Next(3) == 0 ? "FLAC" : "M4A"));
                }
            }
            albums.Add(a);
        }
        return albums.OrderBy(a => SortKey(a.AlbumArtist)).ThenBy(a => a.Year).ToList();
    }

    /// <summary>Group header per album (album title only, as in the owner's MusicBee), alternating track rows.</summary>
    public static List<TrackRow> FlattenByAlbum(IEnumerable<Album> albums, Track? playing)
    {
        var rows = new List<TrackRow>();
        foreach (var a in albums)
        {
            rows.Add(new TrackRow { Header = a.Title });
            int i = 0;
            rows.AddRange(a.Tracks.Select(t => new TrackRow { Track = t, Index = i++, IsPlaying = ReferenceEquals(t, playing) }));
        }
        return rows;
    }

    /// <summary>Spec UI-08: leading "The " moves to the end for sorting.</summary>
    public static string SortKey(string s) => s.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && s != "The The" ? s[4..] + "  The " : s;

    /// <summary>Flatten albums into group-header rows plus track rows (grouped by album artist / album).</summary>
    public static List<TrackRow> Flatten(IEnumerable<Album> albums)
    {
        var rows = new List<TrackRow>();
        foreach (var a in albums)
        {
            rows.Add(new TrackRow { Header = $"{a.AlbumArtist} – {a.Title}", SubHeader = $"{a.Year} • {a.Genre} • {a.Tracks.Count} tracks" });
            rows.AddRange(a.Tracks.Select(t => new TrackRow { Track = t }));
        }
        return rows;
    }
}

static class HsvColor
{
    public static Color ToRgb(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x),
            < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x)
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}

/// <summary>Shared fake state for every variant: library, playing list, a fake playback clock.</summary>
public sealed class Shell : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public List<Album> Albums { get; }
    public List<ArtistGroup> Artists { get; }
    public ObservableCollection<Track> Playing { get; }
    public Track Current => Playing[1];
    public Album CurrentAlbum { get; }
    public string NowPlayingText => $"{Current.Artist} - {Current.Title}";
    public string CurrentFormat => $"{Current.Format} 44.1 kHz, 827k, Stereo, {Current.LengthText}";
    public string StatusRight { get; }
    public string AllArtistsCount => $"{Albums.Count} albums";
    public string[] Letters { get; } = ["#", .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString())];

    double _pos = 3;
    public double Position { get => _pos; set { _pos = value; Raise(nameof(Position)); Raise(nameof(PositionText)); Raise(nameof(Progress)); } }
    public double Progress => _pos / Current.Length.TotalSeconds;
    public string PositionText => $"{(int)_pos / 60}:{(int)_pos % 60:00}/ {Current.LengthText}";
    bool _isPlaying = true;
    public bool IsPlaying { get => _isPlaying; set { _isPlaying = value; Raise(nameof(IsPlaying)); } }

    public Shell(int albumCount)
    {
        Albums = FakeLibrary.Generate(albumCount);
        Artists = Albums.GroupBy(a => a.AlbumArtist).Select(g => { var ag = new ArtistGroup { Name = g.Key }; ag.Albums.AddRange(g); return ag; }).ToList();
        CurrentAlbum = Albums.First(a => a.Tracks.Count >= 6);
        Playing = new ObservableCollection<Track>(CurrentAlbum.Tracks.Take(6));
        var tracks = Albums.SelectMany(a => a.Tracks).ToList();
        var total = TimeSpan.FromSeconds(tracks.Sum(t => t.Length.TotalSeconds));
        StatusRight = $"{tracks.Count} files, {tracks.Count * 24 / 1000.0:0.0} GB, {(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00} /   queued: 30:58";
    }
}
