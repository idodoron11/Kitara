using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>
/// A player without audio: every file that is there plays for 100 s, and only the test moves time, ends
/// a file or has it fail. What it does is done, and raised, before the call returns. As the real one, it
/// waits at the end of a file while the next one is held.
/// </summary>
public sealed class ScriptedPlayer : IPlayer
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(100);

    private int _opens, _joins;
    private string? _next;
    private Crossfade? _crossfade; // how it follows
    private volatile bool _isNextHeld;
    private bool _waitsAtEnd; // the file has ended, but the next one was held

    public PlayerSnapshot Current { get; private set; } = PlayerSnapshot.Empty;

    public event EventHandler<PlayerSnapshot>? Changed;

    /// <summary>The next file starts by itself: its path and how it overlaps, before anything is raised about it.</summary>
    public event Action<string, Crossfade?>? Joining;

    /// <summary>How the next file overlaps the open one; null for not at all, or when there is none.</summary>
    public Crossfade? NextOverlaps => _next is null ? null : _crossfade;

    public string? Next => _next;

    /// <summary>The equaliser given with the open file, and with the next one.</summary>
    public IFileEqualiser? Equaliser { get; private set; }

    public IFileEqualiser? NextEqualiser { get; private set; }

    /// <summary>There is a next file, and it is kept from starting.</summary>
    public bool IsNextHeld => _isNextHeld;

    /// <summary>Has the playing file end as the next one is held: just before that, or just after it. Until <see cref="EndNoMore"/>, and once.</summary>
    public void EndAtHold(bool after) => _endsAtHold = after ? EndsAtHold.After : EndsAtHold.Before;

    /// <summary>Takes back an <see cref="EndAtHold"/> that nothing led to.</summary>
    public void EndNoMore() => _endsAtHold = EndsAtHold.Never;

    private enum EndsAtHold { Never, Before, After }

    private EndsAtHold _endsAtHold;

    /// <summary>What <see cref="OpenAsync"/> throws, instead of opening the file.</summary>
    public Exception? OpenThrows { get; set; }

    /// <summary>A file is opened while another plays: its path and how it overlaps that one, before anything is raised about it.</summary>
    public event Action<string, Crossfade?>? Replacing;

    public Task<PlayerSnapshot> OpenAsync(string path, Crossfade? crossfade, IFileEqualiser? equaliser)
    {
        if (OpenThrows is { } fault) return Task.FromException<PlayerSnapshot>(fault);
        if (Current.State == PlayerState.Playing) Replacing?.Invoke(path, crossfade);
        Equaliser = equaliser;
        return Open(new PlayerSnapshot(PlayerState.Playing, path, Length, TimeSpan.Zero, null));
    }

    public Task<PlayerSnapshot> OpenPausedAsync(string path, TimeSpan position, IFileEqualiser? equaliser)
    {
        Equaliser = equaliser;
        return Open(new PlayerSnapshot(PlayerState.Paused, path, Length, position, null));
    }

    private Task<PlayerSnapshot> Open(PlayerSnapshot opened)
    {
        _opens++;
        _next = null;
        _isNextHeld = _waitsAtEnd = false;
        Raise(opened);
        return Task.FromResult(Current);
    }

    public void Play()
    {
        if (Current.State != PlayerState.Paused) return;
        Raise(Current with { State = PlayerState.Playing });
        GoOnAtEnd();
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
        if (!Current.IsPlayingOrPaused) return;
        _waitsAtEnd = false;
        Raise(Current with { Position = position });
    }

    public Task<PlayerError?> PrepareNextAsync(string path, Crossfade? crossfade, IFileEqualiser? equaliser)
    {
        NextEqualiser = equaliser;
        (_next, _crossfade, _isNextHeld) = (Current.IsPlayingOrPaused ? path : null, crossfade, false);
        GoOnAtEnd();
        return Task.FromResult<PlayerError?>(null);
    }

    public Task<PlayerSnapshot> HoldNextAsync()
    {
        var ends = _endsAtHold;
        _endsAtHold = EndsAtHold.Never;
        if (ends == EndsAtHold.Before) End();
        _isNextHeld = _next is not null;
        if (ends == EndsAtHold.After) End();
        return Task.FromResult(Current);
    }

    public void LetNextStart(Crossfade? crossfade)
    {
        _crossfade = crossfade;
        _isNextHeld = false;
        GoOnAtEnd();
    }

    public void DiscardNext()
    {
        _next = null;
        _isNextHeld = false;
        GoOnAtEnd();
    }

    /// <summary>What was waited for at the end of the file is known.</summary>
    private void GoOnAtEnd()
    {
        if (_waitsAtEnd && !_isNextHeld) End();
    }

    public void SetVolume(double gain) { }

    public void UpdateEqualiser() { } // a file has the curve that its equaliser gives when it is asked

    public void SetSmoothFades(bool on) { }

    /// <summary>The device chosen last.</summary>
    public AudioDevice? OutputDevice { get; private set; }

    /// <summary>The name of the chosen device when it is missing: what plays from now on plays on the default one.</summary>
    public string? MissingDevice { get; set; }

    public void SetBufferLength(TimeSpan length) { }

    public void BeginToClose() { }

    public void SetOutputDevice(AudioDevice? device, bool isExclusive, FixedRate? fixedRate) => OutputDevice = device;

    /// <summary>The playing file reaches its end: the next one starts, if there is one and it is not held.</summary>
    public void End()
    {
        if (Current.State != PlayerState.Playing) return;
        if (_next is not { } next)
        {
            Raise(Current with { State = PlayerState.Stopped, Position = TimeSpan.Zero, HasEnded = true });
        }
        else if (_isNextHeld)
        {
            _waitsAtEnd = true;
        }
        else
        {
            Joining?.Invoke(next, _crossfade);
            _joins++;
            Equaliser = NextEqualiser;
            Open(new PlayerSnapshot(PlayerState.Playing, next, Length, TimeSpan.Zero, null));
        }
    }

    /// <summary>The open file, or with an error of the output that one, fails while it plays.</summary>
    public void Break(AudioError error = AudioError.CorruptFile) =>
        Raise(new PlayerSnapshot(PlayerState.Stopped, Current.Path, TimeSpan.Zero, TimeSpan.Zero, new PlayerError(error, Current.Path!, "broke")));

    public void Dispose() { }

    private void Raise(PlayerSnapshot snapshot)
    {
        if (!snapshot.IsPlayingOrPaused)
        {
            _next = null;
            _isNextHeld = _waitsAtEnd = false;
        }

        Current = snapshot with { OpenId = _opens, JoinCount = _joins, MissingDevice = snapshot.IsPlayingOrPaused ? MissingDevice : null };
        Changed?.Invoke(this, Current);
    }
}
