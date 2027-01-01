namespace Kitara.RandomPlayback;

/// <summary>What a random command does.</summary>
internal enum CommandKind
{
    PlayNow, PlayEntry, Next, Previous,
    Play, Pause, PlayOrPause, Stop, Seek, SeekNearEnd,
    QueueNext, QueueLast, Remove, RemovePlaying, Move, Repeat, StopAfter, MoveFile,
    Volume, Equaliser, Crossfade, SmoothFades, Buffer,
    Device, FixedRate, Unplug, PlugIn, OtherDefault, UnplugDefault,
}

/// <summary>
/// One random command. All that is random about it is in here, so the same seed gives the same commands, whatever the threads do. What a number stands for, such as a
/// place in the list, depends on what is expected to be there.
/// </summary>
/// <param name="A">0 to 1, and so are <paramref name="B"/> and <paramref name="C"/>.</param>
/// <param name="Seconds">How long playback goes on after it. Often 0, so that commands come together.</param>
/// <param name="Hangs">For how many commands, from this one on, no disk gives anything; 0 when they do.</param>
internal readonly record struct Command(CommandKind Kind, double A, double B, double C, double Seconds, int Hangs = 0)
{
    /// <summary>How often each comes. The transport and the list come most; what only changes the sound least.</summary>
    private static readonly (CommandKind Kind, int Weight)[] Weights =
    [
        (CommandKind.PlayNow, 3), (CommandKind.PlayEntry, 5), (CommandKind.Next, 6), (CommandKind.Previous, 4),
        (CommandKind.Play, 7), (CommandKind.Pause, 4), (CommandKind.PlayOrPause, 4), (CommandKind.Stop, 2), (CommandKind.Seek, 5), (CommandKind.SeekNearEnd, 9),
        (CommandKind.QueueNext, 6), (CommandKind.QueueLast, 3), (CommandKind.Remove, 4), (CommandKind.RemovePlaying, 2), (CommandKind.Move, 3),
        (CommandKind.Repeat, 3), (CommandKind.StopAfter, 2), (CommandKind.MoveFile, 2),
        (CommandKind.Volume, 2), (CommandKind.Equaliser, 4), (CommandKind.Crossfade, 4), (CommandKind.SmoothFades, 2), (CommandKind.Buffer, 2),
        (CommandKind.Device, 4), (CommandKind.FixedRate, 3), (CommandKind.Unplug, 3), (CommandKind.PlugIn, 4), (CommandKind.OtherDefault, 2), (CommandKind.UnplugDefault, 2),
    ];

    /// <summary>What every session starts with: all else needs a list.</summary>
    public static Command First(double a, double b, double c) => new(CommandKind.PlayNow, a, b, c, 1);

    /// <summary>The commands of a <paramref name="seed"/>, without end.</summary>
    public static IEnumerable<Command> From(int seed)
    {
        var random = new Random(seed); // whose numbers for a seed stay the same in every version of .NET
        var total = Weights.Sum(each => each.Weight);
        yield return First(random.NextDouble(), random.NextDouble(), random.NextDouble());
        while (true)
        {
            var pick = random.Next(total);
            var kind = Weights.First(each => (pick -= each.Weight) < 0).Kind;
            var (a, b, c) = (random.NextDouble(), random.NextDouble(), random.NextDouble());
            var seconds = random.Next(10) switch
            {
                < 3 => 0,
                < 6 => random.NextDouble() * 0.6, // within a fade
                < 9 => 0.6 + (random.NextDouble() * 3),
                _ => 4 + (random.NextDouble() * 8), // over the end of some
            };
            var hangs = random.Next(8) == 0 ? 1 + random.Next(5) : 0;
            yield return new Command(kind, a, b, c, seconds, hangs);
        }
    }
}
