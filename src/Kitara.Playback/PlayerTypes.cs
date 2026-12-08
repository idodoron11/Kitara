using Kitara.Audio;

namespace Kitara.Playback;

public enum PlayerState
{
    /// <summary>No file has been opened.</summary>
    NoFile,

    Playing,

    Paused,

    /// <summary>At the start of the file (after stop or the end of the track), or after a failure.</summary>
    Stopped,
}

/// <summary>Why the last open or playback failed.</summary>
/// <param name="Error">The typed error from Audio.</param>
/// <param name="Path">The file it happened with.</param>
/// <param name="Message">A human-readable detail.</param>
public sealed record PlayerError(AudioError Error, string Path, string Message);

/// <summary>An immutable picture of the player at one moment.</summary>
/// <param name="State">What the player is doing.</param>
/// <param name="Path">The open file; null with no file.</param>
/// <param name="Duration">The open file's duration; zero with no file or when the length is unknown.</param>
/// <param name="Position">Where playback is, from frames the output consumed.</param>
/// <param name="LastError">The last failure, until the next successful open; else null.</param>
public sealed record PlayerSnapshot(PlayerState State, string? Path, TimeSpan Duration, TimeSpan Position, PlayerError? LastError)
{
    public static PlayerSnapshot Empty { get; } = new(PlayerState.NoFile, null, TimeSpan.Zero, TimeSpan.Zero, null);
}
