using System.Runtime.Versioning;
using Kitara.App.Controls.TrackList;

namespace Kitara.App.Tests.Controls;

/// <summary>The wake-up timer runs only on Windows, and there only while scrolling.</summary>
public sealed class ScrollWakeTests
{
    [Fact]
    public void Only_windows_gets_a_working_timer()
    {
        Assert.Equal(OperatingSystem.IsWindows(), ScrollWake.Shared.GetType().Name == "WindowsScrollWake");
        if (OperatingSystem.IsWindows()) return;

        ScrollWake.Shared.Poke();
        Assert.False(ScrollWake.Shared.IsRunning);
    }

    [Fact]
    public void On_windows_the_high_resolution_timer_runs_while_poked_and_stops_soon_after()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The high-resolution wake-up timer is Windows-only.");
        else WakesWhilePoked();
    }

    /// <remarks>
    /// The thread runs at the lowest priority, so on a loaded machine (a CI runner, the whole
    /// solution's tests at once) how many wake-ups fit in a given time varies a lot. The test
    /// therefore checks what the requirement needs rather than a rate: while scrolling goes on the
    /// timer keeps running and wakes the thread in under a millisecond (which only the
    /// high-resolution timer does: the default timer's resolution is 1-15.6 ms), and it stops after.
    /// </remarks>
    [SupportedOSPlatform("windows")]
    private static void WakesWhilePoked()
    {
        const int quickWakesNeeded = 50;
        var wake = new WindowsScrollWake();
        Thread.Sleep(50);
        Assert.False(wake.IsRunning);
        Assert.Equal(0, wake.Wakes);

        // Scrolling: a poke every 50 ms, for half a second, then on until the timer has shown it is
        // high-resolution (10 s at most).
        var deadline = DateTime.UtcNow.AddSeconds(10);
        for (var i = 0; i < 10 || wake.QuickWakes < quickWakesNeeded; i++)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{wake.QuickWakes} of {wake.Wakes} wake-ups came within 1 ms in 10 s of scrolling");
            wake.Poke();
            Thread.Sleep(50);
        }

        // Once its thread has run, the timer keeps running for as long as the pokes go on.
        Assert.True(wake.IsRunning, "the timer runs while scrolling goes on");
        WaitUntil(() => !wake.IsRunning, TimeSpan.FromSeconds(2));
        var stopped = wake.Wakes;
        Thread.Sleep(200);
        Assert.Equal(stopped, wake.Wakes);
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the timer did not stop");
            Thread.Sleep(10);
        }
    }
}
