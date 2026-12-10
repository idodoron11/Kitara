using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Windows's <see cref="ScrollWake"/>: one background thread at the lowest priority that, while
/// scrolling, waits on a high-resolution waitable timer (Windows 10 1803 and later) due every
/// 250 µs. It does not raise any priority or spin (both measured worse in Track list prototype V2).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsScrollWake : ScrollWake
{
    /// <summary>How long the timer keeps waking after the last scroll.</summary>
    public const int ActiveMilliseconds = 300;

    private const long DueIn250Microseconds = -2_500; // relative, in 100 ns units
    private const uint CreateWaitableTimerHighResolution = 0x2;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly ManualResetEventSlim go = new();
    private readonly Lock gate = new();
    private Thread? thread;
    private long lastPoke;
    private volatile bool running;
    private long wakes;

    public override bool IsRunning => running;

    /// <summary>How many times the timer has woken the thread, for tests and diagnostics.</summary>
    public long Wakes => Interlocked.Read(ref wakes);

    public override void Poke()
    {
        Volatile.Write(ref lastPoke, Environment.TickCount64);
        if (go.IsSet) return;
        lock (gate)
        {
            thread ??= StartThread();
        }

        go.Set();
    }

    private static bool Active(long lastPoke) => Environment.TickCount64 - lastPoke < ActiveMilliseconds;

    private Thread StartThread()
    {
        var started = new Thread(Run) { IsBackground = true, Name = "kitara-scroll-wake", Priority = ThreadPriority.Lowest };
        started.Start();
        return started;
    }

    private void Run()
    {
        var timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CreateWaitableTimerHighResolution, TimerAllAccess);
        if (timer == IntPtr.Zero) return; // older Windows: no high-resolution timer, nothing to do
        while (true)
        {
            go.Wait();
            running = true;
            while (Active(Volatile.Read(ref lastPoke)))
            {
                var due = DueIn250Microseconds;
                if (!SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) break;
                _ = WaitForSingleObject(timer, Infinite);
                Interlocked.Increment(ref wakes);
            }

            running = false;
            go.Reset();

            // A poke between the last check and the reset must not be lost.
            if (Active(Volatile.Read(ref lastPoke))) go.Set();
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static partial IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint desiredAccess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(
        IntPtr timer, ref long dueTime, int period, IntPtr completionRoutine, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
