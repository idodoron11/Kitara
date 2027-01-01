using System.Diagnostics;
using System.Globalization;

namespace Kitara.RandomPlayback;

/// <summary>
/// Follows the run and writes what it finds at once, so a crash or a power cut loses nothing. On a thread of its own it takes memory samples, looks for the file that stops the run, and
/// notices when time has passed without it: the computer slept, or was too busy to play anything. It also ends a run that hangs, whatever the thread of the run waits for.
/// </summary>
internal sealed class Report : IDisposable
{
    private const int MostRoundsWithoutLife = 120, MostRoundsWithoutCommand = 300; // of a second each. Rounds, not time: a computer that sleeps is no hang

    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(5);

    private readonly string _folder;
    private readonly TimeSpan _length, _interval;
    private readonly Stopwatch _clock = new();
    private readonly StreamWriter _log, _samples;
    private readonly List<MemorySample> _taken = [];
    private readonly Lock _lock = new(), _ending = new();
    private readonly ManualResetEventSlim _isStopped = new(), _isClosed = new();
    private Thread? _thread;
    private readonly List<string> _faults = [];
    private int _commands, _underruns, _gaps, _joins, _silences, _notCompared, _roundsWithoutLife, _roundsWithoutCommand;
    private double _underrunSeconds, _silentSeconds;
    private ExitCode? _result;
    private string _command = "nothing yet";
    private (double Seconds, string After) _latest = (0, "");

    public Report(string folder, TimeSpan length)
    {
        (_folder, _length) = (folder, length);
        _interval = TimeSpan.FromSeconds(Math.Clamp(length.TotalSeconds / 300, 5, 60));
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
        Volatile.Write(ref _roundsWithoutCommand, 0);
        IsAlive();
    }

    /// <summary>The thread of the run goes on. When it doesn't say so for two minutes, it hangs.</summary>
    public void IsAlive() => Volatile.Write(ref _roundsWithoutLife, 0);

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

    /// <summary>One file followed another by itself, and the silence between them was measured.</summary>
    public void Joined() => _joins++;

    /// <summary>There was silence between two files that should have followed each other at once, or in the middle of one.</summary>
    /// <param name="what">What was going on.</param>
    public void Gap(double seconds, string what)
    {
        (_silences, _silentSeconds) = (_silences + 1, _silentSeconds + seconds);
        Write($"SILENCE of {(seconds * 1000).ToString("0.0", CultureInfo.InvariantCulture)} ms after command {_commands}, {_command}{Environment.NewLine}{what}");
    }

    /// <summary>What came of a command couldn't be compared, mostly as it took so long. That happens on a busy computer, but not often.</summary>
    public void NotCompared(string message)
    {
        _notCompared++;
        Write($"NOT COMPARED, playback starts anew: {message}");
    }

    /// <summary>The playing Entry was silent for so long since the last command. That is no fault: a file or a device takes its time. The longest such time is in the result.</summary>
    public void Late(double seconds)
    {
        if (seconds > _latest.Seconds) _latest = (seconds, $", after command {_commands}, {_command}");
    }

    public void Fault(string message)
    {
        lock (_lock)
        {
            Faults++;
            _faults.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}, after command {_commands}: {message.Split('\n')[0].Split(" The player: ")[0].TrimEnd()}");
            Write($"FAULT {message}");
        }
    }

    /// <summary>Ends the whole process, for when the thread of the run can't.</summary>
    public void Abort(string message, ExitCode code)
    {
        Fault(message);
        End();
        Environment.Exit((int)code);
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
            if (Interlocked.Increment(ref _roundsWithoutLife) > MostRoundsWithoutLife) Abort($"Kitara hangs: nothing has gone on for two minutes after command {_commands}, {_command}.", ExitCode.Hung);
            if (Interlocked.Increment(ref _roundsWithoutCommand) == MostRoundsWithoutCommand) Fault($"No command has been given for five minutes after command {_commands}, {_command}: this run tests little.");
            if (File.Exists(Path.Combine(_folder, "stop"))) _isStopped.Set();
            if (_clock.Elapsed < sampledAt + _interval) continue;
            sampledAt = _clock.Elapsed;
            var sample = MemorySample.Take(sampledAt);
            _taken.Add(sample);
            _samples.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{sample.At.TotalMinutes:0.0},{sample.Managed / 1048576.0:0.0},{sample.Private / 1048576.0:0.0},{sample.Handles},{sample.Threads},{_commands},{Environment.CpuUsage.TotalTime.TotalSeconds:0.0}"));
        }
    }

    /// <summary>Writes the result, the first time that this is called.</summary>
    public ExitCode End()
    {
        lock (_ending) return _result ??= Conclude();
    }

    private ExitCode Conclude()
    {
        CloseThread();
        var ran = _clock.Elapsed;
        var memory = MemoryGrowth.Judge(_taken, ran < _length ? ran : _length);
        var code = Faults > 0 || _underruns > 0 || _silences > 0 || _gaps > 0 || _notCompared > 1 + (_commands / 100) || memory.Grows == true ? ExitCode.Failed : _isStopped.IsSet ? ExitCode.StoppedEarly : ExitCode.Passed;
        var result = string.Create(CultureInfo.InvariantCulture,
            $"""
            {code switch { ExitCode.Passed => "PASSED", ExitCode.StoppedEarly => "STOPPED EARLY, no fault so far", _ => _isStopped.IsSet ? "FAILED, and it was stopped early" : "FAILED" }}
            {ran.TotalHours:0.00} hours of {_length.TotalHours:0.00}, {_commands} commands
            Faults (a wrong Entry, state or position, an exception or a hang): {Faults}{string.Concat(_faults.Select(fault => $"{Environment.NewLine}  {fault}"))}
            Underruns: {_underruns}, {_underrunSeconds * 1000:0.0} ms in all
            Silence between two files: {_silences}, {_silentSeconds * 1000:0.0} ms in all. It was measured {_joins} times.
            The longest time without sound after a command, up to 3 s of which is no fault: {_latest.Seconds:0.00} s{_latest.After}
            Commands of which nobody could say what came of them, mostly as they took too long: {_notCompared}. More than one in a hundred is a failure.
            Gaps in time: {_gaps}
            Processor time: {100 * Environment.CpuUsage.TotalTime / ran:0.0} % of one core
            Memory, the lowest value of each quarter after the first {MemoryGrowth.WarmUp(ran).TotalMinutes:0} minutes:
            {memory.Text}
            """);
        File.WriteAllText(Path.Combine(_folder, "result.txt"), result);
        Write(result);
        Console.WriteLine(result);
        return code;
    }

    private void CloseThread()
    {
        _isClosed.Set();
        if (Thread.CurrentThread != _thread) _thread?.Join(TimeSpan.FromSeconds(10)); // it may be the one that ends the run, and wait for this
    }

    public void Dispose()
    {
        CloseThread();
        _log.Dispose();
        _samples.Dispose();
    }
}

/// <summary>How the process ends.</summary>
internal enum ExitCode
{
    Passed = 0,
    Failed = 1,
    WrongArguments = 2,
    Hung = 3,
    StoppedEarly = 4,
}
