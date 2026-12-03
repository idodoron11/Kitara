// PROTOTYPE: click selection for plain Grid track rows ("trk" class) in the Album and Tracks layout.
// Click selects, Cmd/Ctrl+click toggles, Shift+click selects a range in on-screen order. State lives in a static set keyed by row data.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace KitaraProto;

public static class RowSelect
{
    static readonly HashSet<object> Selected = new(ReferenceEqualityComparer.Instance);
    static object? _anchor;
    static bool _wired;

    public static void Wire()
    {
        if (_wired) return;
        _wired = true;
        InputElement.PointerPressedEvent.AddClassHandler<Grid>(OnPressed, RoutingStrategies.Bubble);
        Control.LoadedEvent.AddClassHandler<Grid>((g, _) => Apply(g), RoutingStrategies.Direct);
    }

    static void Apply(Grid g)
    {
        if (!g.Classes.Contains("trk")) return;
        g.Classes.Set("sel", g.DataContext != null && Selected.Contains(g.DataContext));
    }

    static void OnPressed(Grid g, PointerPressedEventArgs e)
    {
        if (!g.Classes.Contains("trk") || g.DataContext is not { } row) return;
        if (!e.GetCurrentPoint(g).Properties.IsLeftButtonPressed) return;
        var root = TopLevel.GetTopLevel(g); if (root == null) return;
        var rows = root.GetVisualDescendants().OfType<Grid>().Where(x => x.Classes.Contains("trk") && x.DataContext != null).ToList();
        var mods = e.KeyModifiers;
        bool toggle = mods.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        if (mods.HasFlag(KeyModifiers.Shift) && _anchor != null)
        {
            int a = rows.FindIndex(x => ReferenceEquals(x.DataContext, _anchor)), b = rows.IndexOf(g);
            if (a >= 0 && b >= 0)
            {
                if (!toggle) Selected.Clear();
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) Selected.Add(rows[i].DataContext!);
            }
        }
        else if (toggle) { if (!Selected.Remove(row)) Selected.Add(row); _anchor = row; }
        else { Selected.Clear(); Selected.Add(row); _anchor = row; }
        foreach (var r in rows) Apply(r);
        e.Handled = true;
    }
}
