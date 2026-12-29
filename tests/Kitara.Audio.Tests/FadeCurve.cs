namespace Kitara.Audio.Tests;

/// <summary>The curve of a long fade out, against numbers worked out by hand.</summary>
internal static class FadeCurve
{
    /// <summary>Checks a fade out from full level, given the gain on each of its frames.</summary>
    public static void AssertFollowed(IReadOnlyList<float> gains)
    {
        for (var i = 1; i < gains.Count; i++) Assert.True(gains[i] <= gains[i - 1], $"the level rose from {gains[i - 1]} to {gains[i]}");
        // 1 - ln(p) / ln(100), for p per cent of the time.
        foreach (var (percent, expected) in new[] { (1, 1.0), (5, 0.6505), (10, 0.5), (25, 0.3010), (50, 0.1505), (75, 0.0625), (100, 0.0) })
            Assert.Equal(expected, gains[(gains.Count * percent / 100) - 1], 0.001);
    }
}
