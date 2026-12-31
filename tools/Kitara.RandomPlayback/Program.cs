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
// In its folder it writes, as it goes: run.log (every fault, underrun and gap in time), samples.csv (memory) and result.txt, whose first line is PASSED or FAILED once the run
// has ended. It ends by itself. To stop it before that: Ctrl+C, or a file named "stop" in the folder. What counts as growing memory is in Shared/MemoryWatch.cs.
//
// Exit code: 0 passed, 1 failed, 2 wrong arguments, 3 Kitara hung.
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
report.Write($"Seed {seed}, {hours.ToString(culture)} hours, process {Environment.ProcessId}, {(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "Native AOT")}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
using var staysAwake = new StaysAwake();
report.Write(staysAwake.IsGranted ? "Windows is asked not to go to sleep by itself. On battery that doesn't last." : "Nothing keeps the computer from going to sleep.");
Console.CancelKeyPress += (_, stopping) =>
{
    stopping.Cancel = true; // it ends by itself then, as at the end of the time
    report.Stop();
};

var media = Path.Combine(folder, "music");
using (var library = SqliteLibrary.Open(Path.Combine(folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance))
{
    var tracks = await TestTrack.MakeAsync(media, library, CancellationToken.None);
    using var commands = Command.From(seed).GetEnumerator();
    report.Start();
    while (!report.IsOver && report.Faults < MostFaults)
    {
        var session = new RealTimeSession(seed, tracks, library, report.Underrun, () => report.IsOver);
        try
        {
            session.Run(UntilOver(session));
        }
        catch (PlaybackFault fault)
        {
            report.Fault(fault);
            if (fault.IsHang)
            {
                report.End();
                Environment.Exit(3); // closing would hang too
            }
        }

        // It goes on with a new session.
        var closing = Task.Run(session.Dispose);
        if (!closing.Wait(TimeSpan.FromMinutes(1)))
        {
            report.Fault(new PlaybackFault("Kitara hangs as it closes.", isHang: true));
            report.End();
            Environment.Exit(3);
        }

        foreach (var track in tracks.Where(track => track.Fate == TrackFate.Moving && !File.Exists(track.Path))) track.Move(isAway: false);
    }

    IEnumerable<Command> UntilOver(RealTimeSession session)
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

            report.Now(session.LastCommand);
            yield return commands.Current;
        }
    }
}

Directory.Delete(media, recursive: true);
return report.End() ? 0 : 1;

int Refuse()
{
    Console.Error.WriteLine(Usage);
    return 2;
}
