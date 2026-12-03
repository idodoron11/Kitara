using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace KitaraProto;

public partial class VariantB : UserControl
{
    readonly ListBox[] _cols = new ListBox[3];
    static readonly string[] Fields = ["Genre", "Artist", "Album"];
    List<Album> _all = new();

    public VariantB()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (DataContext is Shell s) { _all = s.Albums; BuildBrowser(); Refresh(); } };
        BigBtn.Click += (_, _) =>
        {
            var sw = Stopwatch.StartNew();
            _all = FakeLibrary.Generate(9000, seed: 11);   // ~58k tracks + 9k group rows
            BuildBrowser(); Refresh();
            ListTitle.Text = $"Music  (big library generated + flattened in {sw.ElapsedMilliseconds} ms)";
        };
    }

    void BuildBrowser()
    {
        Browser.Children.Clear();
        for (int i = 0; i < 3; i++)
        {
            var lb = new ListBox { Classes = { "plain" } };
            lb.ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, Margin = new Thickness(6, 0), Height = 18, VerticalAlignment = VerticalAlignment.Center });
            var hdr = new Border
            {
                Height = 20,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderBg"),
                Child = new TextBlock { Text = Fields[i], Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ColBrowserHeaderFg") }
            };
            var dp = new DockPanel();
            DockPanel.SetDock(hdr, Dock.Top);
            dp.Children.Add(hdr); dp.Children.Add(lb);
            Grid.SetColumn(dp, i * 2);
            Browser.Children.Add(dp);
            if (i < 2) { var sep = new Border { [!Border.BackgroundProperty] = new DynamicResourceExtension("K.Splitter") }; Grid.SetColumn(sep, i * 2 + 1); Browser.Children.Add(sep); }
            int col = i;
            lb.SelectionChanged += (_, _) => { if (!_filling) { FillFrom(col + 1); Refresh(); } };
            _cols[i] = lb;
        }
        FillFrom(0);
    }

    bool _filling;
    IEnumerable<Album> Filtered(int upTo)
    {
        IEnumerable<Album> q = _all;
        for (int i = 0; i < upTo; i++)
        {
            if (_cols[i].SelectedItem is string v && !v.StartsWith("All "))
            {
                int f = i;
                q = q.Where(a => f == 0 ? a.Genre == v : f == 1 ? a.AlbumArtist == v : a.Title == v);
            }
        }
        return q;
    }

    void FillFrom(int start)
    {
        _filling = true;
        for (int i = start; i < 3; i++)
        {
            var src = Filtered(i).ToList();
            var values = (i == 0 ? src.Select(a => a.Genre) : i == 1 ? src.Select(a => a.AlbumArtist) : src.Select(a => a.Title))
                .Distinct().OrderBy(FakeLibrary.SortKey).ToList();
            string all = i == 0 ? $"All Genres ({values.Count})" : i == 1 ? $"All Artists ({values.Count})" : $"All Albums ({values.Count})";
            _cols[i].ItemsSource = new[] { all }.Concat(values).ToList();
            _cols[i].SelectedIndex = 0;
        }
        _filling = false;
    }

    void Refresh()
    {
        var rows = FakeLibrary.Flatten(Filtered(3));
        var src = new FlatTreeDataGridSource<TrackRow>(rows)
        {
            Columns =
            {
                // Column 0 carries the group header text for header rows: does it spill across the other columns?
                new TemplateColumn<TrackRow>("#", new FuncDataTemplate<TrackRow>((_, _) => HeaderOrNo()), width: new GridLength(44)),
                new TextColumn<TrackRow, string>("Title", r => r.Title, new GridLength(2, GridUnitType.Star)),
                new TextColumn<TrackRow, string>("Artist", r => r.Artist, new GridLength(1, GridUnitType.Star)),
                new TextColumn<TrackRow, string>("Album", r => r.Album, new GridLength(1, GridUnitType.Star)),
                new TextColumn<TrackRow, string>("Year", r => r.Year, new GridLength(50)),
                new TextColumn<TrackRow, string>("Rating", r => r.Stars, new GridLength(70)),
                new TextColumn<TrackRow, string>("Time", r => r.Time, new GridLength(50)),
            }
        };
        Tracks.Source = src;
    }

    static Control HeaderOrNo()
    {
        var p = new Panel { ClipToBounds = false };
        p.Children.Add(new TextBlock
        {
            FontWeight = FontWeight.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0),
            TextWrapping = TextWrapping.NoWrap, ClipToBounds = false,
            [!TextBlock.TextProperty] = new Binding(nameof(TrackRow.HeaderLine)),
            [!IsVisibleProperty] = new Binding(nameof(TrackRow.IsHeader)),
        });
        p.Children.Add(new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
            [!TextBlock.TextProperty] = new Binding(nameof(TrackRow.No)),
            [!IsVisibleProperty] = new Binding(nameof(TrackRow.IsTrack)),
        });
        return p;
    }
}
