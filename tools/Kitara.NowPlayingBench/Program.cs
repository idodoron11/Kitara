using System.Diagnostics;
using System.Globalization;
using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Kitara.NowPlayingBench;
using Kitara.Playback;
using Kitara.Tags;
using Microsoft.Extensions.Logging.Abstractions;

// Developer tool, not shipped: times what the user waits for with a big Now Playing list, through
// Now Playing's public interface over the real Library, player and Audio engine.
//
//   dotnet run --project tools/Kitara.LibraryGen -c Release -- <library folder> 100k --files
//   dotnet run --project tools/Kitara.NowPlayingBench -c Release -- <library folder> [--runs <n>]
//
// The output is Kitara's capture output, so an audio device's own start is not in the numbers.
// Prints a Markdown table: the first run of each action by itself (nothing is warm then), and the
// median, fastest and slowest of the others. A median over its target is marked MISSED; the exit
// code is 0 all the same, because the time says as much about the machine and its load.
const string Usage = "usage: Kitara.NowPlayingBench <library folder> [--runs <n>]";

var runs = 10;
if (args is [_, "--runs", var text] && int.TryParse(text, CultureInfo.InvariantCulture, out var parsed) && parsed > 0) runs = parsed;
else if (args.Length != 1)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var toSound = TimeSpan.FromMilliseconds(300);
var toRestore = TimeSpan.FromSeconds(1);
(string Name, ShuffleSettings Settings)[] shuffles =
[
    ("by Track", new ShuffleSettings(ShuffleBy.Track)),
    ("by album", new ShuffleSettings(ShuffleBy.Album)),
    ("higher rated Tracks", new ShuffleSettings(ShuffleBy.Track, Mode: ShuffleMode.HigherRated)),
    ("higher rated albums", new ShuffleSettings(ShuffleBy.Album, Mode: ShuffleMode.HigherRated)),
    ("recently added Tracks", new ShuffleSettings(ShuffleBy.Track, Mode: ShuffleMode.RecentlyAdded)),
    ("recently added albums", new ShuffleSettings(ShuffleBy.Album, Mode: ShuffleMode.RecentlyAdded)),
    ("by artist", new ShuffleSettings(Mode: ShuffleMode.Artist)),
];

using var library = SqliteLibrary.Open(Path.GetFullPath(args[0]), new TagReader(), NullLogger<SqliteLibrary>.Instance);
var view = (await library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]))).Tracks;
Console.WriteLine($"{view.Count:N0} Tracks; {Environment.ProcessorCount} logical processors; {System.Runtime.InteropServices.RuntimeInformation.OSDescription}; {runs} runs after the first");
Console.WriteLine();
Console.WriteLine("| Action | First run | Median | Fastest | Slowest | Target |");
Console.WriteLine("|---|---|---|---|---|---|");

using (var session = new Session(library))
{
    await ReportAsync("Play Now, whole view, to sound", toSound, run => session.PlayAsync(
        nowPlaying => nowPlaying.PlayNowAsync(view, (run * 7919) % view.Count)));
    foreach (var (name, settings) in shuffles)
    {
        session.NowPlaying.SetShuffleSettings(settings);
        await ReportAsync($"Play All Shuffled {name}, to sound", toSound, _ => session.PlayAsync(nowPlaying => nowPlaying.PlayLibraryShuffledAsync()));
        await ReportAsync($"Play Shuffled {name}, whole view, to sound", toSound, _ => session.PlayAsync(nowPlaying => nowPlaying.PlayShuffledAsync(view)));
        await session.PlayAsync(nowPlaying => nowPlaying.PlayNowAsync(view, 0));
        await ReportAsync($"Shuffle on {name}, then Next, to sound", toSound, async _ =>
        {
            session.NowPlaying.SetShuffle(false);
            return await session.PlayAsync(nowPlaying =>
            {
                nowPlaying.SetShuffle(true);
                nowPlaying.Next();
                return Task.CompletedTask;
            });
        });
        await ReportAsync($"Play Now with shuffle on {name}, whole view, to sound", toSound, run => session.PlayAsync(
            nowPlaying => nowPlaying.PlayNowAsync(view, (run * 7919) % view.Count)));
        session.NowPlaying.SetShuffle(false);
    }

    await session.PlayAsync(nowPlaying => nowPlaying.PlayNowAsync(view, view.Count / 2));
    var everySecond = session.NowPlaying.Current.Entries.Where((_, place) => place % 2 == 1).Select(entry => entry.Id).ToHashSet();
    await ReportAsync("Skip on or off for every second Entry, until shown", target: null, _ => session.TimeAsync(nowPlaying => nowPlaying.ToggleSkip(everySecond)));
    if (session.NowPlaying.Current.Skipped.Count != (runs % 2 == 0 ? everySecond.Count : 0)) throw new InvalidOperationException("The wrong Entries are skipped.");
    if (session.NowPlaying.Current.Skipped.Count > 0) await session.TimeAsync(nowPlaying => nowPlaying.ToggleSkip(everySecond));
}

await ReportAsync("Restore at start-up, to the list and its Entry paused", toRestore, _ => Session.RestoreAsync(library, view.Count));

using (var session = new Session(library)) await session.PlayAsync(nowPlaying => nowPlaying.PlayNowAsync(view, 10));
await ReportAsync("Next, until saved", target: null, _ => Session.NextUntilSavedAsync(library, keepPlayed: 0));
await ReportAsync("Skip on or off for every second Entry, until saved", target: null, _ => Session.SkipUntilSavedAsync(library));
await ReportAsync("Next with the last 10 kept, until saved", target: null, _ => Session.NextUntilSavedAsync(library, keepPlayed: 10));
return 0;

async Task ReportAsync(string action, TimeSpan? target, Func<int, Task<TimeSpan>> run)
{
    var first = (await run(0)).TotalMilliseconds;
    var times = new List<double>();
    for (var i = 1; i <= runs; i++) times.Add((await run(i)).TotalMilliseconds);
    times.Sort();
    var median = (times[(times.Count - 1) / 2] + times[times.Count / 2]) / 2;
    var verdict = median > target?.TotalMilliseconds ? " **MISSED**" : "";
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"| {action} | {first:0} ms | {median:0} ms{verdict} | {times[0]:0} ms | {times[^1]:0} ms | {(target is { } most ? $"{most.TotalMilliseconds:0} ms" : "none")} |"));
}
