using System.Diagnostics;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Settings.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The player with files that are heard on one side only, the old one on the left and the new one on the
/// right, so that the gains of two that are heard at once can be told, and a click on either side.
/// </summary>
public abstract class OverlapTestBase : IDisposable
{
    private protected const int Rate = 48000;
    private protected const float Level = 0.5f;
    private protected const int Start = 1 * Rate; // of the overlap
    private protected const int Length = 2 * Rate; // of the old file
    private protected static readonly Crossfade Overlap = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5));

    /// <summary>The most that one side may change from a frame to the next: a cut of 5 ms, during the fades of a crossfade.</summary>
    private protected const float Steepest = Level * 1.1f / (Rate / 200);

    private protected readonly string _folder = TestMedia.TempFolder();
    private protected readonly CaptureAudioOutput _capture = new();
    private protected readonly CaptureDevice _speakers = new(new AudioDevice("1", "Speakers"), Rate); // the default one
    private protected readonly CaptureDevice _headphones = new(new AudioDevice("2", "Headphones"), Rate);
    private protected readonly WatchedOutput _output;
    private protected readonly AudioEngine _engine;
    private protected readonly CountingEngine _counting;
    private protected readonly FakeTime _time = new();
    private protected readonly Player _player;
    private protected readonly SnapshotRecorder _recorder;
    private protected readonly string _old, _new, _other;
    private protected readonly List<(float Left, float Right)> _heard = [];

    protected OverlapTestBase()
    {
        _capture.Devices = [_speakers, _headphones];
        _output = new WatchedOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance);
        _counting = new CountingEngine(_engine);
        _player = new Player(_counting, NullLogger<Player>.Instance, _time);
        _recorder = new SnapshotRecorder(_player);
        _old = Write("old.wav", 2, 1, 0);
        _new = Write("new.wav", 8, 0, 1);
        _other = Write("other.wav", 8, 1, 1);
    }

    public void Dispose()
    {
        _output.LetGo();
        _recorder.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Knows how much is in the decks, and can let the disk of one file stall.</summary>
    private protected sealed class WatchedOutput(IAudioOutput inner) : ForwardingOutput(inner)
    {
        /// <summary>What a producer gives at a time; on a device a deck that is heard has less only when the disk is slow.</summary>
        private const int Plenty = Rate / 10;

        private readonly long[] _written = new long[2];
        private readonly bool[] _ended = new bool[2];
        private readonly ManualResetEventSlim _disk = new(true);
        private volatile int _stalled = -1; // the deck that gets nothing more
        private volatile Thread? _producer; // of that one
        private volatile bool _isStuck;

        /// <summary>Whether what is heard can go on for a while, or has all that is to come. So it is when closed, too.</summary>
        public bool HasPlenty => HasFrames(Plenty);

        /// <summary>The same with so many frames.</summary>
        public bool HasFrames(int frames) => Format == default || (HasFramesIn(PlayingDeck, frames) && (!IsOverlapping || HasFramesIn(1 - PlayingDeck, frames)));

        /// <summary>
        /// From here on the producer of <paramref name="deck"/> gives nothing more. With <paramref name="isStuck"/> its thread also hangs, as in a
        /// read of the disk that does not return, from when another file is heard beside its own; until <see cref="LetGo"/>.
        /// </summary>
        public void Stall(int deck, bool isStuck = false)
        {
            _disk.Reset();
            (_producer, _isStuck, _stalled) = (null, isStuck, deck);
            Assert.True(SpinWait.SpinUntil(() => _producer is not null, TimeSpan.FromSeconds(20)), "its producer has come by");
        }

        public void LetGo()
        {
            (_stalled, _isStuck, _producer) = (-1, false, null);
            _disk.Set();
        }

        /// <summary>How many frames wait in the deck.</summary>
        public long LeftIn(int deck) => Volatile.Read(ref _written[deck]) - ReadPosition(deck);

        // The first that a producer asks between two steps of its own, holding nothing.
        public override bool IsOverlapping
        {
            get
            {
                if (_isStuck && Thread.CurrentThread == _producer) _disk.Wait(TimeSpan.FromSeconds(60));
                return base.IsOverlapping;
            }
        }

        private bool HasFramesIn(int deck, int frames) => deck == _stalled || Volatile.Read(ref _ended[deck]) || LeftIn(deck) >= frames;

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
        {
            Clear();
            return base.Open(format, device);
        }

        public override AudioOutputResult Reopen(AudioDevice? device)
        {
            Clear();
            return base.Reopen(device);
        }

        private void Clear()
        {
            for (var deck = 0; deck < 2; deck++)
            {
                Volatile.Write(ref _written[deck], 0);
                Volatile.Write(ref _ended[deck], false);
            }
        }

        public override int Write(ReadOnlySpan<float> interleavedFrames, int deck)
        {
            if (deck == _stalled && Thread.CurrentThread.Name == "kitara-producer") _producer ??= Thread.CurrentThread;
            return Thread.CurrentThread == _producer ? 0 : Wrote(base.Write(interleavedFrames, deck), deck);
        }

        public override int Flush(ReadOnlySpan<float> replacement, int deck)
        {
            if (deck == _stalled) _stalled = -1; // it is another file's now
            return Wrote(base.Flush(replacement, deck), deck);
        }

        private int Wrote(int frames, int deck)
        {
            Volatile.Write(ref _ended[deck], false);
            Volatile.Write(ref _written[deck], _written[deck] + frames);
            return frames;
        }

        public override void MarkEndOfStream(int deck, bool isComplete)
        {
            base.MarkEndOfStream(deck, isComplete);
            Volatile.Write(ref _ended[deck], true);
        }
    }

    /// <summary>Counts how often a prepared file was let start by itself, and how often one that was asked for beside another.</summary>
    private protected sealed class CountingEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        private int _lets, _starts;

        public int Lets => Volatile.Read(ref _lets);

        public int Starts => Volatile.Read(ref _starts);

        /// <summary>Runs before a file is opened, on the player's thread, and may hold that up.</summary>
        public Action? Opening { get; set; }

        /// <summary>Runs before a file is started beside another, and may throw.</summary>
        public Action? Starting { get; set; }

        /// <summary>Runs before the rest of an overlap is cut, and may throw.</summary>
        public Action? Ending { get; set; }

        public override AudioOpenResult Prepare(string path, IFileEqualiser? equaliser)
        {
            Opening?.Invoke();
            return base.Prepare(path, equaliser);
        }

        public override Task EndCrossfadeAsync()
        {
            Ending?.Invoke();
            return base.EndCrossfadeAsync();
        }

        public override void CrossfadeToPrepared(Crossfade crossfade)
        {
            Starting?.Invoke();
            base.CrossfadeToPrepared(crossfade);
            Interlocked.Increment(ref _starts);
        }

        public override void JoinPrepared(Crossfade? crossfade)
        {
            base.JoinPrepared(crossfade);
            Interlocked.Increment(ref _lets);
        }
    }

    /// <summary>A file at one level on the sides where it is not silent, which it rises to in its first 10 ms.</summary>
    private protected string Write(string name, int seconds, int left, int right) => TestMedia.WriteWav(_folder, name, Rate, seconds * Rate, i =>
    {
        var level = (int)(16384 * Math.Min(1, i / 480.0));
        return ((short)(left * level), (short)(right * level));
    });

    // The frames come as fast as they are taken, not in real time. So this waits for the producers, which on a device are far ahead, and
    // what the player is asked has to reach it before the test listens on: else a thread that is held up for a moment finds the whole overlap over.
    private protected void Listen(int frames)
    {
        WaitUntil(() => _output.HasPlenty, "the decks are full");
        TakeFrames(frames);
    }

    private void TakeFrames(int frames)
    {
        var buffer = new float[frames * 2];
        var got = _capture.Drain(buffer);
        for (var i = 0; i < got; i++) _heard.Add((buffer[i * 2], buffer[(i * 2) + 1]));
        if (got == 0) Thread.Sleep(1);
    }

    private protected void ListenUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; the player: {_player.Current}, heard {_heard.Count}");
            Listen(48);
        }
    }

    /// <summary>Goes on with another device, and listens until it does.</summary>
    private protected void MoveTo(CaptureDevice? device)
    {
        // What is in the decks is to last until the player has silenced it, as on a device. So they are fuller than usual first, and are not taken as fast as they can be.
        WaitUntil(() => _output.HasFrames(Rate / 2), "the decks are half full");
        var moves = _counting.Moves;
        _player.SetOutputDevice(device?.Device);
        var asked = Stopwatch.GetTimestamp();
        while (_counting.Moves == moves)
        {
            Assert.True(Stopwatch.GetElapsedTime(asked) < TimeSpan.FromSeconds(20), $"timed out waiting until it has moved; the player: {_player.Current}");
            TakeFrames(48);
            for (var since = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(since) < TimeSpan.FromMilliseconds(0.5);) Thread.SpinWait(10);
        }
    }

    private protected void ListenTo(int frame) => ListenUntil(() => _heard.Count >= frame, $"{frame} frames are heard");

    private protected void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}; the player: {_player.Current}");

    /// <summary>Plays the old file until <paramref name="seconds"/> of the overlap with the new one are over.</summary>
    private protected async Task PlayIntoOverlapAsync(double seconds = 0.4)
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, Overlap));
        ListenTo(Start + (int)(seconds * Rate));
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");
    }

    /// <param name="cuts">How many cuts can run at once: the last of an overlap, and that of what is heard.</param>
    private protected void AssertNoClick(int cuts = 1)
    {
        for (var i = 1; i < _heard.Count; i++)
        {
            var (before, now) = (_heard[i - 1], _heard[i]);
            Assert.True(
                Math.Abs(now.Left - before.Left) <= cuts * Steepest && Math.Abs(now.Right - before.Right) <= cuts * Steepest,
                $"a click at frame {i}: from {before} to {now}");
        }
    }

    /// <summary>Within 16-bit rounding of <paramref name="left"/> and <paramref name="right"/>, as gains.</summary>
    private protected static void AssertGains((float Left, float Right) heard, double left, double right)
    {
        Assert.Equal(left * Level, heard.Left, 1e-3);
        Assert.Equal(right * Level, heard.Right, 1e-3);
    }
}
