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
    public void On_windows_the_timer_wakes_often_while_poked_and_stops_soon_after()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The high-resolution wake-up timer is Windows-only.");
        else WakesWhilePoked();
    }

    [SupportedOSPlatform("windows")]
    private static void WakesWhilePoked()
    {
        var wake = new WindowsScrollWake();
        Thread.Sleep(50);
        Assert.False(wake.IsRunning);
        Assert.Equal(0, wake.Wakes);

        // Scrolling for half a second: a poke every 50 ms.
        for (var i = 0; i < 10; i++)
        {
            wake.Poke();
            Thread.Sleep(50);
        }

        Assert.True(wake.IsRunning);
        Assert.True(wake.Wakes > 200, $"{wake.Wakes} wake-ups in half a second of scrolling");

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
