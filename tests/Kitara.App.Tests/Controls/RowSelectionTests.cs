using Kitara.App.Controls.TrackList;
using Kitara.Library;

namespace Kitara.App.Tests.Controls;

/// <summary>The track list's selection: a set of Tracks plus a select-all flag.</summary>
public sealed class RowSelectionTests
{
    private static readonly TrackId One = new(1), Two = new(2), Three = new(3);

    [Fact]
    public void Selecting_one_track_drops_the_rest()
    {
        var selection = new RowSelection<TrackId>();
        selection.SelectOnly(One);
        selection.SelectOnly(Two);

        Assert.False(selection.Contains(One));
        Assert.True(selection.Contains(Two));
    }

    [Fact]
    public void Select_all_selects_every_track_and_a_toggle_takes_one_out_and_back()
    {
        var selection = new RowSelection<TrackId>();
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
        var selection = new RowSelection<TrackId>();
        selection.SelectAll();
        selection.Clear();

        Assert.False(selection.Contains(One));
        selection.Toggle(One);
        Assert.True(selection.Contains(One));
    }

    [Fact]
    public void Selecting_a_range_replaces_the_selection_and_adding_a_range_keeps_it()
    {
        var selection = new RowSelection<TrackId>();
        selection.SelectOnly(One);
        selection.SelectRange([Two, Three], add: false);
        Assert.Equal([false, true, true], [selection.Contains(One), selection.Contains(Two), selection.Contains(Three)]);

        selection.SelectOnly(One);
        selection.SelectRange([Three], add: true);
        Assert.Equal([true, false, true], [selection.Contains(One), selection.Contains(Two), selection.Contains(Three)]);
    }

    [Fact]
    public void Adding_a_range_after_select_all_takes_excluded_tracks_back_in()
    {
        var selection = new RowSelection<TrackId>();
        selection.SelectAll();
        selection.Toggle(Two);
        selection.SelectRange([Two], add: true);

        Assert.True(selection.Contains(Two));
    }
}
