// PROTOTYPE: throwaway. A live "Arrange panels" editor over the three levels of the layout model.
// Not a design for Kitara's real dialog: it exists to push the shell through moves and rebuilds.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace KitaraProto.Layout;

public sealed class ArrangeWindow : Window
{
    readonly LayoutSession _s;
    readonly StackPanel _body = new() { Margin = new Thickness(10), Spacing = 6 };
    readonly TextBlock _status = new() { FontSize = 11, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };

    public ArrangeWindow(LayoutSession s)
    {
        _s = s;
        Title = "Arrange panels (prototype)";
        Width = 520; Height = 800; FontSize = 12;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Content = new ScrollViewer { Content = _body };
        s.Rebuilt += Fill;
        Closed += (_, _) => s.Rebuilt -= Fill;
        Fill();
    }

    LayoutConfig C => _s.Config;

    static TextBlock H(string t) => new() { Text = t, FontWeight = FontWeight.Bold, FontSize = 13, Margin = new Thickness(0, 8, 0, 0) };

    static ComboBox Combo<T>(IEnumerable<T> items, T selected, Action<T> changed, double width = 130)
    {
        var list = items.ToList();
        var cb = new ComboBox { ItemsSource = list.Select(i => i is PanelKind k ? PanelNames.Of(k) : i is Region r ? PanelNames.Of(r) : i!.ToString()).ToList(), SelectedIndex = list.IndexOf(selected), Width = width, Padding = new Thickness(6, 2), MinHeight = 24 };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedIndex >= 0 && !Equals(list[cb.SelectedIndex], selected)) changed(list[cb.SelectedIndex]); };
        return cb;
    }

    static Button Btn(string t, Action a)
    {
        var b = new Button { Content = t, Padding = new Thickness(8, 1), MinHeight = 24 };
        b.Click += (_, _) => a();
        return b;
    }

    static CheckBox Check(string t, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Content = t, IsChecked = on, MinHeight = 24, Margin = new Thickness(0, 0, 12, 0) };
        c.IsCheckedChanged += (_, _) => changed(c.IsChecked == true);
        return c;
    }

    static StackPanel Row(params Control[] cs) { var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }; foreach (var c in cs) sp.Children.Add(c); return sp; }

    void Fill()
    {
        _body.Children.Clear();
        _status.Text = _s.LastBuild + $"  ·  panels alive {_s.Panels.Cached.Count()}";
        _body.Children.Add(_status);

        _body.Children.Add(H("Preset (saved configuration)"));
        _body.Children.Add(Row(new TextBlock { Text = $"current: {C.Name}", VerticalAlignment = VerticalAlignment.Center, Width = 170 },
            Btn("MusicBee factory", () => _s.ApplyPreset("MusicBee factory")), Btn("Owner", () => _s.ApplyPreset("Owner"))));
        _body.Children.Add(Check("Recreate every panel on rebuild (instead of re-parenting cached panels)", _s.Panels.RecreateOnRebuild, v => { _s.Panels.RecreateOnRebuild = v; _s.Rebuild(); }));
        _body.Children.Add(Check("Playing Tracks as # / Title / Love list (panel option)", C.PlayingTracksAsList, v => { C.PlayingTracksAsList = v; _s.Rebuild(); }));

        var tab = C.Tab;
        _body.Children.Add(H($"Tab: {tab.Title}  (node {tab.Node})"));
        _body.Children.Add(Check("Hide the left sidebar on this tab (HideLeftPanel)", tab.HideLeftSidebar, v => { tab.HideLeftSidebar = v; _s.Rebuild(); }));
        _body.Children.Add(Row(new TextBlock { Text = "Thumbnail browser field", VerticalAlignment = VerticalAlignment.Center, Width = 170 },
            Combo(new[] { "Album Artist", "Artist" }, tab.ThumbField, v => { tab.ThumbField = v; _s.Rebuild(); })));

        var view = C.View(tab.Node);
        _body.Children.Add(H($"View of node \"{tab.Node}\""));
        _body.Children.Add(Row(new TextBlock { Text = "Layout", VerticalAlignment = VerticalAlignment.Center, Width = 170 },
            Combo(Enum.GetValues<ContentLayout>(), view.Layout, v => { view.Layout = v; _s.Rebuild(); }),
            Check("group by album", view.GroupByAlbum, v => { view.GroupByAlbum = v; _s.Rebuild(); })));
        var hide = new WrapPanel();
        foreach (var k in new[] { PanelKind.ColumnBrowser, PanelKind.ThumbnailBrowser })
            hide.Children.Add(Check("hide " + PanelNames.Of(k), view.HidePanels.Contains(k), v => { if (v) view.HidePanels.Add(k); else view.HidePanels.Remove(k); _s.Rebuild(); }));
        foreach (var r in new[] { Region.LeftSidebar, Region.LeftMain, Region.RightMain, Region.RightSidebar })
        {
            // An override on an empty region has nothing to hide: say so instead of offering a no-op.
            bool empty = !C.Regions[r].Any(e => e.State == PanelState.Shown);
            var cb = Check("hide " + PanelNames.Of(r) + (empty ? " (empty)" : ""), view.HideRegions.Contains(r), v => { if (v) view.HideRegions.Add(r); else view.HideRegions.Remove(r); _s.Rebuild(); });
            cb.IsEnabled = !empty;
            ToolTip.SetTip(cb, empty ? "No shown panel in this region. Add one under Panel arrangement first." : null);
            hide.Children.Add(cb);
        }
        _body.Children.Add(hide);

        _body.Children.Add(H("Panel arrangement (global)"));
        var placed = C.Regions.Values.SelectMany(l => l.Select(e => e.Panel)).ToHashSet();
        var unplaced = Enum.GetValues<PanelKind>().Where(k => !placed.Contains(k)).ToList();
        foreach (var (region, list) in C.Regions)
        {
            _body.Children.Add(new TextBlock { Text = PanelNames.Of(region), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
            foreach (var e in list.ToList())
            {
                var k = e.Panel;
                _body.Children.Add(Row(
                    new TextBlock { Text = PanelNames.Of(k), Width = 130, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) },
                    Combo(Enum.GetValues<PanelState>(), e.State, st => _s.SetState(k, st), 95),
                    Btn("↑", () => _s.Reorder(k, -1)), Btn("↓", () => _s.Reorder(k, +1)),
                    Combo(Enum.GetValues<Region>(), region, to => _s.Move(k, to), 130),
                    Btn("✕", () => _s.Remove(k))));
            }
            if (unplaced.Count > 0)
            {
                var add = new ComboBox { PlaceholderText = "+ add panel", ItemsSource = unplaced.Select(PanelNames.Of).ToList(), Width = 150, Margin = new Thickness(12, 0, 0, 0), MinHeight = 24, Padding = new Thickness(6, 2) };
                var r = region;
                add.SelectionChanged += (_, _) => { if (add.SelectedIndex >= 0) _s.Move(unplaced[add.SelectedIndex], r); };
                _body.Children.Add(add);
            }
        }

        _body.Children.Add(H("Stored form (one setting per region, as MusicBee stores it)"));
        _body.Children.Add(new TextBox { Text = C.Serialize(), IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas,monospace"), FontSize = 11 });
        _body.Children.Add(new TextBlock { Text = "Region widths / panel heights (UI state): " + string.Join(", ", C.RegionWidth.Select(kv => $"{kv.Key} {kv.Value:F0}")) + "; " + string.Join(", ", C.PanelHeight.Select(kv => $"{kv.Key.Item2} {kv.Value}")), TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Brushes.Gray });
    }
}
