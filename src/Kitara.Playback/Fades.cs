namespace Kitara.Playback;

/// <summary>How long the player takes to go silent or to come back.</summary>
/// <param name="Pause">Zero, here as elsewhere, is a ramp of 5 ms: at once, but without a click.</param>
/// <param name="Stop">Until silence when playback is stopped.</param>
/// <param name="Resume">Until full level again.</param>
/// <param name="Replace">Until silence when another file is opened while one plays; that one starts then.</param>
internal sealed record Fades(TimeSpan Pause, TimeSpan Stop, TimeSpan Resume, TimeSpan Replace)
{
    /// <summary>Until full level again after a seek while playing.</summary>
    public static readonly TimeSpan Cut = TimeSpan.FromMilliseconds(5);

    public static Fades Smooth { get; } = new(
        Pause: TimeSpan.FromMilliseconds(500),
        Stop: TimeSpan.FromMilliseconds(500),
        Resume: TimeSpan.FromMilliseconds(250),
        Replace: TimeSpan.FromMilliseconds(500));

    public static Fades Short { get; } = new(
        Pause: TimeSpan.Zero,
        Stop: TimeSpan.FromMilliseconds(80),
        Resume: TimeSpan.FromMilliseconds(50),
        Replace: TimeSpan.Zero);
}
