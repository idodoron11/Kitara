using System.Diagnostics;
using System.Globalization;
using Kitara.Library;
using Kitara.LibraryGen;

// Developer tool, not shipped: creates a Library database with N generated Tracks for the 100k
// and 500k measurements; with --files also a short file per Track, so they can play.
//
//   dotnet run --project tools/Kitara.LibraryGen -c Release -- <library folder> <track count> [--seed <n>] [--replace] [--files]
//   dotnet run --project tools/Kitara.LibraryGen -c Release -- --time-read <library folder>
//
// The second form times the track list's read of an existing Library (five runs).
// Point Kitara at the folder with KITARA_LIBRARY_FOLDER=<library folder>.
const string Usage = "usage: Kitara.LibraryGen <library folder> <track count> [--seed <n>] [--replace] [--files] | --time-read <library folder>";

if (args is ["--time-read", var readFolder])
{
    await ReadTiming.RunAsync(Path.GetFullPath(readFolder), Console.Out);
    return 0;
}

string? folder = null;
int? count = null;
var seed = 7;
var replace = false;
var files = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--seed" when i + 1 < args.Length && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var parsedSeed):
            seed = parsedSeed;
            i++;
            break;
        case "--replace":
            replace = true;
            break;
        case "--files":
            files = true;
            break;
        default:
            if (folder is null) folder = Path.GetFullPath(args[i]);
            else if (count is null && int.TryParse(args[i].Replace("k", "000", StringComparison.OrdinalIgnoreCase), CultureInfo.InvariantCulture, out var parsed) && parsed > 0) count = parsed;
            else
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            break;
    }
}

if (folder is null || count is null)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var database = Path.Combine(folder, SqliteLibrary.DatabaseFileName);
if (File.Exists(database))
{
    if (!replace)
    {
        Console.Error.WriteLine($"{database} exists; pass --replace to overwrite it.");
        return 1;
    }

    foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(database + suffix);
}

var clock = Stopwatch.StartNew();
var written = GeneratedLibrary.Create(folder, count.Value, seed, files, progress => Console.Write($"\r{progress:N0} of {count:N0} tracks"));
Console.WriteLine($"\r{written:N0} tracks written to {database} in {clock.Elapsed.TotalSeconds:0.0} s");
return 0;
