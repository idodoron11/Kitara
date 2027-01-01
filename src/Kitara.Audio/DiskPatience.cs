namespace Kitara.Audio;

/// <summary>
/// How long one thread waits for disks: each time the same. Once closing has begun, all the waits that are in vain last together no longer than one, however much was asked for before, so a
/// disk that hangs can't add them up. What a disk that works gives in time costs nothing of that.
/// </summary>
/// <param name="each"><see cref="Timeout.InfiniteTimeSpan"/> for as long as it takes, also when closing.</param>
public sealed class DiskPatience(TimeSpan each)
{
    private const long NotClosing = -1;

    private long _left = NotClosing; // ticks, for all waits that are still to come

    public bool IsEndless { get; } = each == Timeout.InfiniteTimeSpan;

    /// <summary>How long each wait is. Tests change it, so that only a disk that is to hang is taken for one, however slow the computer is.</summary>
    internal TimeSpan Each { get; set; } = each;

    /// <summary>For tests: called after each wait with how long it was given and whether the disk answered, on the thread that waited.</summary>
    internal Action<TimeSpan, bool>? Waited { get; set; }

    /// <summary>From here on there is one limit for all waits, one under way included. Any thread may call it.</summary>
    public void BeginToClose() => Interlocked.CompareExchange(ref _left, Each.Ticks, NotClosing);

    /// <summary>What <paramref name="wait"/> says, after at most as long as it is given: false when it was in vain.</summary>
    /// <param name="atMost">When it isn't worth the whole patience.</param>
    public bool Wait(Func<TimeSpan, bool> wait, TimeSpan? atMost = null)
    {
        var left = Interlocked.Read(ref _left);
        var time = atMost is { } most && (IsEndless || most < Each) ? most : Each;
        if (!IsEndless && left != NotClosing && left < time.Ticks) time = new TimeSpan(left);
        var answers = wait(time);
        Waited?.Invoke(time, answers);
        if (answers) return true;
        if (!IsEndless && Interlocked.Read(ref _left) != NotClosing) Interlocked.Add(ref _left, -time.Ticks);
        return false;
    }

    /// <summary>Another one as long, for what has to be waited for whatever was waited before: all its waits that are in vain share one limit.</summary>
    public DiskPatience Anew()
    {
        var anew = new DiskPatience(Each) { Waited = Waited };
        anew.BeginToClose();
        return anew;
    }

    /// <summary>A part of the patience.</summary>
    public TimeSpan Part(int divisor) => IsEndless ? Each : Each / divisor;
}
