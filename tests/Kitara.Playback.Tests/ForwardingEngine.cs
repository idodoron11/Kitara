using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>The real engine, which stays the test's to dispose. A test derives from it to change one thing.</summary>
internal abstract class ForwardingEngine(IAudioEngine inner) : IAudioEngine
{
    public virtual AudioOpenResult Open(string path, IFileEqualiser? equaliser) => inner.Open(path, equaliser);

    public virtual AudioOpenResult Prepare(string path, IFileEqualiser? equaliser) => inner.Prepare(path, equaliser);

    public virtual AudioOpenResult FinishOpening() => inner.FinishOpening();

    public virtual Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser) => inner.PrepareNextAsync(path, equaliser);

    /// <summary>How often a prepared file was let start by itself.</summary>
    public int Lets => Volatile.Read(ref _lets);

    private int _lets;

    public virtual void JoinPrepared(Crossfade? crossfade)
    {
        inner.JoinPrepared(crossfade);
        Interlocked.Increment(ref _lets);
    }

    public virtual bool HoldJoin() => inner.HoldJoin();

    public bool HasJoined => inner.HasJoined;

    public virtual AudioFileInfo? FollowJoin() => inner.FollowJoin();

    public virtual void DropPrepared() => inner.DropPrepared();

    public virtual Task EndCrossfadeAsync() => inner.EndCrossfadeAsync();

    public virtual bool IsHeldUp => inner.IsHeldUp;

    public virtual bool IsCrossfadeHeldUp => inner.IsCrossfadeHeldUp;

    public virtual void CrossfadeToPrepared(Crossfade crossfade) => inner.CrossfadeToPrepared(crossfade);

    public void PrepareSeek(TimeSpan position) => inner.PrepareSeek(position);

    public virtual bool CanJoinPrepared => inner.CanJoinPrepared;

    public AudioError SwitchToPrepared() => inner.SwitchToPrepared();

    public virtual AudioError Play(TimeSpan fadeIn) => inner.Play(fadeIn);

    public virtual void FadeOut(TimeSpan length) => inner.FadeOut(length);

    public bool IsFadedOut => inner.IsFadedOut;

    public AudioError Pause() => inner.Pause();

    public void Seek(TimeSpan position) => inner.Seek(position);

    public AudioDevice? OutputDevice { get => inner.OutputDevice; set => inner.OutputDevice = value; }

    public bool OutputIsExclusive { get => inner.OutputIsExclusive; set => inner.OutputIsExclusive = value; }

    public FixedRate? FixedRate { get => inner.FixedRate; set => inner.FixedRate = value; }

    public TimeSpan BufferLength { get => inner.BufferLength; set => inner.BufferLength = value; }

    public bool NeedsOtherRate => inner.NeedsOtherRate;

    public AudioDevice? MissingDevice => inner.MissingDevice;

    public ExclusiveDenial? ExclusiveDenial => inner.ExclusiveDenial;

    public void TryExclusiveAgain() => inner.TryExclusiveAgain();

    public void BeginToClose() => inner.BeginToClose();

    public void StopWaiting() => inner.StopWaiting();

    /// <summary>How often the engine has gone on with another device, or found nothing open.</summary>
    public int Moves => Volatile.Read(ref _moves);

    private int _moves;

    /// <summary>Runs before the output is opened again, on the player's thread.</summary>
    public Action? Reopening { get; set; }

    public AudioError ReopenOutput()
    {
        Reopening?.Invoke();
        var error = inner.ReopenOutput();
        Interlocked.Increment(ref _moves);
        return error;
    }

    public bool HasDefaultDeviceMoved => inner.HasDefaultDeviceMoved;

    public bool HasMissingDeviceReturned => inner.HasMissingDeviceReturned;

    public virtual bool HasOutputFailed => inner.HasOutputFailed;

    public bool IsOutputDeviceGone => inner.IsOutputDeviceGone;

    public long OutputTicks => inner.OutputTicks;

    public event EventHandler? DefaultDeviceChanged { add => inner.DefaultDeviceChanged += value; remove => inner.DefaultDeviceChanged -= value; }

    public void SetVolume(double gain) => inner.SetVolume(gain);

    public void UpdateEqualiser() => inner.UpdateEqualiser();

    public virtual void Close() => inner.Close();

    public TimeSpan Position => inner.Position;

    public bool HasEnded => inner.HasEnded;

    public event EventHandler? Ended { add => inner.Ended += value; remove => inner.Ended -= value; }

    public event EventHandler? Joined { add => inner.Joined += value; remove => inner.Joined -= value; }

    public event EventHandler? FadedOut { add => inner.FadedOut += value; remove => inner.FadedOut -= value; }

    public virtual event EventHandler<AudioFailedEventArgs>? Failed { add => inner.Failed += value; remove => inner.Failed -= value; }

    public virtual event EventHandler<AudioFileInfo>? DurationChanged { add => inner.DurationChanged += value; remove => inner.DurationChanged -= value; }

    public void Dispose() { }
}

/// <summary>Reports a failure when told to, as the engine does for a file damaged further on or a lost device.</summary>
internal sealed class BreakingEngine(IAudioEngine inner) : ForwardingEngine(inner)
{
    private EventHandler<AudioFailedEventArgs>? _broke;
    private volatile bool _isBroken;

    public override event EventHandler<AudioFailedEventArgs>? Failed
    {
        add
        {
            _broke += value;
            base.Failed += value;
        }

        remove
        {
            _broke -= value;
            base.Failed -= value;
        }
    }

    public override bool HasOutputFailed => _isBroken || base.HasOutputFailed;

    /// <summary>Runs just before the player's thread makes the file that has started the open one.</summary>
    public Action? Following { get; set; }

    public override AudioFileInfo? FollowJoin()
    {
        Following?.Invoke();
        return base.FollowJoin();
    }

    /// <summary>Runs just after a fade out was asked for, on the player's thread.</summary>
    public Action? FadingOut { get; set; }

    public override void FadeOut(TimeSpan length)
    {
        base.FadeOut(length);
        FadingOut?.Invoke();
    }

    /// <summary>Reports that a file failed, which has nothing to do with the output.</summary>
    public void BreakFile(string path) => _broke?.Invoke(this, new AudioFailedEventArgs(AudioError.CorruptFile, "broke", path));

    private volatile bool _failsToPlayOnce;

    /// <summary>The next time that the output is to start, it doesn't.</summary>
    public bool FailsToPlayOnce { set => _failsToPlayOnce = value; }

    public override AudioError Play(TimeSpan fadeIn)
    {
        if (!_failsToPlayOnce) return base.Play(fadeIn);
        _failsToPlayOnce = false;
        return AudioError.OutputFailed;
    }

    public void Break(AudioError error)
    {
        _isBroken = true; // for good: only the output that it broke reports it
        _broke?.Invoke(this, new AudioFailedEventArgs(error, "broke"));
    }

    /// <summary>Breaks again whenever it goes on with an output opened anew, until <paramref name="isOver"/>.</summary>
    public void BreakUntil(AudioError error, Func<bool> isOver)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        do
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out while it breaks again and again");
            Break(error);
        }
        while (!SpinWait.SpinUntil(isOver, TimeSpan.FromMilliseconds(20)));
    }
}
