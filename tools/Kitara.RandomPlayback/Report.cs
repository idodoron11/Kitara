using System.Diagnostics;
using System.Globalization;

namespace Kitara.RandomPlayback;

/// <summary>
/// Follows the run and writes what it finds at once, so a crash or a power cut loses nothing. On a thread of its own it takes memory samples, looks for the file that stops the run, and
/// notices when time has passed without it: the computer slept, or was too busy to play anything.
/// </summary>
internal sealed class Report : IDisposable
{
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(5);

    private readonly string _folder;
    private readonly TimeSpan _length, _interval;
    private readonly Stopwatch _clock = new();
    private readonly StreamWriter _log, _samples;
    private readonly List<MemorySample> _taken = [];
    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _isStopped = new(), _isClosed = new();
    private Thread? _thread;
    private int _commands, _underruns, _gaps;
    private double _underrunSeconds;
    private string _command = "nothing yet";

    public Report(string folder, TimeSpan length)
    {
        (_folder, _length) = (folder, length);
        _interval = TimeSpan.FromSeconds(Math.Min(60, length.TotalSeconds / 100));
        _log = new StreamWriter(Path.Combine(folder, "run.log")) { AutoFlush = true };
        _samples = new StreamWriter(Path.Combine(folder, "samples.csv")) { AutoFlush = true };
        _samples.WriteLine("minutes,managed MB,private MB,handles,threads,commands,processor seconds");
        File.WriteAllText(Path.Combine(folder, "result.txt"), "The run hasn't ended. If its process is gone, it crashed: run.log and samples.csv say how far it came.");
    }

    public int Faults { get; private set; }

    /// <summary>The time is over, or somebody stopped it.</summary>
    public bool IsOver => _isStopped.IsSet || _clock.Elapsed >= _length;

    public void Stop() => _isStopped.Set();

    public void Start()
    {
        _clock.Start();
        _thread = new Thread(Watch) { IsBackground = true, Name = "report" };
        _thread.Start();
    }

    /// <summary>What was asked last.</summary>
    public void Now(string command)
    {
        _command = command;
        _commands++;
    }

    public void Write(string line)
    {
        lock (_lock) _log.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
    }

    public void Underrun(double seconds)
    {
        _underruns++;
        _underrunSeconds += seconds;
        Write($"UNDERRUN of {(seconds * 1000).ToString("0.0", CultureInfo.InvariantCulture)} ms after command {_commands}, {_command}");
    }

    public void Fault(PlaybackFault fault)
    {
        Faults++;
        Write($"FAULT {fault.Message}");
    }

    private void Watch()
    {
        var (sampledAt, last) = (TimeSpan.MinValue, DateTime.UtcNow);
        while (!_isClosed.Wait(1000))
        {
            var now = DateTime.UtcNow; // a clock that also goes on while the computer sleeps, whatever the system
            if (now - last > LongestGap)
            {
                _gaps++;
                Write($"GAP of {(now - last).TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s in which this didn't run: the computer slept, or was very busy");
            }

            last = now;
            if (File.Exists(Path.Combine(_folder, "stop"))) _isStopped.Set();
            if (_clock.Elapsed < sampledAt + _interval) continue;
            sampledAt = _clock.Elapsed;
            var sample = MemorySample.Take(sampledAt);
            _taken.Add(sample);
            _samples.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{sample.At.TotalMinutes:0.0},{sample.Managed / 1048576.0:0.0},{sample.Private / 1048576.0:0.0},{sample.Handles},{sample.Threads},{_commands},{Environment.CpuUsage.TotalTime.TotalSeconds:0.0}"));
        }
    }

    /// <summary>Writes the result.</summary>
    /// <returns>Whether the run passed.</returns>
    public bool End()
    {
        _isClosed.Set();
        _thread?.Join();
        var ran = _clock.Elapsed;
        var memory = MemoryGrowth.Judge(_taken, ran < _length ? ran : _length);
        var passed = Faults == 0 && _underruns == 0 && _gaps == 0 && memory?.Grows != true;
        var result = string.Create(CultureInfo.InvariantCulture,
            $"""
            {(passed ? "PASSED" : "FAILED")}{(_isStopped.IsSet ? ", but it was stopped early" : "")}
            {ran.TotalHours:0.00} hours of {_length.TotalHours:0.00}, {_commands} commands
            Faults (a wrong Entry, state or position, an exception or a hang): {Faults}
            Underruns: {_underruns}, {_underrunSeconds * 1000:0.0} ms in all
            Gaps in time: {_gaps}
            Processor time: {100 * Environment.CpuUsage.TotalTime / ran:0.0} % of one core
            Memory, the lowest value of each quarter after the first {MemoryGrowth.WarmUp(ran).TotalMinutes:0} minutes:
            {memory?.Text ?? "too short a run to say"}
            """);
        File.WriteAllText(Path.Combine(_folder, "result.txt"), result);
        Write(result);
        Console.WriteLine(result);
        return passed;
    }

    public void Dispose()
    {
        _isClosed.Set();
        _thread?.Join();
        _log.Dispose();
        _samples.Dispose();
    }
}
