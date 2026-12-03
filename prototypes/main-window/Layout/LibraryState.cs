// PROTOTYPE: throwaway. Selection state that lives outside the panels, so panels can be rebuilt,
// moved or recreated without losing what the user picked.
namespace KitaraProto.Layout;

public sealed class LibraryState(Shell shell)
{
    public Shell Shell { get; } = shell;
    public List<Album> All { get; set; } = shell.Albums;
    public string ThumbField { get; set; } = "Album Artist";
    public string? ThumbSel { get; set; }
    public string?[] Browse { get; } = new string?[3];
    public static readonly string[] BrowseFields = ["Genre", "Artist", "Year (yyyy)"];

    /// <summary>Raised with what changed: "thumb", "browse0".."browse2", "field", "node".</summary>
    public event Action<string>? Changed;
    public void Raise(string what) => Changed?.Invoke(what);

    public string ThumbKey(Album a) => ThumbField == "Artist" ? a.Tracks[0].Artist : a.AlbumArtist;

    static string BrowseKey(Album a, int i) => i switch { 0 => a.Genre, 1 => a.AlbumArtist, _ => a.Year.ToString() };

    /// <summary>Set by the shell on each build: a column browser that is not on screen does not filter.</summary>
    public bool BrowserActive { get; set; } = true;

    public IEnumerable<Album> Filtered(int browseUpTo = 3)
    {
        IEnumerable<Album> q = All;
        if (ThumbSel != null) q = q.Where(a => ThumbKey(a) == ThumbSel);
        if (!BrowserActive) return q;
        for (int i = 0; i < browseUpTo; i++)
            if (Browse[i] is string v) { int f = i; q = q.Where(a => BrowseKey(a, f) == v); }
        return q;
    }

    public List<string> BrowseValues(int i) =>
        Filtered(i).Select(a => BrowseKey(a, i)).Distinct().OrderBy(FakeLibrary.SortKey).ToList();
}
