using System.Diagnostics;
using System.Globalization;
using Kitara.Library;
using Kitara.RandomPlayback;
using Kitara.Tags;
using Microsoft.Extensions.Logging.Abstractions;

// Developer tool, not shipped: gives Kitara random commands in real time for some hours, through Now Playing's public interface over the real Library, player and Audio
// engine, on the null output, which is silent and no real device. It opens no window.
//
//   dotnet publish tools/Kitara.RandomPlayback -c Release -o out/random-playback     (Native AOT, as the app)
//   out/random-playback/Kitara.RandomPlayback 8
//
// In its folder it writes, as it goes: run.log (every fault, underrun, silence between two files and gap in time, and what Kitara logs), samples.csv (memory) and result.txt, whose first line is PASSED, FAILED or
// STOPPED EARLY once the run has ended. It ends by itself. To stop it before that: Ctrl+C, or a file named "stop" in the folder. What counts as growing memory is in Shared/MemoryWatch.cs.
//
// The seed says which commands come, but here a command also depends on what plays at that moment, and so on the time that everything took: the same seed need not find the same fault
// again. After a fault the run goes on: playback stops, the list is emptied, and the next commands come, until the time is over or there were 20. run.log has the last commands before each fault. The tests, where sound is the clock, do repeat theirs.
//
// Exit code: 0 passed, 1 failed, 2 wrong arguments, 3 Kitara hung, 4 stopped early without a fault.
const string Usage = "usage: Kitara.RandomPlayback <hours> [--seed <n>] [--folder <new folder>]";
const int MostFaults = 20; // after that the run is of no more use

var culture = CultureInfo.InvariantCulture;
var seed = Environment.TickCount & 0xFFFFFF; // another each time, and named in the log
var folder = Path.Combine(Path.GetTempPath(), "kitara-random-playback", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", culture));
if (args.Length % 2 != 1 || !double.TryParse(args[0], NumberStyles.Float, culture, out var hours) || hours is not (> 0 and <= 72)) return Refuse();
for (var i = 1; i < args.Length; i += 2)
{
    if (args[i] == "--folder") folder = Path.GetFullPath(args[i + 1]);
    else if (args[i] != "--seed" || !int.TryParse(args[i + 1], culture, out seed)) return Refuse();
}

if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) return Refuse();
Directory.CreateDirectory(folder);
Console.WriteLine($"Runs for {hours} hours. Look in {folder}");

var length = TimeSpan.FromHours(hours);
using var report = new Report(folder, length);
report.Write($"Seed {seed}, {hours.ToString(culture)} hours, process {Environment.ProcessId}, {(AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is null ? "Native AOT" : "JIT")}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
AppDomain.CurrentDomain.UnhandledException += (_, unhandled) => report.Abort($"An exception that nobody handled: {unhandled.ExceptionObject}", ExitCode.Failed);
TaskScheduler.UnobservedTaskException += (_, unobserved) => report.Fault($"An exception in a task that nobody looked at: {unobserved.Exception}");
using var staysAwake = new StaysAwake();
report.Write(staysAwake.IsGranted ? "Windows is asked not to go to sleep by itself. On battery that doesn't last." : "Nothing keeps the computer from going to sleep.");
Console.CancelKeyPress += (_, stopping) =>
{
    stopping.Cancel = true; // it ends by itself then, as at the end of the time
    report.Stop();
};

var media = Path.Combine(folder, "music");
SqliteLibrary? library = null;
try
{
    library = SqliteLibrary.Open(Path.Combine(folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
    await RunAsync(library);
}
catch (Exception exception)
{
    report.Fault($"The run broke off: {exception}");
}

var code = report.End(); // before anything else can go wrong
var cleaning = Task.Run(() =>
{
    library?.Dispose();
    Directory.Delete(media, recursive: true);
});
try
{
    cleaning.Wait(TimeSpan.FromMinutes(1));
}
catch (AggregateException exception)
{
    report.Write($"The music is still there: {exception.InnerException!.Message}"); // a virus scanner may read it just now
}

return (int)code;

async Task RunAsync(ILibrary library)
{
    var tracks = await TestTrack.MakeAsync(media, library, CancellationToken.None);
    using var commands = Command.From(seed).GetEnumerator();
    report.Start();
    var session = new RealTimeSession(seed, tracks, library, report);
    try
    {
        while (true)
        {
            try
            {
                session.Run(UntilOver());
            }
            catch (CannotCompareException unclear)
            {
                report.NotCompared(unclear.Message);
            }
            catch (PlaybackFault fault) when (!fault.IsHang)
            {
                report.Fault(fault.Message);
            }

            if (report.Faults >= MostFaults) report.Write($"{MostFaults} faults: the run ends here.");
            if (report.IsOver || report.Faults >= MostFaults) break;
            session.StartAnew();
            report.Write("Playback was stopped and the list emptied. The run goes on.");
        }
    }
    catch (PlaybackFault fault) when (fault.IsHang)
    {
        report.Abort(fault.Message, ExitCode.Hung); // closing would hang too
    }
    catch (Exception exception)
    {
        report.Fault($"The run ends, as playback couldn't be started anew: {exception.Message}");
    }

    if (!Task.Run(session.Dispose).Wait(TimeSpan.FromMinutes(1))) report.Abort("Kitara hangs as it closes.", ExitCode.Hung);

    IEnumerable<Command> UntilOver()
    {
        var isFirst = true;
        while (!report.IsOver && commands.MoveNext())
        {
            if (isFirst)
            {
                isFirst = false;
                if (commands.Current is var first && first.Kind != CommandKind.PlayNow) // after a fault
                {
                    yield return Command.First(first.A, first.B, first.C);
                    continue;
                }
            }

            yield return commands.Current;
        }
    }
}

int Refuse()
{
    Console.Error.WriteLine(Usage);
    return (int)ExitCode.WrongArguments;
}
