using System.Diagnostics;
using Avalonia.LogicalTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace KitaraProto;

public partial class VariantD : UserControl
{
    sealed record ArtistItem(string Name, string Count, Avalonia.Media.IBrush Thumb);
    sealed record PlayingItem(string Marker, string No, string Title);

    readonly ListBox[] _cols = new ListBox[3];
    static readonly string[] Fields = ["Genre", "Artist", "Year (yyyy)"];
    List<Album> _all = new();
    Shell? _shell;
    bool _filling;
    string _view = "tracks";

    public VariantD()
    {
        InitializeComponent();
        var c = Tracks.Columns.Columns;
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
        c.Add(new TrackColumn { Header = "Bitrate", Get = t => t.Bitrate, Width = 56 });

        DataContextChanged += (_, _) =>
        {
            if (DataContext is not Shell s) return;
            _shell = s; _all = s.Albums;
            var tracks = s.Albums.SelectMany(a => a.Tracks).ToList();
            PlayingList.ItemsSource = tracks.Take(40).Select((t, i) => new PlayingItem(ReferenceEquals(t, s.Current) ? "◁" : "", $"{i + 1}.", t.Title)).ToList();
            BuildArtists(); BuildBrowser(); Refresh();
        };
        Loaded += (_, _) =>
        {
            if (Program.Opts.View != "albums") return;
            foreach (var t in Nav.GetLogicalDescendants().OfType<TreeViewItem>()) t.IsSelected = (t.Tag as string) == "albums";
        };
        Nav.SelectionChanged += (_, _) =>
        {
            if ((Nav.SelectedItem as TreeViewItem)?.Tag is string tag) SetView(tag);
        };
        ArtistList.SelectionChanged += (_, _) => { if (!_filling) { FillFrom(0); Refresh(); } };
        BigBtn.Click += (_, _) =>
        {
            var sw = Stopwatch.StartNew();
            _all = FakeLibrary.Generate(14000, seed: 11);   // ~90k tracks + 14k group rows
            BuildArtists(); FillFrom(0); Refresh();
            ListTitle.Text = $"Tracks  ({_all.Sum(a => a.Tracks.Count):N0} tracks generated, grouped and bound in {sw.ElapsedMilliseconds} ms)";
        };
    }

    void SetView(string tag)
    {
        _view = tag; Albums.IsVisible = tag == "albums"; Tracks.IsVisible = tag == "tracks";
        ListTitle.Text = tag == "albums" ? "Albums" : "Tracks";
        Refresh();
    }

    void BuildArtists()
    {
        _filling = true;
        var items = new List<ArtistItem> { new("All Artists", $"{_all.Sum(a => a.Tracks.Count)} tracks", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#80B4B4B4"))) };
        items.AddRange(_all.GroupBy(a => a.AlbumArtist).OrderBy(g => FakeLibrary.SortKey(g.Key))
            .Select(g => { int n = g.Sum(a => a.Tracks.Count); return new ArtistItem(g.Key, n == 1 ? "1 track" : $"{n} tracks", g.First().Cover); }));
        ArtistList.ItemsSource = items;
        ArtistList.SelectedIndex = 0;
        _filling = false;
    }

    void BuildBrowser()
    {
        Browser.Children.Clear();
        for (int i = 0; i < 3; i++)
        {
            var lb = new ListBox { Classes = { "plain" } };
            lb.ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, FontSize = 13, Margin = new Thickness(6, 0), Height = 26, Padding = new Thickness(0, 5, 0, 0) });
            var hdr = new Border
            {
                Height = 26,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderBg"),
                Child = new TextBlock { Text = Fields[i] + (i == 0 ? "  ▾" : ""), FontSize = 13, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderFg") }
            };
            var dp = new DockPanel();
            DockPanel.SetDock(hdr, Dock.Top);
            dp.Children.Add(hdr); dp.Children.Add(lb);
            Grid.SetColumn(dp, i * 2);
            Browser.Children.Add(dp);
            if (i < 2) { var sep = new Border { [!Border.BackgroundProperty] = new DynamicResourceExtension("K.GridLine") }; Grid.SetColumn(sep, i * 2 + 1); Browser.Children.Add(sep); }
            int col = i;
            lb.SelectionChanged += (_, _) => { if (!_filling) { FillFrom(col + 1); Refresh(); } };
            _cols[i] = lb;
        }
        FillFrom(0);
    }

    IEnumerable<Album> Filtered(int upTo)
    {
        IEnumerable<Album> q = _all;
        if (ArtistList.SelectedIndex > 0 && ArtistList.SelectedItem is ArtistItem ai) q = q.Where(a => a.AlbumArtist == ai.Name);
        for (int i = 0; i < upTo; i++)
        {
            if (_cols[i].SelectedIndex > 0 && _cols[i].SelectedItem is string v)
            {
                int f = i;
                q = q.Where(a => f == 0 ? a.Genre == v : f == 1 ? a.AlbumArtist == v : a.Year.ToString() == v);
            }
        }
        return q;
    }

    void FillFrom(int start)
    {
        if (_cols[0] is null) return;
        _filling = true;
        for (int i = start; i < 3; i++)
        {
            var src = Filtered(i).ToList();
            var values = (i == 0 ? src.Select(a => a.Genre) : i == 1 ? src.Select(a => a.AlbumArtist) : src.Select(a => a.Year.ToString()))
                .Distinct().OrderBy(FakeLibrary.SortKey).ToList();
            _cols[i].ItemsSource = new[] { $"All  ({values.Count} items)" }.Concat(values).ToList();
            _cols[i].SelectedIndex = 0;
        }
        _filling = false;
    }

    void Refresh()
    {
        if (_cols[2] is null) return;
        if (_view == "albums") Albums.SetAlbums(Filtered(3));
        else Tracks.List.ItemsSource = FakeLibrary.FlattenByAlbum(Filtered(3), _shell?.Current);
    }
}
