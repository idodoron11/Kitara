// PROTOTYPE: throwaway. Builds the main window from a LayoutConfig: header bar, top/bottom panels, the five
// columns (left sidebar | left main | main | right main | right sidebar) as one Grid with splitters, and a
// window per floating panel. Panels come from a cache, so a rebuild re-parents them instead of recreating.
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace KitaraProto.Layout;

/// <summary>Config + selection + panel cache. Outlives a LayoutShell (theme switch recreates the shell).</summary>
public sealed class LayoutSession
{
    static readonly Dictionary<string, LayoutSession> Sessions = new();
    public static LayoutSession For(string preset, Shell shell) =>
        Sessions.TryGetValue(preset, out var s) ? s : Sessions[preset] = new LayoutSession(preset, shell);

    public LayoutConfig Config { get; private set; }
    public LibraryState State { get; }
    public PanelFactory Panels { get; }
    public event Action? RebuildRequested;
    public event Action? Rebuilt;
    public string LastBuild { get; set; } = "";
    ArrangeWindow? _arrange;

    LayoutSession(string preset, Shell shell)
    {
        Config = LayoutConfig.Preset(preset);
        State = new LibraryState(shell);
        Panels = new PanelFactory(this);
        if (Program.Opts.View == "albums") Config.Tab.Node = "Releases";
    }

    public void Rebuild() => RebuildRequested?.Invoke();
    public void RaiseRebuilt() => Rebuilt?.Invoke();

    public void ApplyPreset(string name)
    {
        int tab = Config.ActiveTab;
        Config = LayoutConfig.Preset(name);
        Config.ActiveTab = tab;
        Panels.DropAll();          // panel options (Playing Tracks style) differ per preset
        Rebuild();
    }

    public void SelectTab(int i) { Config.ActiveTab = i; State.Raise("node"); Rebuild(); }

    public void Navigate(string node)
    {
        if (Config.Tab.Node == node) return;
        Config.Tab.Node = node; State.Raise("node"); Rebuild();
    }

    public void SetState(PanelKind k, PanelState st)
    {
        if (Config.Find(k) is not { } f) return;
        f.Entry.State = st;
        if (st == PanelState.Disabled) Panels.Drop(k);
        Rebuild();
    }

    public void Move(PanelKind k, Region to, int index = -1)
    {
        var found = Config.Find(k);
        if (found is { } f) Config.Regions[f.Region].Remove(f.Entry);
        var entry = found?.Entry ?? new PanelEntry(k, PanelState.Shown);
        entry.State = PanelState.Shown;
        var list = Config.Regions[to];
        list.Insert(index < 0 || index > list.Count ? list.Count : index, entry);
        Rebuild();
    }

    public void Reorder(PanelKind k, int delta)
    {
        if (Config.Find(k) is not { } f) return;
        var list = Config.Regions[f.Region]; int i = list.IndexOf(f.Entry), j = Math.Clamp(i + delta, 0, list.Count - 1);
        list.RemoveAt(i); list.Insert(j, f.Entry);
        Rebuild();
    }

    public void Remove(PanelKind k)
    {
        if (Config.Find(k) is not { } f) return;
        Config.Regions[f.Region].Remove(f.Entry); Panels.Drop(k); Rebuild();
    }

    public void OpenArrange()
    {
        if (_arrange is { IsVisible: true }) { _arrange.Activate(); return; }
        _arrange = new ArrangeWindow(this);
        var owner = Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
        if (owner != null) { _arrange.Position = new PixelPoint(owner.Position.X + (int)owner.Width + 8, owner.Position.Y); _arrange.Show(owner); }
        else _arrange.Show();
    }
}

public partial class LayoutShell : UserControl
{
    readonly LayoutSession _s;
    readonly Dictionary<PanelKind, Window> _floating = new();
    readonly List<(ColumnDefinition Def, Region Region)> _cols = new();
    readonly List<(RowDefinition Def, Region Region, PanelKind Panel)> _rows = new();
    bool _pending;

    public LayoutSession Session => _s;

    public LayoutShell() : this("MusicBee factory") { }

    public LayoutShell(string preset)
    {
        InitializeComponent();
        _s = LayoutSession.For(preset, MainWindow.SharedShell!);
        AttachedToVisualTree += (_, _) => { _s.RebuildRequested += QueueBuild; Build(); };
        DetachedFromVisualTree += (_, _) => { _s.RebuildRequested -= QueueBuild; foreach (var w in _floating.Values.ToList()) w.Close(); _floating.Clear(); };
    }

    void QueueBuild()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() => { _pending = false; Build(); });
    }

    LayoutConfig C => _s.Config;

    /// <summary>A panel is on screen when its entry is Shown and neither the tab nor the node's view hides it.</summary>
    bool Visible(Region r, PanelEntry e)
    {
        var view = C.View(C.Tab.Node);
        if (e.State != PanelState.Shown) return false;
        if (r == Region.LeftSidebar && C.Tab.HideLeftSidebar) return false;
        if (view.HideRegions.Contains(r) || view.HidePanels.Contains(e.Panel)) return false;
        return true;
    }

    List<PanelKind> VisiblePanels(Region r) => C.Regions[r].Where(e => Visible(r, e)).Select(e => e.Panel).ToList();

    public void Build()
    {
        var sw = Stopwatch.StartNew();
        int createdBefore = _s.Panels.Created;
        if (_s.Panels.RecreateOnRebuild) _s.Panels.DropAll();
        foreach (var p in _s.Panels.Cached.ToList()) PanelFactory.Detach(p);
        foreach (var m in _s.Panels.Cached.OfType<MainContentPanel>()) m.RestoreHeader();
        Root.Children.Clear();
        _cols.Clear(); _rows.Clear();

        // Per tab: the thumbnail-browser field. Per node: the view.
        if (_s.State.ThumbField != C.Tab.ThumbField) { _s.State.ThumbField = C.Tab.ThumbField; _s.State.ThumbSel = null; }
        var view = C.View(C.Tab.Node);
        _s.State.BrowserActive = OnScreen(PanelKind.ColumnBrowser);

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        Root.Children.Add(header);

        var bottom = Stack(Region.BottomPanel);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Root.Children.Add(bottom);

        var top = Stack(Region.TopPanel);
        DockPanel.SetDock(top, Dock.Top);
        Root.Children.Add(top);

        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        foreach (var r in new[] { Region.LeftSidebar, Region.LeftMain, Region.Main, Region.RightMain, Region.RightSidebar })
        {
            var panels = VisiblePanels(r);
            if (r != Region.Main && panels.Count == 0) continue;
            if (grid.ColumnDefinitions.Count > 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(2, GridUnitType.Pixel));
                grid.Children.Add(Splitter(grid.ColumnDefinitions.Count - 1, columns: true));
            }
            var def = r == Region.Main ? new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 200 }
                                       : new ColumnDefinition(C.RegionWidth.GetValueOrDefault(r, 200), GridUnitType.Pixel) { MinWidth = 60 };
            grid.ColumnDefinitions.Add(def);
            if (r != Region.Main) _cols.Add((def, r));
            var content = RegionGrid(r, panels, view);
            Grid.SetColumn(content, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(content);
        }
        Root.Children.Add(grid);

        SyncFloating();
        sw.Stop();
        int created = _s.Panels.Created - createdBefore;
        // Time to the next idle point = tree build + measure/arrange + first render of the new arrangement.
        var total = Stopwatch.StartNew();
        Dispatcher.UIThread.Post(() =>
        {
            _s.LastBuild = $"rebuild: tree {sw.Elapsed.TotalMilliseconds:F1} ms, to idle {sw.Elapsed.TotalMilliseconds + total.Elapsed.TotalMilliseconds:F0} ms, panels created {created}";
            Trace.WriteLine(_s.LastBuild);
            _s.RaiseRebuilt();
        }, DispatcherPriority.Background);
    }

    bool OnScreen(PanelKind k) => C.Find(k) is { } f && f.Region != Region.Floating && Visible(f.Region, f.Entry);

    /// <summary>Top and bottom panels: a vertical stack of fixed-height rows.</summary>
    Control Stack(Region r)
    {
        var sp = new StackPanel();
        foreach (var k in VisiblePanels(r))
        {
            var p = _s.Panels.Get(k);
            p.Height = k is PanelKind.StatusBar or PanelKind.MainPlayer or PanelKind.AzBar ? double.NaN : 150;
            sp.Children.Add(p);
        }
        return sp;
    }

    static GridLength DefaultHeight(PanelKind k) => k switch
    {
        PanelKind.MainContent => new(1000, GridUnitType.Star),
        PanelKind.ColumnBrowser => new(160),
        PanelKind.AzBar => new(20),
        PanelKind.StatusBar or PanelKind.MainPlayer => GridLength.Auto,
        PanelKind.AlbumCover or PanelKind.ArtistPicture => new(220),
        PanelKind.Lyrics => new(200, GridUnitType.Star),
        _ => new(300, GridUnitType.Star),   // navigator, thumbnail browser, playing tracks, track information (UI-21: 300 px defaults)
    };

    static bool Fixed(PanelKind k) => k is PanelKind.AzBar or PanelKind.StatusBar or PanelKind.MainPlayer;

    /// <summary>One column region: panels stacked as Grid rows, a row splitter between two resizable panels.</summary>
    Control RegionGrid(Region r, List<PanelKind> panels, NodeView view)
    {
        var g = new Grid();
        // An A-Z bar directly above the main content folds into the content header (factory look).
        int az = panels.IndexOf(PanelKind.AzBar), mc = panels.IndexOf(PanelKind.MainContent);
        bool fold = az >= 0 && mc == az + 1;
        if (fold) panels = panels.Where(p => p != PanelKind.AzBar).ToList();
        MainContentPanel? mcp = null;
        if (panels.Contains(PanelKind.MainContent)) { mcp = (MainContentPanel)_s.Panels.Get(PanelKind.MainContent); mcp.Configure(view, fold); }
        if (panels.Count == 0)
        {
            g.Children.Add(new TextBlock { Text = "(empty region)", Margin = new Thickness(8), [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.ContentFg2") });
            return g;
        }

        var heights = panels.Select(p => C.PanelHeight.TryGetValue((r, p), out var h) ? h : DefaultHeight(p)).ToList();
        if (!heights.Any(h => h.IsStar)) { int last = panels.FindLastIndex(p => !Fixed(p)); if (last >= 0) heights[last] = new GridLength(1, GridUnitType.Star); }

        // The main content's header heads the whole region (the column browser sits under it).
        if (mcp != null)
        {
            g.RowDefinitions.Add(new RowDefinition(20, GridUnitType.Pixel));
            g.Children.Add(mcp.Header!);
        }
        for (int i = 0; i < panels.Count; i++)
        {
            if (i > 0)
            {
                bool split = !Fixed(panels[i - 1]) && !Fixed(panels[i]);
                g.RowDefinitions.Add(new RowDefinition(split ? 2 : 0, GridUnitType.Pixel));
                if (split) g.Children.Add(Splitter(g.RowDefinitions.Count - 1, columns: false));
            }
            var def = new RowDefinition(heights[i]) { MinHeight = Fixed(panels[i]) ? 0 : 40 };
            g.RowDefinitions.Add(def);
            _rows.Add((def, r, panels[i]));
            var p = _s.Panels.Get(panels[i]);
            p.Height = double.NaN;
            Grid.SetRow(p, g.RowDefinitions.Count - 1);
            g.Children.Add(p);
        }
        return g;
    }

    GridSplitter Splitter(int index, bool columns)
    {
        var s = new GridSplitter { ResizeDirection = columns ? GridResizeDirection.Columns : GridResizeDirection.Rows };
        if (columns) Grid.SetColumn(s, index); else Grid.SetRow(s, index);
        s.DragCompleted += (_, _) => SaveSizes();
        return s;
    }

    /// <summary>Splitter positions go back into the config, so a rebuild (or a theme switch) keeps them.</summary>
    void SaveSizes()
    {
        foreach (var (d, r) in _cols) C.RegionWidth[r] = d.ActualWidth;
        foreach (var (d, r, p) in _rows)
            if (!Fixed(p)) C.PanelHeight[(r, p)] = d.Height.IsStar ? new GridLength(d.ActualHeight, GridUnitType.Star) : new GridLength(d.ActualHeight);
        _s.RaiseRebuilt();
    }

    void SyncFloating()
    {
        var want = VisiblePanels(Region.Floating);
        foreach (var k in _floating.Keys.Except(want).ToList()) { var w = _floating[k]; _floating.Remove(k); w.Content = null; w.Close(); }
        var owner = TopLevel.GetTopLevel(this) as Window;
        foreach (var k in want)
        {
            var p = _s.Panels.Get(k);
            p.Height = double.NaN;
            if (_floating.TryGetValue(k, out var w)) { w.Content = p; continue; }
            w = new Window
            {
                Title = PanelNames.Of(k), Width = 300, Height = 420, ShowInTaskbar = false, Content = p,
                RequestedThemeVariant = ActualThemeVariant, DataContext = DataContext,
            };
            var kind = k;
            w.Closing += (_, _) => { if (_floating.Remove(kind)) { w.Content = null; _s.SetState(kind, PanelState.Hidden); } };
            _floating[k] = w;
            if (owner != null) { w.Position = new PixelPoint(owner.Position.X + 120 + 30 * _floating.Count, owner.Position.Y + 120); w.Show(owner); }
            else w.Show();
        }
    }

    // ---- Header bar: caption row (kept separate so macOS can drop it for the native one) + tab row ----

    Control BuildHeader()
    {
        var shown = VisiblePanels(Region.HeaderBar);
        var dp = new DockPanel();
        if (OperatingSystem.IsMacOS())
        {
            // macOS: native caption bar with traffic lights, main menu in the global menu bar (application level).
            Application.Current!.SetValue(NativeMenu.MenuProperty, shown.Contains(PanelKind.Menu) ? GlobalMenu() : new NativeMenu());
        }
        else
        {
            var caption = CaptionRow(shown.Contains(PanelKind.Menu));
            DockPanel.SetDock(caption, Dock.Top);
            dp.Children.Add(caption);
        }
        if (shown.Contains(PanelKind.NavigationHeaderBar) || shown.Contains(PanelKind.CommandButtons))
            dp.Children.Add(TabRow(shown.Contains(PanelKind.NavigationHeaderBar), shown.Contains(PanelKind.CommandButtons)));
        return dp;
    }

    Control CaptionRow(bool menu)
    {
        var row = new DockPanel();
        if (menu)
        {
            var b = FlatButton("I.Menu", "K.CaptionFg", 16);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Click += (_, _) => MainMenu().ShowAt(b);
            row.Children.Add(b);
        }
        var chevron = new PathIcon { Width = 12, Height = 12, Data = Application.Current!.TryGetResource("I.Chevron", null, out var cg) ? cg as Geometry : null };
        var title = new Button { Classes = { "flat" }, Padding = new Thickness(6, 2), [!Button.ForegroundProperty] = new DynamicResourceExtension("K.CaptionFg"),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = {
                new TextBlock { Text = "Kitara", FontWeight = FontWeight.SemiBold, FontSize = 13, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.CaptionFg") }, chevron } } };
        row.Children.Add(title);
        row.Children.Add(new Border());
        var border = new Border { Height = 30, Child = row, [!Border.BackgroundProperty] = new DynamicResourceExtension("K.Caption") };
        border.PointerPressed += (s, e) => (TopLevel.GetTopLevel(this) as MainWindow)?.CaptionPressed(s, e);
        return border;
    }

    /// <summary>The same menu as <see cref="MainMenu"/>, as a macOS global menu (rebuilt with every layout change).</summary>
    NativeMenu GlobalMenu()
    {
        var root = new NativeMenu();
        var view = new NativeMenu();
        var arrange = new NativeMenuItem("Arrange Panels...");
        arrange.Click += (_, _) => _s.OpenArrange();
        view.Items.Add(arrange);
        view.Items.Add(new NativeMenuItemSeparator());
        foreach (var (r, list) in C.Regions)
            foreach (var e in list)
            {
                if (r == Region.HeaderBar || e.State == PanelState.Disabled) continue;
                var k = e.Panel; bool on = e.State == PanelState.Shown;
                var mi = new NativeMenuItem($"{PanelNames.Of(k)}  ({PanelNames.Of(r)})") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
                mi.Click += (_, _) => _s.SetState(k, on ? PanelState.Hidden : PanelState.Shown);
                view.Items.Add(mi);
            }
        var left = new NativeMenuItem("Left sidebar on this tab") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = !C.Tab.HideLeftSidebar };
        left.Click += (_, _) => { C.Tab.HideLeftSidebar = !C.Tab.HideLeftSidebar; _s.Rebuild(); };
        view.Items.Add(new NativeMenuItemSeparator());
        view.Items.Add(left);
        root.Items.Add(new NativeMenuItem("View") { Menu = view });
        return root;
    }

    /// <summary>Main menu, cut down to the View items this prototype is about.</summary>
    MenuFlyout MainMenu()
    {
        var m = new MenuFlyout();
        var arrange = new MenuItem { Header = "Arrange Panels..." };
        arrange.Click += (_, _) => _s.OpenArrange();
        m.Items.Add(arrange);
        m.Items.Add(new Separator());
        foreach (var (r, list) in C.Regions)
            foreach (var e in list)
            {
                if (r == Region.HeaderBar || e.State == PanelState.Disabled) continue;
                var k = e.Panel; bool on = e.State == PanelState.Shown;
                var mi = new MenuItem { Header = $"{PanelNames.Of(k)}  ({PanelNames.Of(r)})", ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
                mi.Click += (_, _) => _s.SetState(k, on ? PanelState.Hidden : PanelState.Shown);
                m.Items.Add(mi);
            }
        var left = new MenuItem { Header = "Left sidebar on this tab", ToggleType = MenuItemToggleType.CheckBox, IsChecked = !C.Tab.HideLeftSidebar };
        left.Click += (_, _) => { C.Tab.HideLeftSidebar = !C.Tab.HideLeftSidebar; _s.Rebuild(); };
        m.Items.Add(new Separator());
        m.Items.Add(left);
        return m;
    }

    Control TabRow(bool tabs, bool commands)
    {
        var row = new DockPanel();
        if (tabs)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
            sp.Children.Add(FlatButton("I.Back", "K.CaptionFgDim", 15));
            sp.Children.Add(FlatButton("I.Fwd", "K.CaptionFgDim", 15));
            for (int i = 0; i < C.Tabs.Count; i++)
            {
                var tb = new TextBlock { Classes = { "tab" }, Text = C.Tabs[i].Title };
                if (i == C.ActiveTab) tb.Classes.Add("on");
                int idx = i;
                tb.PointerPressed += (_, _) => _s.SelectTab(idx);
                sp.Children.Add(tb);
            }
            sp.Children.Add(FlatButton("I.Plus", "K.CaptionFgDim", 13));
            DockPanel.SetDock(sp, Dock.Left);
            row.Children.Add(sp);
        }
        if (commands)
        {
            var search = new Border
            {
                Width = 145, Height = 19, Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("K.SearchBg"), [!Border.BorderBrushProperty] = new DynamicResourceExtension("K.SearchBdr"),
                Child = new DockPanel { Children = {
                    new PathIcon { [DockPanel.DockProperty] = Dock.Right, Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0), Data = Application.Current!.TryGetResource("I.Search", null, out var sg) ? sg as Geometry : null, [!PathIcon.ForegroundProperty] = new DynamicResourceExtension("K.HeaderCtl") },
                    new TextBlock { Text = "search", Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("K.SearchFg") } } },
            };
            DockPanel.SetDock(search, Dock.Right);
            row.Children.Add(search);
            var layout = FlatButton("I.Layout", "K.HeaderCtl", 14);
            ToolTip.SetTip(layout, "Arrange panels");
            layout.Margin = new Thickness(0, 0, 16, 0);
            layout.Click += (_, _) => _s.OpenArrange();
            DockPanel.SetDock(layout, Dock.Right);
            row.Children.Add(layout);
        }
        row.Children.Add(new Border());
        return new Border
        {
            Height = 24, BorderThickness = new Thickness(0, 0, 0, 1), Child = row,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("K.TabsBg"), [!Border.BorderBrushProperty] = new DynamicResourceExtension("K.TabsBorder"),
        };
    }

    static Button FlatButton(string icon, string fg, double size)
    {
        var icn = new PathIcon { Width = size, Height = size, Data = Application.Current!.TryGetResource(icon, null, out var g) ? g as Geometry : null };
        var b = new Button { Classes = { "flat" }, Padding = new Thickness(4, 2), Content = icn, [!Button.ForegroundProperty] = new DynamicResourceExtension(fg) };
        return b;
    }
}
