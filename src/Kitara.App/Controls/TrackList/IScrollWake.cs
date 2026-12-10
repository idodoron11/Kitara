namespace Kitara.App.Controls.TrackList;

/// <summary>
/// What the track list tells that it is scrolling, so the CPU is kept responsive while it does
/// (on Windows, Platform's high-resolution wake-up timer; given by the composition root).
/// </summary>
public interface IScrollWake
{
    /// <summary>Scrolling happened (wheel, scroll bar, key move): keep the CPU awake for a moment.</summary>
    void Poke();

    /// <summary>A wake that does nothing: the track list's default until one is given.</summary>
    public static IScrollWake None { get; } = new NoScrollWake();

    private sealed class NoScrollWake : IScrollWake
    {
        public void Poke()
        {
        }
    }
}
