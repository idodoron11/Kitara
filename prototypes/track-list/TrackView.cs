// PROTOTYPE: what the track list shows: a source (whole library or a playlist), grouping, one sort field.
// Output is a flat row array: track id (>= 0) or group header (~groupIndex, < 0).
using System.Diagnostics;

namespace KitaraProto;

public enum GroupBy { None, Album, Artist }

public sealed class GroupHeader
{
    public required string Text { get; init; }
    public int FirstRow, Count;
}

public sealed class TrackView
{
    public Library Lib { get; }
    public List<int> Source { get; }               // track ids in natural (library) or playlist order
    public bool IsPlaylist { get; }
    public GroupBy Group { get; set; }
    public Field? SortField { get; set; }          // null = natural / playlist order
    public bool SortDescending { get; set; }

    public int[] Rows { get; private set; } = [];
    public List<GroupHeader> Groups { get; } = new();
    public double LastBuildMs { get; private set; }

    public TrackView(Library lib, List<int> source, bool isPlaylist) { Lib = lib; Source = source; IsPlaylist = isPlaylist; }

    public Track? TrackAt(int row) => row >= 0 && row < Rows.Length && Rows[row] >= 0 ? Lib.Tracks[Rows[row]] : null;
    public GroupHeader? HeaderAt(int row) => row >= 0 && row < Rows.Length && Rows[row] < 0 ? Groups[~Rows[row]] : null;

    public void Build()
    {
        var sw = Stopwatch.StartNew();
        int n = Source.Count;
        var ids = Source.ToArray();

        // Natural position: playlist order, or the library's Album Artist / Year / Album / Disc / Track order.
        var natural = new int[Lib.Tracks.Count];
        if (IsPlaylist) for (int i = 0; i < n; i++) natural[ids[i]] = i;
        else natural = NaturalPositions();

        int[]? groupOrd = Group == GroupBy.None ? null : GroupOrdinals(ids, out _);
        int[]? sortRank = SortField is null ? null : Lib.Rank(SortField);
        int sortMax = sortRank is null ? 0 : sortRank.Max();

        // One 64-bit key per track: [group ordinal][sort rank][natural position]; natural position makes it stable.
        int bitsN = Bits(Lib.Tracks.Count);
        var keys = new long[n];
        for (int i = 0; i < n; i++)
        {
            int id = ids[i];
            long k = groupOrd is null ? 0 : groupOrd[id];
            if (sortRank is not null) k = (k << Bits(sortMax)) | (long)(SortDescending ? sortMax - sortRank[id] : sortRank[id]);
            k = (k << bitsN) | (long)natural[id];
            keys[i] = k;
        }
        Array.Sort(keys, ids);

        Groups.Clear();
        if (groupOrd is null) Rows = ids;
        else
        {
            var rows = new List<int>(n + n / 8);
            int prev = -1;
            foreach (var id in ids)
            {
                if (groupOrd[id] != prev)
                {
                    prev = groupOrd[id];
                    var t = Lib.Tracks[id];
                    Groups.Add(new GroupHeader { Text = Group == GroupBy.Album ? $"{t.AlbumArtist} – {t.Album}" : t.Artist, FirstRow = rows.Count });
                    rows.Add(~(Groups.Count - 1));
                }
                Groups[^1].Count++;
                rows.Add(id);
            }
            Rows = rows.ToArray();
        }
        LastBuildMs = sw.Elapsed.TotalMilliseconds;
    }

    static int Bits(int max) { int b = 1; while ((1L << b) <= max) b++; return b; }

    int _natVer = -1; int[]? _nat;
    int[] NaturalPositions()
    {
        if (_nat is not null && _natVer == Lib.Version) return _nat;
        var aa = Lib.Rank(Fields.Get("AlbumArtist")); var yr = Lib.Rank(Fields.Get("Year")); var al = Lib.Rank(Fields.Get("Album"));
        var dc = Lib.Rank(Fields.Get("Disc")); var no = Lib.Rank(Fields.Get("TrackNo"));
        var order = Enumerable.Range(0, Lib.Tracks.Count).ToArray();
        Array.Sort(order, (a, b) =>
        {
            int c = aa[a].CompareTo(aa[b]); if (c != 0) return c;
            c = yr[a].CompareTo(yr[b]); if (c != 0) return c;
            c = al[a].CompareTo(al[b]); if (c != 0) return c;
            c = dc[a].CompareTo(dc[b]); if (c != 0) return c;
            c = no[a].CompareTo(no[b]); if (c != 0) return c;
            return a.CompareTo(b);
        });
        _nat = new int[order.Length];
        for (int i = 0; i < order.Length; i++) _nat[order[i]] = i;
        _natVer = Lib.Version;
        return _nat;
    }

    /// <summary>Dense group ordinal per track id, ordered by the group key's sort order.</summary>
    int[] GroupOrdinals(int[] ids, out int count)
    {
        var a = Lib.Rank(Fields.Get(Group == GroupBy.Album ? "AlbumArtist" : "Artist"));
        var b = Group == GroupBy.Album ? Lib.Rank(Fields.Get("Album")) : null;
        var keys = new HashSet<long>();
        foreach (var id in ids) keys.Add(((long)a[id] << 32) | (uint)(b?[id] ?? 0));
        var sorted = keys.ToArray(); Array.Sort(sorted);
        var map = new Dictionary<long, int>(sorted.Length);
        for (int i = 0; i < sorted.Length; i++) map[sorted[i]] = i;
        var ord = new int[Lib.Tracks.Count];
        foreach (var id in ids) ord[id] = map[((long)a[id] << 32) | (uint)(b?[id] ?? 0)];
        count = sorted.Length;
        return ord;
    }
}
