// PROTOTYPE: Albums (album covers) view with tracks shown in place under the selected album
// (UI-10, AP_ShowTracksLocation = InPlace), as in the owner's "Releases" screenshot.
// Technique: the grid is chunked into rows by the available width; rows and the expanded panel are items
// of one virtualised vertical list, so the panel is simply inserted after the row holding the selection.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace KitaraProto;

public sealed class AlbumsView : UserControl
{
    sealed record CoverRow(List<Album> Albums);
    sealed record Expanded(Album Album, int Column);

    const double Tile = 169, Cover = 150;
    readonly ListBox _list;
    List<Album> _albums = new();
    Album? _open;
    int _perRow = 1;

    public AlbumsView()
    {
        _list = new ListBox
        {
            Classes = { "plain", "tracks" },
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<object>((o, _) => o switch
            {
                CoverRow r => MakeRow(r),
                Expanded e => MakeExpanded(e),
                _ => new Control()
            }, supportsRecycling: false),
            [!BackgroundProperty] = new DynamicResourceExtension("K.ContentBg"),
        };
        Content = _list;
        SizeChanged += (_, e) => { int n = Math.Max(1, (int)((e.NewSize.Width - 30) / Tile)); if (n != _perRow) { _perRow = n; Rebuild(); } };
    }

    public void SetAlbums(IEnumerable<Album> albums)
    {
        _albums = albums.ToList();
        _open = Program.Opts.OpenAlbum >= 0 && Program.Opts.OpenAlbum < _albums.Count ? _albums[Program.Opts.OpenAlbum] : null;
        Rebuild();
    }

    void Rebuild()
    {
        var items = new List<object>();
        for (int i = 0; i < _albums.Count; i += _perRow)
        {
            var row = _albums.Skip(i).Take(_perRow).ToList();
            items.Add(new CoverRow(row));
            int col = _open is null ? -1 : row.IndexOf(_open);
            if (col >= 0) items.Add(new Expanded(_open!, col));
        }
        _list.ItemsSource = items;
    }

    Control MakeRow(CoverRow r)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 10, 0, 6) };
        foreach (var a in r.Albums)
        {
            var tile = new StackPanel { Width = Tile, Cursor = new Cursor(StandardCursorType.Hand) };
            var art = new Panel { Width = Cover, Height = Cover, HorizontalAlignment = HorizontalAlignment.Left };
            var coverBorder = new Border();
            if (a.HasCover) coverBorder.Background = a.Cover;
            else { coverBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("K.NoCover"); coverBorder.Child = new TextBlock { Text = "No Cover Art", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.NoCoverFg") }; }
            art.Children.Add(coverBorder);
            tile.Children.Add(art);
            tile.Children.Add(new TextBlock { Text = a.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, Width = Cover, HorizontalAlignment = HorizontalAlignment.Left, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 0), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ContentFg") });
            tile.Children.Add(new TextBlock { Text = a.AlbumArtist, FontSize = 13, Width = Cover, HorizontalAlignment = HorizontalAlignment.Left, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ContentFg2") });
            var album = a;
            tile.PointerPressed += (_, _) => { _open = ReferenceEquals(_open, album) ? null : album; Rebuild(); };
            sp.Children.Add(tile);
        }
        return sp;
    }

    Control MakeExpanded(Expanded e)
    {
        var a = e.Album;
        var bg = new SolidColorBrush(a.Tint);
        var root = new Panel { Margin = new Thickness(0, 0, 0, 10) };
        // Notch pointing at the selected cover.
        double cx = 14 + e.Column * Tile + Cover / 2;
        root.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,10 L10,0 L20,10 Z"), Fill = bg, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(cx - 10, 0, 0, 0) });
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Background = bg, Margin = new Thickness(0, 10, 0, 0), MinHeight = 245 };
        body.Children.Add(new Border { Width = 225, Height = 225, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Top, Background = a.HasCover ? a.Cover : Brushes.Gray });
        var right = new StackPanel { Margin = new Thickness(26, 18, 40, 12) };
        Grid.SetColumn(right, 1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        title.Children.Add(new TextBlock { Text = a.Title, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White });
        title.Children.Add(new TextBlock { Text = "▶", FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) });
        right.Children.Add(title);
        right.Children.Add(new TextBlock { Text = $"{a.AlbumArtist} ({a.Year})", FontSize = 15, Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), Margin = new Thickness(0, 4, 0, 14) });
        // Tracks in columns of 5 rows (up to 3 columns, then more rows).
        int cols = Math.Clamp((a.Tracks.Count + 4) / 5, 1, 3);
        int rows = (a.Tracks.Count + cols - 1) / cols;
        var grid = new Grid();
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition(27, GridUnitType.Pixel));
        for (int i = 0; i < a.Tracks.Count; i++)
        {
            var t = a.Tracks[i];
            var cell = new Grid { ColumnDefinitions = new ColumnDefinitions("40,*,Auto,52"), Margin = new Thickness(0, 0, 30, 0) };
            cell.Children.Add(new TextBlock { Text = t.No.ToString(), FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            var tt = new TextBlock { Text = t.Title, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(tt, 1); cell.Children.Add(tt);
            if (t.Rating == 5) { var st = new TextBlock { Text = "★★★★★", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) }; Grid.SetColumn(st, 2); cell.Children.Add(st); }
            var tm = new TextBlock { Text = t.LengthText, FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(tm, 3); cell.Children.Add(tm);
            Grid.SetColumn(cell, i / rows); Grid.SetRow(cell, i % rows);
            grid.Children.Add(cell);
        }
        right.Children.Add(grid);
        body.Children.Add(right);
        var close = new TextBlock { Text = "✕", FontSize = 13, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 14, 0), Cursor = new Cursor(StandardCursorType.Hand) };
        close.PointerPressed += (_, _) => { _open = null; Rebuild(); };
        Grid.SetColumnSpan(close, 2);
        body.Children.Add(close);
        root.Children.Add(body);
        return root;
    }
}
