using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kitara.RandomPlayback;

/// <summary>
/// Keeps Windows from going to sleep by itself, until it is disposed or the process ends. No power setting changes, the screen may still turn off, and the user can still put the computer
/// to sleep. On battery, Windows drops such a request 5 minutes after its own time limit for sleep on computers with Modern Standby, so there the computer has to be plugged in.
/// </summary>
internal sealed partial class StaysAwake : IDisposable
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    private readonly ManualResetEventSlim _isOver = new();
    private readonly Thread? _thread;

    public StaysAwake()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var asked = new ManualResetEventSlim();
        // The request is the thread's that makes it, and ends with it.
        _thread = new Thread(() =>
        {
            if (OperatingSystem.IsWindows()) IsGranted = SetThreadExecutionState(Continuous | SystemRequired) != 0;
            asked.Set();
            _isOver.Wait();
            if (OperatingSystem.IsWindows()) SetThreadExecutionState(Continuous);
        }) { IsBackground = true, Name = "stays-awake" };
        _thread.Start();
        asked.Wait();
    }

    /// <summary>False on a system other than Windows, where nothing is asked for.</summary>
    public bool IsGranted { get; private set; }

    public void Dispose()
    {
        _isOver.Set();
        _thread?.Join();
        _isOver.Dispose();
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
