using Kitara.RandomPlayback;

namespace Kitara.Playback.Tests;

/// <summary>What the long run in real time takes for steadily growing memory.</summary>
public sealed class MemoryGrowthTests
{
    private const long Mega = 1 << 20;

    private static readonly TimeSpan Run = TimeSpan.FromHours(8);

    /// <summary>A sample a minute. Each command needs up to 30 MB for a while, which is no leak.</summary>
    private static bool Grows(Func<double, long> privateAt, Func<double, int>? handlesAt = null)
    {
        var random = new Random(1);
        var samples = Enumerable.Range(0, 480).Select(minute => new MemorySample(
            TimeSpan.FromMinutes(minute), 20 * Mega, privateAt(minute / 60.0) + (long)(random.NextDouble() * 30 * Mega), handlesAt?.Invoke(minute / 60.0) ?? 400, 30));
        return MemoryGrowth.Judge([.. samples], Run).Grows!.Value;
    }

    [Fact]
    public void Memory_that_comes_and_goes_does_not_grow() => Assert.False(Grows(_ => 100 * Mega));

    [Fact]
    public void A_leak_of_2_MB_an_hour_is_found() => Assert.True(Grows(hours => (long)((100 + (2 * hours)) * Mega)));

    [Fact]
    public void A_leak_of_6_handles_an_hour_is_found() => Assert.True(Grows(_ => 100 * Mega, hours => 400 + (int)(6 * hours)));

    [Fact]
    public void What_is_taken_in_the_first_hour_does_not_count() => Assert.False(Grows(hours => (long)((100 + (200 * Math.Min(1, hours))) * Mega)));

    [Fact]
    public void One_step_up_after_which_it_stays_the_same_is_no_steady_growth() => Assert.False(Grows(hours => (hours < 3 ? 100 : 140) * Mega));

    [Fact]
    public void Of_too_short_a_run_only_the_values_are_told()
    {
        var (text, grows) = MemoryGrowth.Judge([.. Enumerable.Range(0, 60).Select(minute => new MemorySample(TimeSpan.FromMinutes(minute), 0, minute * Mega, 0, 0))], TimeSpan.FromMinutes(60));
        Assert.Null(grows);
        Assert.Contains("private bytes, MB: 15, 27, 38, 49; +60", text);
    }

    [Fact]
    public void Many_samples_do_not_make_a_short_run_long_enough() =>
        Assert.Null(MemoryGrowth.Judge([.. Enumerable.Range(0, 720).Select(sample => new MemorySample(TimeSpan.FromSeconds(sample * 5), 0, sample * Mega, 0, 0))], TimeSpan.FromMinutes(60)).Grows);
}
