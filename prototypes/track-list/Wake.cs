// PROTOTYPE (session 5): levers against slow wake-ups of an otherwise idle process. Each is a flag, so one binary serves A/B runs.
//   --hiqos       declare the process, the UI thread and the render thread High QoS (power-throttling opt-out, timer resolution honoured)
//   --prio        UI, render and frame-tick threads above normal priority (Chromium's choice for presentation threads)
//   --mmcss       UI and render threads join the MMCSS "Games" task
//   --spinscroll  a lowest-priority busy thread that spins only while the list scrolls (300 ms after the last scroll or key), else sleeps
//   --tick US     no spinning: while the list scrolls, a thread per allowed core wakes every US microseconds (--tickone: one thread)
// Session 3's --spin (Program.cs) spins all the time and is the reference.
using System.Runtime.InteropServices;

namespace KitaraProto;

static class Wake
{
    static readonly string[] A = Environment.GetCommandLineArgs();
    public static readonly bool HiQos = A.Contains("--hiqos"), Prio = A.Contains("--prio"), Mmcss = A.Contains("--mmcss"), SpinScroll = A.Contains("--spinscroll");
    public static string Flags => string.Join(" ", A.Select((a, i) => a == "--tick" ? $"--tick {A[i + 1]}" : a).Where(a => a.StartsWith("--tick ") || a is "--tickone" or "--hiqos" or "--prio" or "--mmcss" or "--spinscroll" or "--spin" or "--rtprio"));
    public static readonly List<string> Log = [];

    [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int cls, ref Throttle s, int size);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetThreadInformation(IntPtr h, int cls, ref Throttle s, int size);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetThreadPriority(IntPtr h, int prio);
    [DllImport("kernel32")] static extern int GetThreadPriority(IntPtr h);
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32")] static extern int GetThreadDescription(IntPtr h, out IntPtr desc);
    [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr p);
    [DllImport("avrt", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);

    const int ProcessPowerThrottling = 4, ThreadPowerThrottling = 3, AboveNormal = 1;
    const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;
    const uint THREAD_SET_INFORMATION = 0x20, THREAD_QUERY_LIMITED_INFORMATION = 0x800;

    /// <summary>At start, on the UI thread.</summary>
    public static void Start()
    {
        if (!OperatingSystem.IsWindows()) return;   // every lever is Windows-only
        if (HiQos)
        {
            var s = new Throttle { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = 0 };
            Log.Add($"process High QoS: {SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref s, Marshal.SizeOf<Throttle>())} ({Marshal.GetLastWin32Error()})");
        }
        OnThread("UI");
        StartTick();
        if (SpinScroll) new Thread(SpinLoop) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "spinscroll" }.Start();
    }

    /// <summary>Called once on the UI thread and once on the compositor's render thread.</summary>
    public static void OnThread(string role)
    {
        if (!OperatingSystem.IsWindows()) return;
        var h = GetCurrentThread();
        if (HiQos)
        {
            var s = new Throttle { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
            Log.Add($"{role} thread High QoS: {SetThreadInformation(h, ThreadPowerThrottling, ref s, Marshal.SizeOf<Throttle>())}");
        }
        if (Prio) Log.Add($"{role} thread above normal: {SetThreadPriority(h, AboveNormal)}");
        if (Mmcss) { uint i = 0; Log.Add($"{role} thread MMCSS Games: {AvSetMmThreadCharacteristicsW("Games", ref i) != IntPtr.Zero} ({Marshal.GetLastWin32Error()})"); }
        if (role == "render" && Prio) Avalonia.Threading.Dispatcher.UIThread.Post(RaiseTickThread, Avalonia.Threading.DispatcherPriority.Background);
    }

    // The frame tick comes from an Avalonia-owned thread. Without its id, raise every other thread of the process that has
    // a name containing "Render" or "Loop" or "Composit"; ThreadDescriptions() lists what was found.
    static void RaiseTickThread()
    {
        foreach (var (id, name) in ThreadDescriptions())
        {
            if (id == Profiler.UiTid || id == Profiler.RenderTid) continue;
            if (!(name.Contains("Render", StringComparison.OrdinalIgnoreCase) || name.Contains("Loop", StringComparison.OrdinalIgnoreCase) || name.Contains("Composit", StringComparison.OrdinalIgnoreCase))) continue;
            var h = OpenThread(THREAD_SET_INFORMATION | THREAD_QUERY_LIMITED_INFORMATION, false, id);
            if (h == IntPtr.Zero) continue;
            Log.Add($"thread {id} '{name}' above normal: {SetThreadPriority(h, AboveNormal)}");
            CloseHandle(h);
        }
    }

    public static List<(uint id, string name)> ThreadDescriptions()
    {
        var l = new List<(uint, string)>();
        if (!OperatingSystem.IsWindows()) return l;
        foreach (System.Diagnostics.ProcessThread t in System.Diagnostics.Process.GetCurrentProcess().Threads)
        {
            var h = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, (uint)t.Id);
            if (h == IntPtr.Zero) continue;
            string name = "";
            if (GetThreadDescription(h, out var p) >= 0 && p != IntPtr.Zero) { name = Marshal.PtrToStringUni(p) ?? ""; LocalFree(p); }
            l.Add(((uint)t.Id, $"{name} p{GetThreadPriority(h)}"));
            CloseHandle(h);
        }
        return l;
    }

    static long _last;
    static readonly ManualResetEventSlim _go = new();
    /// <summary>A scroll or key happened: keep the cores busy for the next 300 ms.</summary>
    public static void Active()
    {
        if (!SpinScroll && TickUs <= 0) return;
        Volatile.Write(ref _last, Environment.TickCount64);
        if (!_go.IsSet) _go.Set();
    }
    // --tick US: instead of spinning, one thread per allowed core (pinned to it) wakes every US microseconds while the
    // list scrolls, from a high-resolution waitable timer. Tests whether frequent short idles (shallow idle states) are enough.
    public static readonly int TickUs = A.Contains("--tick") ? int.Parse(A[Array.IndexOf(A, "--tick") + 1]) : 0;
    public static readonly bool TickOne = A.Contains("--tickone");   // only one ticking thread, not pinned
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateWaitableTimerExW(IntPtr attr, IntPtr name, uint flags, uint access);
    [DllImport("kernel32")] static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] static extern UIntPtr SetThreadAffinityMask(IntPtr h, UIntPtr mask);
    public static void StartTick()
    {
        if (TickUs <= 0) return;
        ulong aff = (ulong)System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity;
        var cores = Enumerable.Range(0, 64).Where(i => (aff >> i & 1) != 0).ToList();
        if (TickOne) cores = [-1];
        foreach (int c in cores)
            new Thread(() =>
            {
                if (c >= 0) SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << c));
                var t = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2 /* HIGH_RESOLUTION */, 0x1F0003);
                while (true)
                {
                    _go.Wait();
                    while (Environment.TickCount64 - Volatile.Read(ref _last) < 300)
                    {
                        long due = -TickUs * 10L;
                        SetWaitableTimer(t, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                        WaitForSingleObject(t, 1000);
                    }
                    if (Environment.TickCount64 - Volatile.Read(ref _last) >= 300) _go.Reset();
                }
            }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "tick" }.Start();
    }

    static void SpinLoop()
    {
        while (true)
        {
            _go.Wait();
            while (Environment.TickCount64 - Volatile.Read(ref _last) < 300) Thread.SpinWait(1000);
            _go.Reset();
            if (Environment.TickCount64 - Volatile.Read(ref _last) < 300) _go.Set();
        }
    }
}
