using System.Diagnostics.CodeAnalysis;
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
public sealed record PlayerError(AudioError Error, string Path, string Message)
{
    /// <summary>The output failed, not the file: another file would fail the same way.</summary>
    public bool IsOfOutput => Error is AudioError.NoOutputDevice or AudioError.DeviceLost or AudioError.OutputFailed;
}

/// <summary>Why the player is paused without an output: there was none any more, or none that could be opened for a file that was paused. Each time is another object.</summary>
/// <param name="Device">The name of the chosen output device, which was lost or could not be opened; null when that isn't it, and no device could be opened.</param>
/// <param name="IsThere">The chosen device is still there, but could not be opened: another program can have it for itself, for example.</param>
public sealed record OutputLoss(string? Device, bool IsThere = false);

/// <summary>Why the chosen output device plays in shared mode although <b>exclusive mode</b> is chosen.</summary>
/// <param name="Device">Its name.</param>
/// <param name="Why">What kept it from being opened exclusively.</param>
public sealed record SharedFallback(string Device, ExclusiveDenial Why);

/// <summary>An immutable picture of the player at one moment.</summary>
/// <param name="State">What the player is doing.</param>
/// <param name="Path">The open file; null with no file.</param>
/// <param name="Duration">The open file's duration; zero with no file or when the length is unknown.</param>
/// <param name="Position">Where playback is, from frames the output consumed.</param>
/// <param name="LastError">The last failure, until the next successful open; else null.</param>
public sealed record PlayerSnapshot(PlayerState State, string? Path, TimeSpan Duration, TimeSpan Position, PlayerError? LastError)
{
    public static PlayerSnapshot Empty { get; } = new(PlayerState.NoFile, null, TimeSpan.Zero, TimeSpan.Zero, null);

    /// <summary>
    /// Which open this belongs to: the player counts its opens, so a snapshot of an earlier open
    /// (even of the same file) has a lower number. The next file starting by itself counts as one too, and so
    /// does the same file opened again because the output was lost.
    /// </summary>
    public int OpenId { get; init; }

    /// <summary>How many files have started by themselves so far (<see cref="IPlayer.PrepareNextAsync"/>).</summary>
    public int JoinCount { get; init; }

    /// <summary>
    /// The name of the chosen output device (<see cref="IPlayer.SetOutputDevice"/>) when it was not there as playback started, so that the default
    /// one plays. It stays until the player stops, also while paused; null when what is chosen plays.
    /// </summary>
    public string? MissingDevice { get; init; }

    /// <summary>
    /// Set when the chosen output device could not be opened exclusively as playback started, or when the device had to be opened again during it, so that it plays in
    /// shared mode. It stays until the player stops, also while paused; null when it plays as chosen.
    /// </summary>
    public SharedFallback? SharedFallback { get; init; }

    /// <summary>Why the player is paused without an output, for as long as it stays paused or until another output device is chosen; else null.</summary>
    public OutputLoss? OutputLoss { get; init; }

    /// <summary>How often another output device or mode was chosen so far: what a snapshot with another number says about the device is about another choice.</summary>
    public int OutputChoice { get; init; }

    /// <summary>Whether the player stopped because the file played to its end, not because it was told to stop or failed.</summary>
    public bool HasEnded { get; init; }

    /// <summary>A file is open, or stopped and ready to play again (not one that failed).</summary>
    [MemberNotNullWhen(true, nameof(Path))]
    public bool HasPlayableFile => Path is not null && LastError is null;

    /// <summary>Playing or paused: the engine holds the file open.</summary>
    public bool IsPlayingOrPaused => State is PlayerState.Playing or PlayerState.Paused;
}
