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
        // Album-level fields order the groups too (sort by Year moves whole albums); track-level fields sort inside each group.
        if (groupOrd is not null && sortRank is not null && GroupLevelFields.Contains(SortField!.Id)) groupOrd = ReorderGroups(ids, groupOrd, sortRank, sortMax);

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

    // V2: the natural order depends only on its five fields, so an edit elsewhere keeps it. It sorts one 64-bit key
    // per track (ranks packed, id as tie-break) instead of comparing five arrays per pair.
    (int, int, int, int, int, int) _natVer = (-1, 0, 0, 0, 0, 0); int[]? _nat;
    int[] NaturalPositions()
    {
        var aa = Lib.Rank(Fields.Get("AlbumArtist")); var yr = Lib.Rank(Fields.Get("Year")); var al = Lib.Rank(Fields.Get("Album"));
        var dc = Lib.Rank(Fields.Get("Disc")); var no = Lib.Rank(Fields.Get("TrackNo"));
        var ver = (Lib.Version, Lib.FieldVersion("AlbumArtist"), Lib.FieldVersion("Year"), Lib.FieldVersion("Album"), Lib.FieldVersion("Disc"), Lib.FieldVersion("TrackNo"));
        if (_nat is not null && _natVer == ver && _nat.Length == Lib.Tracks.Count) return _nat;
        int n = Lib.Tracks.Count;
        int bAa = Bits(aa.Max()), bYr = Bits(yr.Max()), bAl = Bits(al.Max()), bDc = Bits(dc.Max()), bNo = Bits(no.Max()), bId = Bits(n);
        var order = Enumerable.Range(0, n).ToArray();
        if (bAa + bYr + bAl + bDc + bNo + bId <= 63)
        {
            var keys = new long[n];
            for (int i = 0; i < n; i++)
                keys[i] = ((((((long)aa[i] << bYr | (uint)yr[i]) << bAl | (uint)al[i]) << bDc | (uint)dc[i]) << bNo | (uint)no[i]) << bId) | (uint)i;
            Array.Sort(keys, order);
        }
        else Array.Sort(order, (a, b) =>
        {
            int c = aa[a].CompareTo(aa[b]); if (c != 0) return c;
            c = yr[a].CompareTo(yr[b]); if (c != 0) return c;
            c = al[a].CompareTo(al[b]); if (c != 0) return c;
            c = dc[a].CompareTo(dc[b]); if (c != 0) return c;
            c = no[a].CompareTo(no[b]); if (c != 0) return c;
            return a.CompareTo(b);
        });
        _nat = new int[n];
        for (int i = 0; i < n; i++) _nat[order[i]] = i;
        _natVer = ver;
        return _nat;
    }

    /// <summary>Dense group ordinal per track id, ordered by the group key's sort order.</summary>
    static readonly HashSet<string> GroupLevelFields = ["Album", "AlbumArtist", "Artist", "Year", "Genre", "Added"];

    /// <summary>New group ordinals: groups ordered by their best value of the sort field (lowest ascending, highest descending), ties in natural group order.</summary>
    int[] ReorderGroups(int[] ids, int[] groupOrd, int[] sortRank, int sortMax)
    {
        int g = 0; foreach (var id in ids) g = Math.Max(g, groupOrd[id] + 1);
        var best = new int[g]; Array.Fill(best, int.MaxValue);
        foreach (var id in ids) { int r = SortDescending ? sortMax - sortRank[id] : sortRank[id]; if (r < best[groupOrd[id]]) best[groupOrd[id]] = r; }
        var order = Enumerable.Range(0, g).ToArray();
        Array.Sort(order, (x, y) => best[x] != best[y] ? best[x].CompareTo(best[y]) : x.CompareTo(y));
        var newOrd = new int[g]; for (int i = 0; i < g; i++) newOrd[order[i]] = i;
        var result = new int[groupOrd.Length];
        foreach (var id in ids) result[id] = newOrd[groupOrd[id]];
        return result;
    }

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
