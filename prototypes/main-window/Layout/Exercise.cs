// PROTOTYPE: throwaway. --exercise <dir>: drives the config shell through live changes, snapshots each step
// and times rebuilds, so the findings in the README rest on a repeatable run.
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia;
using Avalonia.VisualTree;

namespace KitaraProto.Layout;

public static class Exercise
{
    public static async Task Run(MainWindow win, LayoutShell shell, string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        var s = shell.Session;
        var c = () => s.Config;
        async Task Step(string name, Action act)
        {
            act();
            await Task.Delay(500);
            await win.Snapshot(dir, name + ".png");
            log.AppendLine($"{name}: {s.LastBuild}; thumb={s.State.ThumbSel ?? "(all)"}; browse={string.Join("/", s.State.Browse.Select(b => b ?? "-"))}");
        }

        await Step("01-factory", () => { });
        await Step("01b-playing-tracks-row-selected", () =>
        {
            var lb = win.GetVisualDescendants().OfType<PlayingTracksPanel>().First().GetVisualDescendants().OfType<ListBox>().First();
            lb.SelectedIndex = 2;
        });
        await Step("02-pick-artist", () => { s.State.ThumbSel = "Bill Withers"; s.State.Raise("thumb"); });
        await Step("03-show-navigator-on-tab", () => { c().Tab.HideLeftSidebar = false; s.Rebuild(); });
        await Step("04-playing-tracks-to-left-sidebar", () => s.Move(PanelKind.PlayingTracks, Region.LeftSidebar));
        await Step("05-add-column-browser-to-main", () => s.Move(PanelKind.ColumnBrowser, Region.Main, 1));
        await Step("06-pick-genre", () => { s.State.ThumbSel = null; s.State.Raise("thumb"); s.State.Browse[0] = "Jazz"; s.State.Raise("browse0"); });
        await Step("07-releases-album-covers", () => { c().View("Releases").Layout = ContentLayout.AlbumCovers; s.Navigate("Releases"); });
        await Step("08-node-override-hides-right-sidebar", () => { c().View("Releases").HideRegions.Add(Region.RightSidebar); s.Rebuild(); });
        await Step("08b-album-cover-in-right-main", () => s.Move(PanelKind.AlbumCover, Region.RightMain));
        await Step("08c-node-override-hides-right-main", () => { c().View("Releases").HideRegions.Add(Region.RightMain); s.Rebuild(); });
        await Step("09-lyrics-floating", () => s.Move(PanelKind.Lyrics, Region.Floating));
        // The floating window: render it on its own.
        var floating = (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)!.Windows.FirstOrDefault(w => w.Title == "Lyrics");
        if (floating != null)
        {
            using var bmp = new RenderTargetBitmap(new PixelSize((int)floating.Bounds.Width, (int)floating.Bounds.Height));
            bmp.Render(floating);
            bmp.Save(Path.Combine(dir, "09b-lyrics-window.png"));
            log.AppendLine("09b: floating Lyrics window open");
        }
        await Step("10-tab-inbox", () => s.SelectTab(1));
        await Step("11-back-to-music-tab", () => s.SelectTab(0));
        await Step("12-preset-owner", () => s.ApplyPreset("Owner"));

        // Rebuild cost: synchronous build + measure/arrange (no render), cached panels vs recreated panels.
        foreach (var recreate in new[] { false, true })
        {
            s.Panels.RecreateOnRebuild = recreate;
            var times = new List<double>();
            for (int i = 0; i < 25; i++)
            {
                var sw = Stopwatch.StartNew();
                shell.Build();
                win.UpdateLayout();
                times.Add(sw.Elapsed.TotalMilliseconds);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            times.Sort();
            log.AppendLine($"rebuild x25, recreate={recreate}: median {times[12]:F1} ms, max {times[^1]:F1} ms, first {times[0]:F1} ms (sorted)");
        }
        s.Panels.RecreateOnRebuild = false;

        // Rebuild cost with the large library (~90k tracks) shown in the grouped list.
        s.State.All = FakeLibrary.Generate(14000, seed: 11);
        s.State.Raise("data");
        await Task.Delay(300);
        var big = new List<double>();
        for (int i = 0; i < 10; i++) { var sw = Stopwatch.StartNew(); shell.Build(); win.UpdateLayout(); big.Add(sw.Elapsed.TotalMilliseconds); await Task.Delay(50); }
        big.Sort();
        log.AppendLine($"rebuild x10 with ~90k tracks, cached panels: median {big[5]:F1} ms, max {big[^1]:F1} ms");
        s.Panels.RecreateOnRebuild = true;
        big.Clear();
        for (int i = 0; i < 10; i++) { var sw = Stopwatch.StartNew(); shell.Build(); win.UpdateLayout(); big.Add(sw.Elapsed.TotalMilliseconds); await Task.Delay(50); }
        big.Sort();
        log.AppendLine($"rebuild x10 with ~90k tracks, recreated panels: median {big[5]:F1} ms, max {big[^1]:F1} ms");
        await win.Snapshot(dir, "13-owner-90k.png");
        s.Panels.RecreateOnRebuild = false;

        s.OpenArrange();
        await Task.Delay(800);
        var arrange = (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)!.Windows.OfType<ArrangeWindow>().FirstOrDefault();
        if (arrange != null)
        {
            using var bmp = new RenderTargetBitmap(new PixelSize((int)arrange.Bounds.Width, (int)arrange.Bounds.Height));
            bmp.Render(arrange);
            bmp.Save(Path.Combine(dir, "14-arrange-window.png"));
        }
        log.AppendLine();
        log.AppendLine(c().Serialize());
        await File.WriteAllTextAsync(Path.Combine(dir, "exercise.txt"), log.ToString());
        win.Close();
    }
}
