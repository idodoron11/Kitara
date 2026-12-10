namespace Kitara.Platform.Tests;

/// <summary>
/// The running OS's wake-up timer, through its public interface: on Windows it runs while poked
/// and stops soon after the pokes stop; elsewhere it never runs (milestone 07 adds those OSes).
/// </summary>
/// <remarks>
/// The timer's thread runs at the lowest priority, so on a loaded machine (a CI runner, the whole
/// solution's tests at once) it may start late: the waits are long and nothing counts a rate.
/// </remarks>
public sealed class ScrollWakeTests
{
    private static readonly TimeSpan PokeEvery = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void On_windows_the_timer_runs_while_poked_and_stops_soon_after()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The wake-up timer works on Windows only in milestone 02.");
        var wake = ScrollWake.ForCurrentOs();
        Assert.False(wake.IsRunning, "idle before any poke");

        // Scrolling: a poke every 50 ms until the timer runs (10 s at most), then on for half a second.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!wake.IsRunning)
        {
            Assert.True(DateTime.UtcNow < deadline, "the timer did not start in 10 s of scrolling");
            wake.Poke();
            Thread.Sleep(PokeEvery);
        }

        for (var i = 0; i < 10; i++)
        {
            wake.Poke();
            Thread.Sleep(PokeEvery);
            Assert.True(wake.IsRunning, "the timer keeps running while scrolling goes on");
        }

        // Scrolling stops: the timer stops by itself, and stays stopped.
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (wake.IsRunning)
        {
            Assert.True(DateTime.UtcNow < deadline, "the timer did not stop in 10 s after the last poke");
            Thread.Sleep(10);
        }

        Thread.Sleep(ScrollWake.ActiveTime * 2);
        Assert.False(wake.IsRunning, "the timer stays stopped without pokes");
    }

    [Fact]
    public void Elsewhere_the_timer_never_runs()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Windows has a working wake-up timer.");
        var wake = ScrollWake.ForCurrentOs();

        for (var i = 0; i < 5; i++)
        {
            wake.Poke();
            Thread.Sleep(PokeEvery);
            Assert.False(wake.IsRunning);
        }
    }
}
