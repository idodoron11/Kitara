namespace Kitara.Audio.Tests;

/// <summary>What an equaliser curve is as a value: its shape with another number of bands, and when two are the same.</summary>
public sealed class EqualiserCurveTests
{
    [Fact]
    public void With_fifteen_bands_the_gains_lie_on_straight_lines_over_the_octaves_between_the_ten()
    {
        // Only 62.5 Hz is raised. 49.2 Hz is 0.655 of an octave above 31.25 Hz; 77.5 and 122 Hz are 0.310 and 0.965 above 62.5 Hz.
        var curve = new EqualiserCurve(-3, 0, 6, 0, 0, 0, 0, 0, 0, 0, 8).WithBands(15);

        Assert.Equal(-3, curve.PreAmp);
        Assert.Equal([0, 3.9, 4.1, 0.2, 0, 0, 0, 0, 0, 0, 0, 0], curve.Gains.Take(12));
        Assert.Equal(4.2, curve.Gains[13]); // 11,468.3 Hz is 0.520 of an octave above 8 kHz
        Assert.Equal(8, curve.Gains[14]); // above the highest of the ten, its gain goes on
    }

    [Fact]
    public void With_ten_bands_again_the_shape_is_kept()
    {
        // A slope of 1.5 dB an octave, which both numbers of bands can show.
        var slope = new EqualiserCurve(0, -6.8, -5.3, -3.8, -2.3, -0.8, 0.7, 2.2, 3.7, 5.2, 6.7);

        var again = slope.WithBands(15).WithBands(10);

        Assert.All(slope.Gains.Zip(again.Gains).SkipLast(1), pair => Assert.Equal(pair.First, pair.Second, 0.15));
        Assert.Equal(6.5, again.Gains[^1]); // between 11,468.3 Hz and the band above 16 kHz, which has only 16 kHz's 6.7
    }

    [Theory]
    [InlineData(10, 15)]
    [InlineData(15, 10)]
    public void A_flat_curve_stays_exactly_flat_and_an_extreme_one_in_range(int from, int to)
    {
        Assert.All(new EqualiserCurve(0, new double[from]).WithBands(to).Gains, gain => Assert.Equal(0, gain));

        var extreme = new EqualiserCurve(15, [.. Enumerable.Range(0, from).Select(i => i % 2 == 0 ? 15.0 : -15)]).WithBands(to);
        Assert.Equal(to, extreme.Gains.Count);
        Assert.All(extreme.Gains, gain => Assert.InRange(gain, -15, 15));
    }

    [Fact]
    public void With_the_bands_it_has_it_is_the_same_also_with_finer_gains()
    {
        var curve = new EqualiserCurve(0, 1.25, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Assert.Same(curve, curve.WithBands(10));
        Assert.Throws<ArgumentException>(() => curve.WithBands(12));
    }

    [Fact]
    public void Curves_with_the_same_gains_are_equal()
    {
        var one = new EqualiserCurve(1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        var same = new EqualiserCurve(1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(one, new EqualiserCurve(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10));
        Assert.NotEqual(one, new EqualiserCurve(1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 11));
        Assert.NotEqual(EqualiserCurve.Flat, new EqualiserCurve(0, new double[15]));
    }
}
