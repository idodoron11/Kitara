using Kitara.App.Controls.TrackList;
using Kitara.Library;

namespace Kitara.App.Tests.Controls;

/// <summary>The track list's selection: a set of Tracks plus a select-all flag.</summary>
public sealed class TrackSelectionTests
{
    private static readonly TrackId One = new(1), Two = new(2), Three = new(3);

    [Fact]
    public void Selecting_one_track_drops_the_rest()
    {
        var selection = new TrackSelection();
        selection.SelectOnly(One);
        selection.SelectOnly(Two);

        Assert.False(selection.Contains(One));
        Assert.True(selection.Contains(Two));
    }

    [Fact]
    public void Select_all_selects_every_track_and_a_toggle_takes_one_out_and_back()
    {
        var selection = new TrackSelection();
        selection.SelectAll();
        Assert.True(selection.Contains(One) && selection.Contains(Three) && selection.Contains(new TrackId(long.MaxValue)));

        selection.Toggle(Two);
        Assert.False(selection.Contains(Two));
        Assert.True(selection.Contains(One));

        selection.Toggle(Two);
        Assert.True(selection.Contains(Two));
    }

    [Fact]
    public void Clear_selects_nothing_even_after_select_all()
    {
        var selection = new TrackSelection();
        selection.SelectAll();
        selection.Clear();

        Assert.False(selection.Contains(One));
        selection.Toggle(One);
        Assert.True(selection.Contains(One));
    }
}
