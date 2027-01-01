using System.Diagnostics;
using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>
/// Asks the disks about files, and waits only so long for the answer: a drive or share that hangs can take long to say anything. While one owes an answer, it is
/// asked nothing else. A disk is the root of a path: on Linux and macOS that is the same for all, so there one that hangs keeps the others from being asked. Asking which
/// one a file is on can hang itself. For one thread.
/// </summary>
/// <param name="patience">How long; <see cref="Timeout.InfiniteTimeSpan"/> for as long as it takes.</param>
internal sealed class DiskQuestions(TimeSpan patience)
{
    private readonly DiskPatience _patience = new(patience);

    /// <summary>For tests.</summary>
    public DiskPatience Patience => _patience;

    /// <summary>How long an answer that nobody waited for any more still counts.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, (string Question, Task<(object? Answer, long At)> Asked)> _unanswered = []; // by drive or share

    /// <summary>For tests: called before each question, with its path, on the thread that asks it. As long as it doesn't return, the disk hangs.</summary>
    public Action<string>? Asking { get; set; }

    /// <summary>Called on any thread when an answer has come that nobody waited for any more: the disk can be asked again.</summary>
    public Action? Answered { get; set; }

    /// <summary>As <see cref="DiskPatience.BeginToClose"/>.</summary>
    public void BeginToClose() => _patience.BeginToClose();

    /// <summary>The disk of the file at <paramref name="path"/> was asked something that it still hasn't answered.</summary>
    public bool OwesAnswer(string path) => _unanswered.TryGetValue(Path.GetPathRoot(path) ?? "", out var question) && !question.Asked.IsCompleted;

    /// <summary>The answer about the file at <paramref name="path"/>, or <paramref name="unknown"/> when its disk doesn't give one in time.</summary>
    /// <param name="question">The same for the same question, whose answer may have come since it was asked.</param>
    public T Ask<T>(string path, string question, Func<T> ask, T unknown)
    {
        if (_patience.IsEndless) return ask();
        var disk = Path.GetPathRoot(path) ?? "";
        if (_unanswered.TryGetValue(disk, out var before))
        {
            if (!before.Asked.IsCompleted) return unknown;
            _unanswered.Remove(disk);
            if (before.Question == question && before.Asked is { IsCompletedSuccessfully: true, Result: var late } && Stopwatch.GetElapsedTime(late.At) < Fresh) return (T)late.Answer!;
        }

        // On a thread of its own: one of the pool that hangs is missing where the Library's reads and saves need it, and a new one takes the pool up to a second.
        var asked = Task.Factory.StartNew<(object? Answer, long At)>(
            () =>
            {
                Asking?.Invoke(path);
                return (ask(), Stopwatch.GetTimestamp());
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (_patience.Wait(time => Task.WaitAny([asked], time) == 0)) return (T)asked.GetAwaiter().GetResult().Answer!;
        _unanswered[disk] = (question, asked);
        asked.ContinueWith(_ => Answered?.Invoke(), TaskScheduler.Default);
        return unknown;
    }
}
