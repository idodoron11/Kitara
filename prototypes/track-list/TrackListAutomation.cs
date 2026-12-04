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
    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() =>
        base.GetOrCreateChildrenCore().OrderBy(c => (c as ControlAutomationPeer)?.Owner is RowProxy p ? p.Row : int.MaxValue).ToList();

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
    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() =>
        _p.T is { } t ? G.Columns.Select((c, i) => (AutomationPeer)new CellPeer(this, G, t.Id, i)).ToList() : [];

    // ISelectionItemProvider
    public bool IsSelected => _p.IsSelectedRow;
    public ISelectionProvider? SelectionContainer => G._body.Peer;
    public void Select() { if (_p.T is { } t) { G.ClearSelection(); G.SetSel(t.Id, true); G.FocusRow = G.Anchor = _p.Row; G.Redraw(); } }
    public void AddToSelection() { if (_p.T is { } t) { G.SetSel(t.Id, true); G.Redraw(); } }
    public void RemoveFromSelection() { if (_p.T is { } t) { G.SetSel(t.Id, false); G.Redraw(); } }

    // IInvokeProvider: play
    public void Invoke() => G.Activate(_p.Row);
}

/// <summary>One cell of a track row: name is "Column: value". Virtual (no control), so its bounds read as empty.</summary>
public sealed class CellPeer : AutomationPeer
{
    readonly RowPeer _row; readonly TrackGrid _g; readonly int _id, _col;
    public CellPeer(RowPeer row, TrackGrid g, int id, int col) { _row = row; _g = g; _id = id; _col = col; }
    Field? F => _col < _g.Columns.Count ? _g.Columns[_col].F : null;

    protected override void BringIntoViewCore() { }
    protected override string? GetAcceleratorKeyCore() => null;
    protected override string? GetAccessKeyCore() => null;
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    protected override string? GetAutomationIdCore() => $"track-{_id}-{F?.Id}";
    protected override Rect GetBoundingRectangleCore() => default;
    protected override IReadOnlyList<AutomationPeer> GetOrCreateChildrenCore() => [];
    protected override string GetClassNameCore() => "KitaraTrackCell";
    protected override AutomationPeer? GetLabeledByCore() => null;
    protected override string? GetNameCore() => F is { } f ? $"{f.Caption}: {(f.Kind == FieldKind.Rating ? $"{_g.View.Lib.Tracks[_id].Rating / 2.0:0.#} stars" : f.Text(_g.View.Lib.Tracks[_id]))}" : "";
    protected override AutomationPeer? GetParentCore() => _row;
    protected override bool HasKeyboardFocusCore() => false;
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
    protected override bool IsEnabledCore() => true;
    protected override bool IsKeyboardFocusableCore() => false;
    protected override void SetFocusCore() { }
    protected override bool ShowContextMenuCore() => false;
    protected override bool TrySetParent(AutomationPeer? parent) => false;
}
