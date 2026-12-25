using static Kitara.App.Tests.Snapshots.MainWindowSnapshotTests;

namespace Kitara.App.Tests.Snapshots;

/// <summary>How far a rendered image may be from its baseline.</summary>
public sealed class SnapshotComparisonTests
{
    [Theory]
    [InlineData(100, ChannelTolerance, true)] // every pixel, slightly off
    [InlineData(StrayPixels, StrayChannelTolerance, true)]
    [InlineData(StrayPixels + 1, ChannelTolerance + 1, false)]
    [InlineData(1, StrayChannelTolerance + 1, false)]
    public void A_few_pixels_may_differ_more_than_the_rest_but_not_by_much(int pixels, int difference, bool matches)
    {
        var baseline = new Pixels(10, 10, new byte[400]);
        var actual = new Pixels(10, 10, new byte[400]);
        for (var i = 0; i < pixels; i++) actual.Rgba[i * 4 + 1] = (byte)difference;

        Assert.Equal(matches, Compare(actual, baseline) is null);
        Assert.Equal(matches, Compare(baseline, actual) is null);
    }

    [Fact]
    public void Another_size_never_matches() =>
        Assert.NotNull(Compare(new Pixels(10, 10, new byte[400]), new Pixels(20, 5, new byte[400])));
}
