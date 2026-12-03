// PROTOTYPE: throwaway. The layout model of MusicBee 3.7 (spec ui.md UI-21 "Decompilation, layout model"),
// restated for Kitara. Three levels: a global panel arrangement (regions -> ordered panels with a state),
// per tab (hide the left sidebar, node, thumbnail-browser field), per node (view: layout + overrides).
using Avalonia.Controls;

namespace KitaraProto.Layout;

/// <summary>Regions of the main window. MusicBee has 12; the compact player and the two now-playing
/// regions belong to other screens and are left out of this prototype.</summary>
public enum Region { HeaderBar, TopPanel, LeftSidebar, LeftMain, Main, RightMain, RightSidebar, BottomPanel, Floating }

/// <summary>Panel kinds, numbered as MusicBee numbers them (UI-21), so a stored list reads the same.</summary>
public enum PanelKind
{
    Menu = 1, NavigationHeaderBar = 2, CommandButtons = 3,
    Navigator = 5, ThumbnailBrowser = 6, ArtistPicture = 8, AlbumCover = 9, Lyrics = 10,
    AzBar = 11, ColumnBrowser = 12, MainContent = 13, PlayingTracks = 17, TrackInformation = 18,
    MainPlayer = 22, StatusBar = 23,
}

/// <summary>0 shown, 1 hidden (kept, can be shown again from the View menu), 2 disabled (not created).</summary>
public enum PanelState { Shown = 0, Hidden = 1, Disabled = 2 }

/// <summary>Main-panel layouts (UI-06 ContentLayout), only the three the presets use.</summary>
public enum ContentLayout { TrackDetails = 0, AlbumAndTracks = 1, AlbumCovers = 2 }

public sealed class PanelEntry(PanelKind panel, PanelState state)
{
    public PanelKind Panel { get; set; } = panel;
    public PanelState State { get; set; } = state;
}

public sealed class TabConfig
{
    public required string Title { get; init; }
    public required string Node { get; set; }
    public bool HideLeftSidebar { get; set; }
    public string ThumbField { get; set; } = "Album Artist";
}

/// <summary>Per navigator node: its view. Overrides only hide (UI-06), they never add a panel.</summary>
public sealed class NodeView
{
    public ContentLayout Layout { get; set; }
    public bool GroupByAlbum { get; set; }
    public HashSet<PanelKind> HidePanels { get; } = new();
    public HashSet<Region> HideRegions { get; } = new();
}

public sealed class LayoutConfig
{
    public required string Name { get; init; }
    public Dictionary<Region, List<PanelEntry>> Regions { get; } = Enum.GetValues<Region>().ToDictionary(r => r, _ => new List<PanelEntry>());
    public List<TabConfig> Tabs { get; } = new();
    public int ActiveTab { get; set; }
    public Dictionary<string, NodeView> Views { get; } = new();
    /// <summary>Panel-specific display option: Playing Tracks as artwork rows (factory) or a # / Title / Love list.</summary>
    public bool PlayingTracksAsList { get; set; }

    // UI state, not preference: splitter positions. Width per side region, height per panel in a region.
    // Star rows keep their actual pixel height as the weight, so ratios survive a rebuild.
    public Dictionary<Region, double> RegionWidth { get; } = new();
    public Dictionary<(Region, PanelKind), GridLength> PanelHeight { get; } = new();

    public TabConfig Tab => Tabs[ActiveTab];
    public NodeView View(string node) => Views.TryGetValue(node, out var v) ? v : Views[node] = new NodeView();

    public (Region Region, PanelEntry Entry)? Find(PanelKind p)
    {
        foreach (var (r, list) in Regions)
            foreach (var e in list) if (e.Panel == p) return (r, e);
        return null;
    }

    /// <summary>The stored form, one setting per region as MusicBee stores it: panel,state,flag joined by |.
    /// The third field's meaning is Unknown in the spec; written as 0.</summary>
    public string Serialize() => string.Join("\n", Regions.Select(kv =>
        $"LC_{kv.Key}\t{string.Join("|", kv.Value.Select(e => $"{(int)e.Panel},{(int)e.State},0"))}"));

    public static readonly string[] Nodes =
        ["Music", "Podcasts", "Audiobooks", "Radio", "Inbox", "History", "Now Playing", "Music Explorer",
         "Playlist Explorer", "Auto DJ", "Recently Added", "Releases", "Top 25 Most Played"];

    static void Set(LayoutConfig c, Region r, params (PanelKind, PanelState)[] items) =>
        c.Regions[r] = items.Select(i => new PanelEntry(i.Item1, i.Item2)).ToList();

    const PanelState S = PanelState.Shown, H = PanelState.Hidden;

    /// <summary>MusicBee 3.7 factory arrangement (UI-21 factory LC_* lists and NavigatorInitialTabs): Kitara's default.</summary>
    public static LayoutConfig Factory()
    {
        var c = new LayoutConfig { Name = "MusicBee factory" };
        Set(c, Region.HeaderBar, (PanelKind.Menu, S), (PanelKind.NavigationHeaderBar, S), (PanelKind.CommandButtons, S));
        Set(c, Region.LeftSidebar, (PanelKind.Navigator, S));
        Set(c, Region.LeftMain, (PanelKind.ThumbnailBrowser, S));
        Set(c, Region.Main, (PanelKind.AzBar, S), (PanelKind.MainContent, S));
        Set(c, Region.RightSidebar, (PanelKind.PlayingTracks, S), (PanelKind.TrackInformation, S), (PanelKind.Lyrics, H));
        Set(c, Region.BottomPanel, (PanelKind.StatusBar, S), (PanelKind.MainPlayer, S));
        // Six initial tabs, all with HideLeftPanel = 1: the navigator is configured but hidden.
        foreach (var (title, node) in new[] { ("MUSIC", "Music"), ("INBOX", "Inbox"), ("NOW PLAYING", "Now Playing"),
                                              ("PLAYLISTS", "Playlist Explorer"), ("MUSIC EXPLORER", "Music Explorer"), ("PODCASTS", "Podcasts") })
            c.Tabs.Add(new TabConfig { Title = title, Node = node, HideLeftSidebar = true });
        c.View("Music").Layout = ContentLayout.AlbumAndTracks;   // the other nodes open in Track Details
        c.RegionWidth[Region.LeftSidebar] = 180;
        c.RegionWidth[Region.LeftMain] = 256;
        c.RegionWidth[Region.RightMain] = 200;
        c.RegionWidth[Region.RightSidebar] = 248;
        c.PanelHeight[(Region.RightSidebar, PanelKind.PlayingTracks)] = new GridLength(296);
        c.PanelHeight[(Region.RightSidebar, PanelKind.TrackInformation)] = new GridLength(1, GridUnitType.Star);
        return c;
    }

    /// <summary>The owner's MusicBee (screenshots 2026-12-03): three changes to the factory arrangement plus views.</summary>
    public static LayoutConfig Owner()
    {
        var c = Factory();
        c = Clone(c, "Owner");
        // 1. navigator shown (HideLeftPanel off on the tabs)
        foreach (var t in c.Tabs) t.HideLeftSidebar = false;
        // 2. column browser added above the main content (A-Z bar not visible in the owner's screenshots: hidden, assumption)
        Set(c, Region.Main, (PanelKind.AzBar, H), (PanelKind.ColumnBrowser, S), (PanelKind.MainContent, S));
        // 3. thumbnail-browser field Artist
        c.Tabs[0].ThumbField = "Artist";
        // views: Music in Track Details grouped by album, the Releases playlist in Album Covers
        c.View("Music").Layout = ContentLayout.TrackDetails;
        c.View("Music").GroupByAlbum = true;
        c.View("Releases").Layout = ContentLayout.AlbumCovers;
        c.PlayingTracksAsList = true;
        c.RegionWidth[Region.LeftMain] = 210;
        c.RegionWidth[Region.RightSidebar] = 220;
        c.PanelHeight[(Region.RightSidebar, PanelKind.PlayingTracks)] = new GridLength(1, GridUnitType.Star);
        c.PanelHeight[(Region.RightSidebar, PanelKind.TrackInformation)] = new GridLength(330);
        c.PanelHeight[(Region.Main, PanelKind.ColumnBrowser)] = new GridLength(186);
        return c;
    }

    static LayoutConfig Clone(LayoutConfig s, string name)
    {
        var c = new LayoutConfig { Name = name, ActiveTab = s.ActiveTab, PlayingTracksAsList = s.PlayingTracksAsList };
        foreach (var (r, l) in s.Regions) c.Regions[r] = l.Select(e => new PanelEntry(e.Panel, e.State)).ToList();
        foreach (var t in s.Tabs) c.Tabs.Add(new TabConfig { Title = t.Title, Node = t.Node, HideLeftSidebar = t.HideLeftSidebar, ThumbField = t.ThumbField });
        foreach (var (n, v) in s.Views)
        {
            var nv = c.View(n); nv.Layout = v.Layout; nv.GroupByAlbum = v.GroupByAlbum;
            nv.HidePanels.UnionWith(v.HidePanels); nv.HideRegions.UnionWith(v.HideRegions);
        }
        foreach (var (k, w) in s.RegionWidth) c.RegionWidth[k] = w;
        foreach (var (k, h) in s.PanelHeight) c.PanelHeight[k] = h;
        return c;
    }

    public static LayoutConfig Preset(string name) => name == "Owner" ? Owner() : Factory();
}
