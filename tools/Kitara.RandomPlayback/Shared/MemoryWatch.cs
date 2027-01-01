using System.Diagnostics;
using System.Globalization;

namespace Kitara.RandomPlayback;

/// <summary>What a process holds at one moment.</summary>
/// <param name="At">Since the run began.</param>
/// <param name="Managed">Bytes on the managed heap that are still in use: taking a sample collects the rest first, which else stays there for hours in such a small heap. That also
/// frees native things which nobody disposed of but which have a finalizer: Kitara itself would keep them for longer, and this doesn't show it.</param>
/// <param name="Private">Bytes that only this process has, the native ones included.</param>
/// <param name="Handles">0 on a system that has none.</param>
internal readonly record struct MemorySample(TimeSpan At, long Managed, long Private, int Handles, int Threads)
{
    public static MemorySample Take(TimeSpan at)
    {
        using var process = Process.GetCurrentProcess();
        return new MemorySample(at, GC.GetTotalMemory(forceFullCollection: true), process.PrivateMemorySize64, process.HandleCount, process.Threads.Count);
    }
}

/// <summary>
/// When memory counts as growing steadily. The first quarter of a run, or its first hour if that is less, is left out: caches fill and the runtime settles. The rest is cut
/// into four parts of the same length, and the lowest value of each is taken, since what a command needs for a while comes and goes but what leaks stays. Memory grows
/// if the last part's lowest value is more than an allowance above the first part's, and still more than a quarter of that above the one's before it: a leak goes on to the end.
/// </summary>
internal static class MemoryGrowth
{
    private const int Parts = 4, LeastInPart = 30; // with fewer, the lowest value of a part says little

    private static readonly TimeSpan LeastPart = TimeSpan.FromMinutes(30); // in a shorter one it may play all the time, and never need as little as in a stop

    /// <summary>What the lowest value may rise between the first part and the last.</summary>
    private static readonly (string Name, Func<MemorySample, long> Of, long Allowance, long Unit)[] Kinds =
    [
        ("managed heap, MB", sample => sample.Managed, 2 << 20, 1 << 20),
        ("private bytes, MB", sample => sample.Private, 8 << 20, 1 << 20),
        ("handles", sample => sample.Handles, 25, 1),
        ("threads", sample => sample.Threads, 3, 1),
    ];

    public static TimeSpan WarmUp(TimeSpan run) => TimeSpan.FromHours(Math.Min(1, run.TotalHours / 4));

    /// <summary>The lowest values of each part, with what they rise in an hour, and whether any kind grows: null when the run was too short to say.</summary>
    public static (string Text, bool? Grows) Judge(IReadOnlyList<MemorySample> samples, TimeSpan run)
    {
        var from = WarmUp(run);
        var length = (run - from) / Parts;
        List<MemorySample>[] parts = [.. Enumerable.Range(0, Parts).Select(part => samples.Where(sample => sample.At >= from + (part * length) && sample.At <= from + ((part + 1) * length)).ToList())];
        if (parts.Any(part => part.Count == 0)) return ("too short a run for any", null);
        var isEnough = length >= LeastPart && parts.All(part => part.Count >= LeastInPart);
        var (lines, grows) = (new List<string>(), false);
        foreach (var (name, of, allowance, unit) in Kinds)
        {
            long[] lowest = [.. parts.Select(part => part.Min(of))];
            var isGrowing = isEnough && lowest[^1] - lowest[0] > allowance && lowest[^1] - lowest[^2] > allowance / 4;
            grows |= isGrowing;
            var anHour = (lowest[^1] - lowest[0]) / (double)unit / ((Parts - 1) * length.TotalHours);
            lines.Add($"{name}: {string.Join(", ", lowest.Select(value => (value / (double)unit).ToString("0.#", CultureInfo.InvariantCulture)))}; {anHour.ToString("+0.00;-0.00;0", CultureInfo.InvariantCulture)} an hour{(isGrowing ? ": GROWS" : "")}");
        }

        if (!isEnough) lines.Add("too short a run to say whether that is growth");
        return (string.Join(Environment.NewLine, lines), isEnough ? grows : null);
    }
}
