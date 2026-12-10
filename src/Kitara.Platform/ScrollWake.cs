using Kitara.Platform.Windows;

namespace Kitara.Platform;

/// <summary>
/// Keeps the CPU responsive while a list scrolls (Track list prototype V2): on Windows a
/// background thread waits on a high-resolution timer every 250 µs for as long as scrolling goes
/// on, so the cores stay out of deep sleep and frames are not late; it stops
/// <see cref="ActiveTime"/> after the last <see cref="Poke"/> and does nothing while idle.
/// Elsewhere it does nothing (milestone 07 adds the macOS and Linux equivalents).
/// </summary>
public abstract class ScrollWake
{
    /// <summary>How long the CPU is kept awake after the last poke.</summary>
    public static readonly TimeSpan ActiveTime = TimeSpan.FromMilliseconds(300);

    /// <summary>Whether the timer is waking the CPU now.</summary>
    public abstract bool IsRunning { get; }

    /// <summary>The running OS's wake-up timer: Windows's, or one that does nothing.</summary>
    public static ScrollWake ForCurrentOs() =>
        OperatingSystem.IsWindows() ? new WindowsScrollWake() : new NoScrollWake();

    /// <summary>Scrolling happened: keep the CPU awake for the next <see cref="ActiveTime"/>.</summary>
    public abstract void Poke();

    private sealed class NoScrollWake : ScrollWake
    {
        public override bool IsRunning => false;

        public override void Poke()
        {
        }
    }
}
