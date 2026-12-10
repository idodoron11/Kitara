namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Keeps the CPU responsive while the track list scrolls (Track list prototype V2): on Windows a
/// background thread waits on a high-resolution timer every 250 µs for as long as scrolling goes
/// on, so the cores stay out of deep sleep and frames are not late; it stops 300 ms after the last
/// scroll and does nothing while idle. Elsewhere it does nothing (milestone 07 adds the macOS and
/// Linux equivalents).
/// </summary>
internal abstract class ScrollWake
{
    /// <summary>The app's one wake-up timer: Windows's, or one that does nothing.</summary>
    public static ScrollWake Shared { get; } = OperatingSystem.IsWindows() ? new WindowsScrollWake() : new NoScrollWake();

    /// <summary>Whether the timer is waking the CPU now.</summary>
    public abstract bool IsRunning { get; }

    /// <summary>Scrolling happened: wake the CPU for the next 300 ms.</summary>
    public abstract void Poke();

    private sealed class NoScrollWake : ScrollWake
    {
        public override bool IsRunning => false;

        public override void Poke()
        {
        }
    }
}
