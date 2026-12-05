// PROTOTYPE: accessibility for the custom-drawn list. UI-49: rows read "Title, Artist, Album, duration, rating".
//
// Finding: in Avalonia 12.2 a peer that is not a ControlAutomationPeer cannot report screen bounds
// (AutomationPeer.ToScreenCore returns null and is internal), so purely virtual row peers show empty rectangles.
// So each visible row has an invisible, non-hit-testable proxy Control (a pool of ~30, recycled on scroll) that
// owns the row's peer. The proxy of the focused row takes real keyboard focus, so the platform focus event fires
// and the screen reader announces the row; keys bubble up to the list. Cells stay virtual peers (empty bounds).
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace KitaraProto;

public sealed class TrackListPeer : ControlAutomationPeer, ISelectionProvider
{
    readonly TrackGrid _g;
    public TrackListPeer(Control owner, TrackGrid g) : base(owner) { _g = g; }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataGrid;
    protected override string? GetNameCore() => $"{_g.Name2} track list, {_g.View.Rows.Length} rows";
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;

    public void InvalidateRows() => InvalidateChildren();

    // The proxy pool is a ring (row r uses proxy r % pool), so visual-child order is not row order: sort for screen readers.
    // (Sort the base result: the base call also sets each child peer's parent, which navigation needs.)
    // V2: proxies are children of the moving strip, not of the body; list the visible ones here, in row order.
    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
        _g._body.Children.Where(p => p.IsVisible).OrderBy(p => p.Row).Select(p => ControlAutomationPeer.CreatePeerForElement(p)).ToList();

    public void OnFocusRowChanged()
    {
        if (_g.FocusRow < 0 || _g.FocusRow >= _g.View.Rows.Length) return;
        FocusMoved?.Invoke(RowProxy.Announce(_g, _g.FocusRow));
    }

    public static event Action<string>? FocusMoved;     // the window prints it so the change is visible without a screen reader

    // ISelectionProvider: selected rows among those realised (as virtualised WPF/WinUI lists do)
    public bool CanSelectMultiple => true;
    public bool IsSelectionRequired => false;
    public IReadOnlyList<AutomationPeer> GetSelection() =>
        _g._body.Children.OfType<RowProxy>().Where(p => p.IsVisible && p.IsSelectedRow)
            .Select(p => ControlAutomationPeer.CreatePeerForElement(p)).ToList();
}

/// <summary>Invisible stand-in for one visible row; owns the row's automation peer. Draws nothing, takes no pointer input.</summary>
public sealed class RowProxy : Control
{
    readonly TrackGrid _g;
    public int Row = -1;
    public RowProxy(TrackGrid g) { _g = g; IsHitTestVisible = false; Focusable = true; }
    int Key => Row >= 0 && Row < _g.View.Rows.Length ? _g.View.Rows[Row] : int.MinValue;
    public Track? T => Key >= 0 ? _g.View.Lib.Tracks[Key] : null;
    public bool IsSelectedRow => Key >= 0 && _g.Selected[Key];
    internal TrackGrid Grid => _g;
    // The peer caches bounds and refreshes them only when Bounds changes. A peer created after layout would report
    // empty bounds until the next scroll, so give it one bounds change: collapse the proxy, then let the list re-arrange it.
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { Arrange(default); _g._body.InvalidateArrange(); });
        return new RowPeer(this);
    }

    // Row-visual mode (default): this control also draws its row, so the compositor keeps its draw list while it only moves.
    public override void Render(DrawingContext ctx)
    {
        if (Draw.OneRender || Row < 0) return;
        Draw.RowRenders++;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _g._body.DrawRow(ctx, this, Row, 0, Bounds.Width);
        _g.RenderAcc += sw.Elapsed.TotalMilliseconds;
    }

    public static string Announce(TrackGrid g, int row)
    {
        if (g.View.HeaderAt(row) is { } h) return $"Group {h.Text}, {h.Count} tracks";
        if (g.View.TrackAt(row) is not { } t) return "";
        return $"{t.Title}, {t.Artist}, {t.Album}, {t.Seconds / 60}:{t.Seconds % 60:00}, {(t.Rating == 0 ? "no rating" : $"{t.Rating / 2.0:0.#} stars")}"
             + (t.Love ? ", loved" : "") + (ReferenceEquals(Playback.Playing, t) ? ", playing" : "")
             + (g.Selected[t.Id] ? "" : ", not selected");
    }
}

public sealed class RowPeer : ControlAutomationPeer, ISelectionItemProvider, IInvokeProvider
{
    readonly RowProxy _p;
    public RowPeer(RowProxy p) : base(p) { _p = p; }
    TrackGrid G => _p.Grid;

    protected override AutomationControlType GetAutomationControlTypeCore() => _p.T is null ? AutomationControlType.HeaderItem : AutomationControlType.DataItem;
    protected override string? GetNameCore() => RowProxy.Announce(G, _p.Row);
    protected override string? GetAutomationIdCore() => _p.T is { } t ? $"track-{t.Id}" : $"row-{_p.Row}";
    protected override string GetClassNameCore() => "KitaraTrackRow";
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
    // Cell peers are kept while the row shows the same track with the same columns: UIA finds siblings by identity.
    List<AutomationPeer>? _cells; int _cellsTrack = -1; string _cellsCols = "";
    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore()
    {
        if (_p.T is not { } t) return [];
        var cols = string.Join(',', G.Columns.Select(c => c.F.Id));
        if (_cells is null || _cellsTrack != t.Id || _cellsCols != cols)
        { _cells = G.Columns.Select((c, i) => (AutomationPeer)new CellPeer(this, _p, G, t.Id, i)).ToList(); _cellsTrack = t.Id; _cellsCols = cols; }
        return _cells;
    }

    // ISelectionItemProvider
    public bool IsSelected => _p.IsSelectedRow;
    public ISelectionProvider? SelectionContainer => G._body.Peer;
    public void Select() { if (_p.T is { } t) { G.ClearSelection(); G.SetSel(t.Id, true); G.FocusRow = G.Anchor = _p.Row; G.Redraw(); } }
    public void AddToSelection() { if (_p.T is { } t) { G.SetSel(t.Id, true); G.Redraw(); } }
    public void RemoveFromSelection() { if (_p.T is { } t) { G.SetSel(t.Id, false); G.Redraw(); } }

    // IInvokeProvider: play
    public void Invoke() => G.Activate(_p.Row);
}

/// <summary>
/// One cell of a track row: name is "Column: value". V2: a ControlAutomationPeer owned by the row's proxy control, so it
/// inherits the window and screen conversion (internal in Avalonia 12.2) and reports the cell's own rectangle.
/// Everything the base would read from the owner (name, id, focus, parent, children) is overridden for the cell.
/// </summary>
public sealed class CellPeer : ControlAutomationPeer
{
    readonly RowPeer _row; readonly TrackGrid _g; readonly int _id, _col; readonly RowProxy _p;
    public CellPeer(RowPeer row, RowProxy p, TrackGrid g, int id, int col) : base(p) { _row = row; _p = p; _g = g; _id = id; _col = col; }
    Field? F => _col < _g.Columns.Count ? _g.Columns[_col].F : null;

    // The row's rectangle in window coordinates (what the base reports for the row), cut to this column.
    protected override Rect GetBoundingRectangleCore()
    {
        if (F is null || TopLevel.GetTopLevel(_p) is not Visual root || _p.TransformToVisual(root) is not { } m) return default;
        var row = new Rect(_p.Bounds.Size).TransformToAABB(m);
        double left = _g.ColLeft(_col), right = left + _g.ShownWidth(_col);
        double bodyW = _p.Bounds.Width;
        left = Math.Clamp(left, 0, bodyW); right = Math.Clamp(right, 0, bodyW);   // scrolled out horizontally: zero width
        return new Rect(row.X + left, row.Y, Math.Max(0, right - left), row.Height);
    }
    protected override bool IsOffscreenCore() => base.IsOffscreenCore() || GetBoundingRectangleCore().Width <= 0;
    protected override void BringIntoViewCore() { }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    protected override AutomationControlType GetControlTypeOverrideCore() => AutomationControlType.Text;
    protected override string? GetAutomationIdCore() => $"track-{_id}-{F?.Id}";
    protected override string GetClassNameCore() => "KitaraTrackCell";
    protected override string GetClassNameOverrideCore() => "KitaraTrackCell";
    protected override string? GetNameCore() => F is { } f ? $"{f.Caption}: {(f.Kind == FieldKind.Rating ? $"{_g.View.Lib.Tracks[_id].Rating / 2.0:0.#} stars" : f.Text(_g.View.Lib.Tracks[_id]))}" : "";
    protected override string? GetHelpTextCore() => null;
    protected override AutomationPeer? GetLabeledByCore() => null;
    protected override AutomationPeer? GetParentCore() => _row;
    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() => [];
    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => [];
    protected override bool HasKeyboardFocusCore() => false;
    protected override bool IsKeyboardFocusableCore() => false;
    protected override void SetFocusCore() { }
    protected override bool ShowContextMenuCore() => false;
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
}
