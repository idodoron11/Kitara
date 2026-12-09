using Kitara.App.Frame;

namespace Kitara.App.Tests.Frame;

/// <summary>
/// The frame sizes at the Windows UI font's 16 px line (Segoe UI at 12 px, 96 DPI), against the
/// reference frame measured at 1280x800: a 29 px caption bar and a 36 px player bar.
/// </summary>
public sealed class FrameMetricsTests
{
    [Fact]
    public void At_a_16_px_line_the_caption_bar_is_29_px()
    {
        Assert.Equal(29, new FrameMetrics(16).CaptionHeight);
    }

    [Fact]
    public void At_a_16_px_line_the_player_bar_is_36_px()
    {
        Assert.Equal(36, new FrameMetrics(16).PlayerBarHeight);
    }
}
