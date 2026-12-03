// PROTOTYPE: throwaway. The panel factory over the existing parts. Every panel reads its selection from
// LibraryState when it is attached, so the shell may move, hide, float or recreate it freely.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;

namespace KitaraProto.Layout;

public sealed class PanelFactory(LayoutSession session)
{
    readonly Dictionary<PanelKind, PanelView> _cache = new();
    public int Created { get; private set; }
    public bool RecreateOnRebuild { get; set; }

    public PanelView Get(PanelKind k)
    {
        if (_cache.TryGetValue(k, out var p)) return p;
        Created++;
        return _cache[k] = k switch
        {
            PanelKind.Navigator => new NavigatorPanel(session),
            PanelKind.ThumbnailBrowser => new ThumbnailPanel(session),
            PanelKind.ColumnBrowser => new ColumnBrowserPanel(session),
            PanelKind.MainContent => new MainContentPanel(session),
            PanelKind.AzBar => new AzBarPanel(session),
            PanelKind.PlayingTracks => new PlayingTracksPanel(session),
            PanelKind.TrackInformation => new TrackInfoPanel(session),
            PanelKind.StatusBar => new BarPanel(session, k, PlayerBar.StatusOnly()),
            PanelKind.MainPlayer => new BarPanel(session, k, PlayerBar.PlayerOnly()),
            _ => new SimplePanel(session, k),
        };
    }

    /// <summary>Disabled panels are not kept at all; hidden ones stay cached, ready to show again.</summary>
    public void Drop(PanelKind k) { if (_cache.Remove(k, out var p)) Detach(p); }
    public void DropAll() { foreach (var p in _cache.Values) Detach(p); _cache.Clear(); }
    public IEnumerable<PanelView> Cached => _cache.Values;

    public static void Detach(Control c)
    {
        switch (c.Parent)
        {
            case Panel p: p.Children.Remove(c); break;
            case ContentControl cc: cc.Content = null; break;
            case Decorator d: d.Child = null; break;
        }
    }
}

public static class PanelNames
{
    public static string Of(PanelKind k) => k switch
    {
        PanelKind.NavigationHeaderBar => "Navigation header bar",
        PanelKind.CommandButtons => "Command buttons",
        PanelKind.ThumbnailBrowser => "Thumbnail browser",
        PanelKind.ArtistPicture => "Artist picture",
        PanelKind.AlbumCover => "Album cover",
        PanelKind.AzBar => "A-Z jump bar",
        PanelKind.ColumnBrowser => "Column browser",
        PanelKind.MainContent => "Main content",
        PanelKind.PlayingTracks => "Playing tracks",
        PanelKind.TrackInformation => "Track information",
        PanelKind.MainPlayer => "Main player",
        PanelKind.StatusBar => "Status bar",
        _ => k.ToString(),
    };
    public static string Of(Region r) => r switch
    {
        Region.HeaderBar => "Header bar", Region.TopPanel => "Top panel", Region.LeftSidebar => "Left sidebar",
        Region.LeftMain => "Left main panel", Region.Main => "Main panel", Region.RightMain => "Right main panel",
        Region.RightSidebar => "Right sidebar", Region.BottomPanel => "Bottom panel", _ => "Floating",
    };
}

/// <summary>Base panel: optional 20 px header with the panel commands on right-click (hide, move, float).</summary>
public abstract class PanelView : DockPanel
{
    protected readonly LayoutSession Session;
    protected LibraryState S => Session.State;
    public PanelKind Kind { get; }
    protected TextBlock? HeaderText;
    protected DockPanel? HeaderBar;
    public Border? Header { get; private set; }

    protected PanelView(LayoutSession session, PanelKind kind, string? header)
    {
        Session = session; Kind = kind;
        this[!BackgroundProperty] = new DynamicResourceExtension("K.PanelBg");
        if (header == null) return;
        HeaderText = new TextBlock { Classes = { "panelheader" }, Text = header };
        HeaderBar = new DockPanel { Children = { HeaderText } };
        var border = Header = new Border { Height = 20, Child = HeaderBar, [!Border.BackgroundProperty] = new DynamicResourceExtension("K.PanelHeaderBg") };
        border.ContextRequested += (_, e) => { PanelMenu().Open(border); e.Handled = true; };
        SetDock(border, Dock.Top);
        Children.Add(border);
    }

    ContextMenu PanelMenu()
    {
        var move = new MenuItem { Header = "Dock to" };
        foreach (var r in new[] { Region.LeftSidebar, Region.LeftMain, Region.Main, Region.RightMain, Region.RightSidebar, Region.TopPanel, Region.BottomPanel, Region.Floating })
        {
            var region = r;
            var mi = new MenuItem { Header = PanelNames.Of(r) };
            mi.Click += (_, _) => Session.Move(Kind, region);
            move.Items.Add(mi);
        }
        var hide = new MenuItem { Header = "Hide panel" };
        hide.Click += (_, _) => Session.SetState(Kind, PanelState.Hidden);
        var arrange = new MenuItem { Header = "Arrange panels..." };
        arrange.Click += (_, _) => Session.OpenArrange();
        return new ContextMenu { Items = { hide, move, new Separator(), arrange } };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        S.Changed += OnChanged;
        Restore();
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        S.Changed -= OnChanged;
    }

    /// <summary>Re-read the shared state (called on attach: first show, move, float, rebuild).</summary>
    protected virtual void Restore() { }
    protected virtual void OnChanged(string what) { }

    protected static TextBlock Line(string text, double size = 13, bool bold = false) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.PanelFg"),
    };
}

public sealed class NavigatorPanel : PanelView
{
    readonly TreeView _tree = new() { Background = Brushes.Transparent };
    bool _syncing;

    public NavigatorPanel(LayoutSession s) : base(s, PanelKind.Navigator, "Library - Kitara Demo")
    {
        TreeViewItem Item(string icon, string text) => new()
        {
            Tag = text,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new PathIcon { Classes = { "nav" }, Data = Icon(icon) }, new TextBlock { Classes = { "nav" }, Text = text } },
            },
        };
        TreeViewItem Group(string text, params TreeViewItem[] kids)
        {
            var g = new TreeViewItem { IsExpanded = true, Header = new TextBlock { Classes = { "nav" }, Text = text } };
            foreach (var k in kids) g.Items.Add(k);
            return g;
        }
        foreach (var i in new[] { Item("I.Note", "Music"), Item("I.Headphones", "Podcasts"), Item("I.List", "Audiobooks"), Item("I.Speaker", "Radio"),
                                  Item("I.Folder", "Inbox"), Item("I.Back", "History"), Item("I.Eq", "Now Playing"), Item("I.Search", "Music Explorer"),
                                  Group("Playlists", Item("I.Layout", "Playlist Explorer"), Item("I.Headphones", "Auto DJ"), Item("I.List", "Recently Added"),
                                        Item("I.List", "Releases"), Item("I.List", "Top 25 Most Played")),
                                  Group("Services", Item("I.Layout", "Upcoming Releases")),
                                  new TreeViewItem { Header = new TextBlock { Classes = { "nav" }, Text = "Computer" }, Items = { new TreeViewItem { Header = "C:\\" } } } })
            _tree.Items.Add(i);
        _tree.SelectionChanged += (_, _) =>
        {
            if (_syncing || (_tree.SelectedItem as TreeViewItem)?.Tag is not string node) return;
            Dispatcher.UIThread.Post(() => Session.Navigate(node));   // rebuilding inside the handler would detach the tree mid-event
        };
        Children.Add(_tree);
    }

    static Geometry? Icon(string key) => Application.Current!.TryGetResource(key, null, out var v) ? v as Geometry : null;

    protected override void Restore() => Dispatcher.UIThread.Post(Sync, DispatcherPriority.Loaded);   // TreeView selection only sticks after load
    protected override void OnChanged(string what) { if (what == "node") Sync(); }

    void Sync()
    {
        _syncing = true;
        foreach (var t in All(_tree.Items)) t.IsSelected = (t.Tag as string) == Session.Config.Tab.Node;
        _syncing = false;
    }
    static IEnumerable<TreeViewItem> All(ItemCollection items)
    {
        foreach (var o in items) if (o is TreeViewItem t) { yield return t; foreach (var c in All(t.Items)) yield return c; }
    }
}

public sealed class ThumbnailPanel : PanelView
{
    sealed record Item(string? Key, string Name, string Count, IBrush Thumb);
    readonly ListBox _list = new() { Classes = { "plain" } };
    bool _filling;

    public ThumbnailPanel(LayoutSession s) : base(s, PanelKind.ThumbnailBrowser, "Album Artist")
    {
        _list.ItemTemplate = new FuncDataTemplate<Item>((it, _) => new Grid
        {
            ColumnDefinitions = new("60,*"), Height = 57, Margin = new Thickness(4, 0, 0, 0),
            Children =
            {
                new Border { Width = 52, Height = 52, Background = it?.Thumb },
                new StackPanel { [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = it?.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                                 new TextBlock { Text = it?.Count, Classes = { "sub" } } } },
            },
        });
        _list.SelectionChanged += (_, _) =>
        {
            if (_filling || _list.SelectedItem is not Item it) return;
            S.ThumbSel = it.Key; Array.Clear(S.Browse); S.Raise("thumb");
        };
        Children.Add(_list);
    }

    protected override void Restore() => Fill();
    protected override void OnChanged(string what) { if (what is "field" or "data") Fill(); }

    void Fill()
    {
        _filling = true;
        HeaderText!.Text = S.ThumbField;
        int total = S.All.Sum(a => a.Tracks.Count);
        var items = new List<Item> { new(null, S.ThumbField == "Artist" ? "All Artists" : "All Album Artists", $"{total} tracks", new SolidColorBrush(Color.Parse("#80B4B4B4"))) };
        items.AddRange(S.All.GroupBy(S.ThumbKey).OrderBy(g => FakeLibrary.SortKey(g.Key))
            .Select(g => { int n = g.Sum(a => a.Tracks.Count); return new Item(g.Key, g.Key, n == 1 ? "1 track" : $"{n} tracks", g.First().Cover); }));
        _list.ItemsSource = items;
        _list.SelectedItem = items.FirstOrDefault(i => i.Key == S.ThumbSel) ?? items[0];
        _filling = false;
    }
}

public sealed class ColumnBrowserPanel : PanelView
{
    readonly ListBox[] _cols = new ListBox[3];
    bool _filling;

    public ColumnBrowserPanel(LayoutSession s) : base(s, PanelKind.ColumnBrowser, null)
    {
        var grid = new Grid { ColumnDefinitions = new("*,1,*,1,*"), [!BackgroundProperty] = new DynamicResourceExtension("K.ColBrowserBg") };
        for (int i = 0; i < 3; i++)
        {
            var lb = new ListBox { Classes = { "plain" } };
            lb.ItemTemplate = new FuncDataTemplate<string>((v, _) => new TextBlock { Text = v, FontSize = 13, Margin = new Thickness(6, 0), Height = 26, Padding = new Thickness(0, 5, 0, 0) });
            var hdr = new Border
            {
                Height = 26, [!Border.BackgroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderBg"),
                Child = new TextBlock { Text = LibraryState.BrowseFields[i] + (i == 0 ? "  ▾" : ""), FontSize = 13, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderFg") },
            };
            var dp = new DockPanel { [Grid.ColumnProperty] = i * 2 };
            SetDock(hdr, Dock.Top);
            dp.Children.Add(hdr); dp.Children.Add(lb);
            grid.Children.Add(dp);
            if (i < 2) grid.Children.Add(new Border { [Grid.ColumnProperty] = i * 2 + 1, [!Border.BackgroundProperty] = new DynamicResourceExtension("K.GridLine") });
            int col = i;
            lb.SelectionChanged += (_, _) =>
            {
                if (_filling) return;
                S.Browse[col] = lb.SelectedIndex > 0 ? lb.SelectedItem as string : null;
                for (int j = col + 1; j < 3; j++) S.Browse[j] = null;
                S.Raise("browse" + col);
            };
            _cols[i] = lb;
        }
        Children.Add(grid);
    }

    protected override void Restore() => FillFrom(0);
    protected override void OnChanged(string what)
    {
        if (what is "thumb" or "field" or "data") FillFrom(0);
        else if (what.StartsWith("browse")) FillFrom(what[^1] - '0' + 1);
    }

    void FillFrom(int start)
    {
        _filling = true;
        for (int i = start; i < 3; i++)
        {
            var values = S.BrowseValues(i);
            _cols[i].ItemsSource = new[] { $"All  ({values.Count} items)" }.Concat(values).ToList();
            int at = S.Browse[i] is string v ? values.IndexOf(v) : -1;
            if (at < 0) S.Browse[i] = null;
            _cols[i].SelectedIndex = at + 1;
        }
        _filling = false;
    }
}

public sealed class MainContentPanel : PanelView
{
    readonly ContentControl _host = new();
    readonly AzBar _az = new() { Margin = new Thickness(8, 0, 0, 0) };
    GroupedTrackList? _tracks;
    AlbumAndTracks? _albumAndTracks;
    AlbumsView? _covers;
    ContentLayout _layout = (ContentLayout)(-1);
    bool _group;

    public MainContentPanel(LayoutSession s) : base(s, PanelKind.MainContent, "Tracks")
    {
        this[!BackgroundProperty] = new DynamicResourceExtension("K.ContentBg");
        SetDock(HeaderText!, Dock.Left);
        HeaderBar!.Children.Add(_az);   // last child fills the rest of the header
        Children.Add(_host);
    }

    /// <summary>Put the header back inside the panel (before a build; Configure hoists it again for column regions).</summary>
    public void RestoreHeader()
    {
        if (Header!.Parent == this) return;
        if (Header.Parent is Panel hp) hp.Children.Remove(Header);
        Children.Insert(0, Header);
    }

    /// <summary>Called by the shell on every build: the node's view, and whether an A-Z bar directly above
    /// this panel is folded into its header (as in the factory screenshot) rather than drawn as its own strip.</summary>
    public void Configure(NodeView view, bool azInHeader)
    {
        // The shell hoists this header to the top of the region (above a column browser), as in MusicBee.
        if (Header!.Parent is Panel hp) hp.Children.Remove(Header);
        _az.IsVisible = azInHeader;
        HeaderText!.Width = azInHeader ? 160 : double.NaN;
        if (view.Layout == _layout && view.GroupByAlbum == _group) return;
        _layout = view.Layout; _group = view.GroupByAlbum;
        _host.Content = _layout switch
        {
            ContentLayout.AlbumAndTracks => _albumAndTracks ??= new AlbumAndTracks(),
            ContentLayout.AlbumCovers => _covers ??= new AlbumsView(),
            _ => _tracks ??= MakeTracks(),
        };
        HeaderText.Text = _layout switch { ContentLayout.AlbumAndTracks => "Album and Tracks", ContentLayout.AlbumCovers => "Albums", _ => "Tracks" };
    }

    static GroupedTrackList MakeTracks()
    {
        var t = new GroupedTrackList();
        var c = t.Columns.Columns;
        c.Add(new TrackColumn { Header = "Album Artist", Get = t => t.AlbumArtist, Width = 110 });
        c.Add(new TrackColumn { Header = "Artists", Get = t => t.Artist, Width = 110 });
        c.Add(new TrackColumn { Header = "Disc", Get = t => t.Disc.ToString(), Width = 40 });
        c.Add(new TrackColumn { Header = "Track#", Get = t => t.No.ToString(), Width = 52 });
        c.Add(new TrackColumn { Header = "Title", Get = t => t.Title, Width = 150 });
        c.Add(new TrackColumn { Header = "Love", Get = t => t.Love, Width = 40 });
        c.Add(new TrackColumn { Header = "Album", Get = t => t.Album, Width = 130 });
        c.Add(new TrackColumn { Header = "Year", Get = t => t.Date, Width = 80 });
        c.Add(new TrackColumn { Header = "Rating", Get = t => t.StarsOnly, Width = 70 });
        c.Add(new TrackColumn { Header = "Genre", Get = t => t.Genre, Width = 60 });
        c.Add(new TrackColumn { Header = "Time", Get = t => t.LengthText, Width = 46, Right = true });
        return t;
    }

    protected override void Restore() => Refresh();
    protected override void OnChanged(string what) { if (what != "field") Refresh(); }

    void Refresh()
    {
        var albums = S.Filtered();
        switch (_host.Content)
        {
            case GroupedTrackList t:
                t.List.ItemsSource = _group ? FakeLibrary.FlattenByAlbum(albums, S.Shell.Current) : FakeLibrary.Flatten(albums);
                break;
            case AlbumAndTracks at: at.SetAlbums(albums); break;
            case AlbumsView av: av.SetAlbums(albums); break;
        }
    }
}

public sealed class AzBarPanel : PanelView
{
    public AzBarPanel(LayoutSession s) : base(s, PanelKind.AzBar, null)
    {
        Height = 20;
        this[!BackgroundProperty] = new DynamicResourceExtension("K.PanelHeaderBg");
        Children.Add(new AzBar { Margin = new Thickness(8, 0, 0, 0) });
    }
}

public sealed class PlayingTracksPanel : PanelView
{
    sealed record Row(string Marker, string No, Track T);
    readonly ListBox _list = new() { Classes = { "plain" } };
    readonly Grid _listHeader = new() { ColumnDefinitions = new("40,*,46"), Height = 26 };
    readonly Border _find;
    bool? _asList;

    public PlayingTracksPanel(LayoutSession s) : base(s, PanelKind.PlayingTracks, "Playing Tracks")
    {
        _find = new Border
        {
            Height = 20, Margin = new Thickness(4, 3), [!Border.BackgroundProperty] = new DynamicResourceExtension("K.ContentBg"),
            Child = new TextBlock { Text = "Find", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ContentFg2") },
        };
        TextBlock H(string t, int col, double left) => new() { Text = t, FontSize = 13, Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = col, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ListHeaderFg") };
        _listHeader.Children.Add(H("#", 0, 22)); _listHeader.Children.Add(H("Title", 1, 6)); _listHeader.Children.Add(H("Love", 2, 0));
        SetDock(_find, Dock.Top); SetDock(_listHeader, Dock.Top);
        Children.Add(_find); Children.Add(_listHeader); Children.Add(_list);
    }

    protected override void Restore()
    {
        bool asList = Session.Config.PlayingTracksAsList;
        _find.IsVisible = _listHeader.IsVisible = asList;
        HeaderText!.Text = asList ? "Playing Tracks" : "Playing Tracks  [DJ]";
        if (_asList == asList) return;
        _asList = asList;
        var cover = S.Shell.CurrentAlbum.Cover;
        _list.ItemTemplate = asList
            ? new FuncDataTemplate<Row>((r, _) => new Grid
            {
                ColumnDefinitions = new("18,22,*,46"), Height = 26,
                Children = { new TextBlock { Text = r?.Marker, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) },
                             new TextBlock { [Grid.ColumnProperty] = 1, Text = r?.No, FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                             new TextBlock { [Grid.ColumnProperty] = 2, Text = r?.T.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = TextTrimming.CharacterEllipsis } },
            })
            : new FuncDataTemplate<Row>((r, _) => ArtworkRow(r, cover));
        var tracks = asList ? S.All.SelectMany(a => a.Tracks).Take(40).ToList() : S.Shell.Playing.ToList();
        _list.ItemsSource = tracks.Select((t, i) => new Row(ReferenceEquals(t, S.Shell.Current) ? "◁" : "", $"{i + 1}.", t)).ToList();
        // MusicBee marks the playing track with a speaker glyph and an indent; it is not selected.
    }

    /// <summary>Artwork row (factory style). The playing row gets the speaker glyph before the title and both
    /// lines indented by its width, as in MusicBee (captured 2026-12-03).</summary>
    static Control ArtworkRow(Row? r, IBrush cover)
    {
        bool playing = r?.Marker is { Length: > 0 };
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = r?.T.Title, TextTrimming = TextTrimming.CharacterEllipsis },
                         new TextBlock { Text = r?.T.Artist, Classes = { "sub" }, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis } } };
        var text = new Grid { ColumnDefinitions = new("Auto,*"), Margin = new Thickness(4, 0), [Grid.ColumnProperty] = 1 };
        if (playing)
            text.Children.Add(new PathIcon { Width = 12, Height = 12, Margin = new Thickness(0, 0, 4, 14), VerticalAlignment = VerticalAlignment.Center,
                Data = Application.Current!.TryGetResource("I.Speaker", null, out var g) ? g as Geometry : null });
        Grid.SetColumn(lines, 1);
        text.Children.Add(lines);
        return new Grid
        {
            ColumnDefinitions = new("48,*,Auto"), Height = 46, Margin = new Thickness(4, 0, 8, 0),
            Children = { new Border { Width = 42, Height = 42, Background = cover }, text,
                         new TextBlock { [Grid.ColumnProperty] = 2, Text = r?.T.LengthText, Margin = new Thickness(0, 6, 0, 0) } },
        };
    }
}

public sealed class TrackInfoPanel : PanelView
{
    public TrackInfoPanel(LayoutSession s) : base(s, PanelKind.TrackInformation, "Track Information")
    {
        var sh = s.State.Shell;
        var info = new StackPanel { Margin = new Thickness(6, 8, 6, 0), Spacing = 4 };
        info.Children.Add(Line(sh.Current.Title, bold: true));
        info.Children.Add(Line(sh.Current.Artist));
        info.Children.Add(Line(sh.Current.Album));
        info.Children.Add(Line(sh.Current.Date));
        info.Children.Add(Line(sh.CurrentFormat, 11));
        SetDock(info, Dock.Top);
        Children.Add(info);
        Children.Add(new Viewbox { Margin = new Thickness(4, 14, 4, 8), VerticalAlignment = VerticalAlignment.Top, Stretch = Stretch.Uniform, Child = new Border { Width = 240, Height = 240, Background = sh.CurrentAlbum.Cover } });
    }
}

/// <summary>Status bar and main player: no header.</summary>
public sealed class BarPanel : PanelView
{
    public BarPanel(LayoutSession s, PanelKind k, Control bar) : base(s, k, null) => Children.Add(bar);
}

/// <summary>Lyrics, artist picture, album cover and anything else: a header and a placeholder.</summary>
public sealed class SimplePanel : PanelView
{
    public SimplePanel(LayoutSession s, PanelKind k) : base(s, k, PanelNames.Of(k))
    {
        Control body = k switch
        {
            PanelKind.AlbumCover => new Viewbox { Margin = new Thickness(4), Child = new Border { Width = 200, Height = 200, Background = s.State.Shell.CurrentAlbum.Cover } },
            PanelKind.ArtistPicture => new Viewbox { Margin = new Thickness(4), Child = new Border { Width = 200, Height = 200, Background = s.State.All[3].Cover } },
            PanelKind.Lyrics => new TextBlock { Text = "No lyrics found", Margin = new Thickness(8), FontSize = 13, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.PanelFg2") },
            _ => new TextBlock { Text = PanelNames.Of(k) + " (placeholder)", Margin = new Thickness(8), FontSize = 13 },
        };
        Children.Add(body);
    }
}
