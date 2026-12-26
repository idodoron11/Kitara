using Avalonia;
using Avalonia.Controls;
using Kitara.App.Controls.TrackList;

namespace Kitara.App.Features.PlayingTracks;

/// <summary>
/// The Playing Tracks <b>Panel</b>, over a <see cref="PlayingTracksViewModel"/>. It needs nothing of the
/// window or <b>Region</b> it is in.
/// </summary>
public sealed partial class PlayingTracksPanel : UserControl
{
    public PlayingTracksPanel()
    {
        InitializeComponent();
        Rows.UserSelected += (_, _) => (DataContext as PlayingTracksViewModel)?.OnUserSelected();
    }

    /// <summary>What the rows poke while they scroll.</summary>
    internal IScrollWake Wake
    {
        get => Rows.Wake;
        set => Rows.Wake = value;
    }

    /// <summary>Where a menu asked for by key opens, in this control's coordinates.</summary>
    internal Rect MenuAnchor => Rows.MenuAnchor.Translate(Rows.TranslatePoint(default, this) ?? default);

    /// <summary>Brings the playing <b>Entry</b>'s row into view.</summary>
    public void ScrollToPlaying() => Rows.ScrollToPlaying();
}
