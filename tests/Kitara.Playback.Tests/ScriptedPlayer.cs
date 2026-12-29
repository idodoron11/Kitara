using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>
/// A player without audio: every file that is there plays for 100 s, and only the test moves time, ends
/// a file or has it fail. What it does is done, and raised, before the call returns.
/// </summary>
public sealed class ScriptedPlayer : IPlayer
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(100);

    private int _opens;

    public PlayerSnapshot Current { get; private set; } = PlayerSnapshot.Empty;

    public event EventHandler<PlayerSnapshot>? Changed;

    public Task<PlayerSnapshot> OpenAsync(string path) => Open(new PlayerSnapshot(PlayerState.Playing, path, Length, TimeSpan.Zero, null));

    public Task<PlayerSnapshot> OpenPausedAsync(string path, TimeSpan position) => Open(new PlayerSnapshot(PlayerState.Paused, path, Length, position, null));

    private Task<PlayerSnapshot> Open(PlayerSnapshot opened)
    {
        _opens++;
        Raise(opened);
        return Task.FromResult(Current);
    }

    public void Play()
    {
        if (Current.State == PlayerState.Paused) Raise(Current with { State = PlayerState.Playing });
    }

    public void Pause()
    {
        if (Current.State == PlayerState.Playing) Raise(Current with { State = PlayerState.Paused });
    }

    public void TogglePlayPause()
    {
        if (Current.State == PlayerState.Playing) Pause();
        else Play();
    }

    public void Stop()
    {
        if (Current.IsPlayingOrPaused) Raise(Current with { State = PlayerState.Stopped, Position = TimeSpan.Zero });
    }

    public void Seek(TimeSpan position)
    {
        if (Current.IsPlayingOrPaused) Raise(Current with { Position = position });
    }

    public void SetVolume(double gain) { }

    public void SetSmoothFades(bool on) { }

    /// <summary>The playing file reaches its end.</summary>
    public void End()
    {
        if (Current.State == PlayerState.Playing) Raise(Current with { State = PlayerState.Stopped, Position = TimeSpan.Zero, HasEnded = true });
    }

    /// <summary>The open file, or with an error of the output that one, fails while it plays.</summary>
    public void Break(AudioError error = AudioError.CorruptFile) =>
        Raise(new PlayerSnapshot(PlayerState.Stopped, Current.Path, TimeSpan.Zero, TimeSpan.Zero, new PlayerError(error, Current.Path!, "broke")));

    public void Dispose() { }

    private void Raise(PlayerSnapshot snapshot)
    {
        Current = snapshot with { OpenId = _opens };
        Changed?.Invoke(this, Current);
    }
}
