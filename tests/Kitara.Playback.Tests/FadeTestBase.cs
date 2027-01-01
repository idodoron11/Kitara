using System.Diagnostics;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Settings.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// A player whose sound is measured on what the capture output plays: the files say in every frame
/// which one it is, which of its frames, and at what gain. All that is heard is checked for clicks.
/// </summary>
public abstract class FadeTestBase : IClassFixture<FadeTestBase.Files>, IDisposable
{
    private protected const int Rate = 48000;

    /// <summary>The longest that a cut may take: 5 ms.</summary>
    private protected const int RampFrames = Rate / 200;

    private protected readonly Files _files;
    private protected readonly CaptureAudioOutput _capture = new();
    private protected readonly CaptureDevice _speakers = new(new AudioDevice("1", "Speakers"), Rate); // the default one
    private protected readonly CaptureDevice _headphones = new(new AudioDevice("2", "Headphones"), Rate); // at the same rate, so each frame can still be told
    private protected readonly ListenedOutput _output;
    private protected readonly AudioEngine _engine;
    private protected readonly BreakingEngine _breaking;
    private protected readonly FakeTime _time = new();
    private protected readonly Player _player;
    private protected readonly List<Heard> _heard = [];
    private protected Heard _last = Heard.Nothing;
    private protected int? _endsAt; // the last frame of the brief file, while that plays: it may end at any level

    /// <param name="closingTime">As for <see cref="Player"/>.</param>
    /// <param name="patience">As for <see cref="AudioEngine"/>.</param>
    protected FadeTestBase(Files files, TimeProvider? closingTime = null, TimeSpan? patience = null)
    {
        _files = files;
        _output = new ListenedOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance, patience: patience);
        _breaking = new BreakingEngine(_engine);
        _capture.Devices = [_speakers, _headphones];
        _player = new Player(_breaking, NullLogger<Player>.Instance, _time, closingTime);
    }

    public virtual void Dispose()
    {
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
    }

    /// <summary>One frame that was played.</summary>
    /// <param name="File">The place of its file in <see cref="Files.Paths"/>; -1 when it is silent.</param>
    /// <param name="Frame">Its place in the file, which starts again every <see cref="Files.Period"/> frames.</param>
    protected readonly record struct Heard(int File, int Frame, float Gain)
    {
        public static Heard Nothing { get; } = new(-1, 0, 0);

        public bool Follows(Heard before) => File == before.File && Frame == (before.Frame + 1) % Files.Period;
    }

    /// <summary>Three files of 30 s at the output's rate, whose frames can be told apart at any gain.</summary>
    public sealed class Files : IDisposable
    {
        public const int Period = 32767;

        public const int BriefFrames = Rate * 3 / 10;

        private const short Level = 16384;

        private readonly string _folder = TestMedia.TempFolder();

        // The signs of the two channels say which file it is, and their ratio which frame.
        private static readonly (int Left, int Right)[] Signs = [(1, 1), (1, -1), (-1, 1)];

        public IReadOnlyList<string> Paths { get; }

        /// <summary>As the first, but it lasts only 300 ms.</summary>
        public string Brief { get; }

        public Files()
        {
            Paths = [.. Signs.Select((signs, i) => Write($"{i}.wav", signs, 30 * Rate))];
            Brief = Write("brief.wav", Signs[0], BriefFrames);
        }

        private string Write(string name, (int Left, int Right) signs, int frames) =>
            TestMedia.WriteWav(_folder, name, Rate, frames, i => ((short)(signs.Left * ((i % Period) + 1)), (short)(signs.Right * Level)));

        internal static float LevelOf(float right) => Math.Abs(right) * 32768 / Level;

        internal static int FileOf(float left, float right) => Array.IndexOf(Signs, (Math.Sign(left), Math.Sign(right)));

        internal static int FrameOf(float left, float right) => (int)Math.Round(Math.Abs(left / right) * Level) - 1;

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    // ------------------------------------------------------------------ listening

    /// <summary>
    /// Plays up to <paramref name="frames"/> frames, 10 ms at a time as a device does, and checks that
    /// they hold no click: what is heard goes on frame by frame with a gain that glides, or begins from silence.
    /// </summary>
    private protected Heard[] Listen(int frames)
    {
        var from = _heard.Count;
        var period = new float[480 * 2];
        while (_heard.Count - from < frames)
        {
            var wanted = Math.Min(480, frames - (_heard.Count - from));
            WaitForFrames(wanted);
            var got = _capture.Drain(period.AsSpan(0, wanted * 2));
            if (got == 0) break;
            for (var i = 0; i < got; i++) Hear(period[i * 2], period[(i * 2) + 1]);
            if (_last.Gain == 0) break; // the end of a fade out; what comes next is for the next call
        }

        return [.. _heard.Skip(from)];
    }

    /// <summary>
    /// This takes sound far faster than a device, so it could empty what is read ahead before the file's thread gets to go on. A device would play silence then, from one frame to
    /// the next, and a fade would run out unheard: no fault of the player's. Whatever is missing after this wait counts as before.
    /// </summary>
    private void WaitForFrames(int frames)
    {
        if (!_output.HasFrames(frames)) SpinWait.SpinUntil(() => _output.HasFrames(frames), TimeSpan.FromSeconds(5));
    }

    private void Hear(float left, float right)
    {
        var now = right == 0 ? Heard.Nothing : new Heard(Files.FileOf(left, right), Files.FrameOf(left, right), Files.LevelOf(right));
        // The steepest: up and in a cut 5 ms for all of it; down at the start of an 80 ms fade its curve, 1 / ln(100) in a hundredth of the time.
        // Another device is cut to and from on top of that, and a file may begin while it is.
        const float Ramp = 1.01f / RampFrames, Curve = 1.01f * 0.2171f / (Rate * 80 / 1000 / 100f);
        var isMoving = _heard.Count < _movesUntil;
        var (rise, fall) = isMoving ? (2 * Ramp, Curve + Ramp) : (Ramp, Curve);
        var change = now.Gain - _last.Gain;
        var ended = _last.File == 0 && _last.Frame == _endsAt;
        if (_last.Gain == 0 || ended)
        {
            var joins = ended && now.Frame == 0 && change <= rise && change >= -fall; // also while it fades
            Assert.True(joins || now.Gain <= rise || now is { Frame: 0, Gain: >= 1 - Ramp } || (isMoving && now.Frame == 0), $"began with a click: {now}");
        }
        else
        {
            Assert.True(change <= rise && change >= -fall, $"the level jumped: {_last}, {now}");
            Assert.True(now.Gain == 0 || now.Follows(_last), $"frames are missing: {_last}, {now}");
        }

        _last = now;
        _heard.Add(now);
    }

    /// <summary>Plays until <paramref name="condition"/> holds.</summary>
    private protected void ListenUntil(Func<bool> condition, string what, int step = 480)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; the player: {_player.Current}");
            if (Listen(step).Length == 0) Thread.Sleep(1);
        }
    }

    /// <summary>Does what makes the player go on with another device, and listens to how the one before falls silent, until <paramref name="isOver"/> (else until it has moved).</summary>
    private protected void ListenThroughMove(Action change, Func<bool>? isOver = null)
    {
        WaitUntil(() => _output.HasFrames(4 * RampFrames), "there is enough to fall silent with");
        var moves = _breaking.Moves;
        var period = new float[48 * 2];
        List<float> taken = [];
        _output.Listen = () =>
        {
            var got = _capture.Drain(period);
            taken.AddRange(period.AsSpan(0, got * 2)); // looked at below: this is the player's thread
            return got;
        };
        change();
        WaitUntil(isOver ?? (() => _breaking.Moves > moves), "it has moved");
        _output.Listen = null;
        _movesUntil = int.MaxValue;
        for (var i = 0; i < taken.Count; i += 2) Hear(taken[i], taken[i + 1]);
        _movesUntil = _heard.Count + RampFrames + 1;
    }

    private int _movesUntil; // so many frames are heard

    private protected void MoveTo(CaptureDevice? device) => ListenThroughMove(() => _player.SetOutputDevice(device?.Device));

    private protected void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}; the player: {_player.Current}");

    /// <summary>Plays until the output is silent and holds, and returns what was heard until then.</summary>
    private protected Heard[] ListenToSilence()
    {
        var from = _heard.Count;
        // Not only by IsFadedOut, which is over once another file starts.
        ListenUntil(() => _capture.IsFadedOut || (_heard.Count > from && _last.Gain == 0), "it is silent");
        return [.. _heard.Skip(from)];
    }

    /// <summary>Plays the brief file up to <paramref name="frames"/>.</summary>
    private protected async Task PlayBriefAsync(int frames)
    {
        await OpenAsync(_files.Brief);
        _endsAt = Files.BriefFrames - 1;
        var until = _heard.Count + frames;
        ListenUntil(() => _heard.Count >= until, "the time is over", step: 48);
    }

    /// <summary>Takes what plays on a thread of its own, as a device does whatever the player is doing, until disposed; then it has been heard.</summary>
    /// <param name="until">It takes nothing more once this holds. It is so much faster than a real one that a whole file can else be over before the test goes on.</param>
    private protected Device StartDevice(Func<bool>? until = null) => new(this, until);

    private protected sealed class Device : IDisposable
    {
        private readonly FadeTestBase _test;
        private readonly Func<bool>? _until;
        private readonly List<float> _played = [];
        private readonly Thread _thread;
        private volatile bool _stops;

        public Device(FadeTestBase test, Func<bool>? until)
        {
            _test = test;
            _until = until;
            _thread = new Thread(Run) { IsBackground = true };
            _thread.Start();
        }

        private void Run()
        {
            var period = new float[48 * 2];
            while (!_stops && _until?.Invoke() != true)
            {
                var got = _test._capture.Drain(period);
                _played.AddRange(period.AsSpan(0, got * 2));
                if (got > 0) continue;
                // Not at once again: a fade that goes on without frames would be over before the player hears of anything.
                var dry = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(dry) < TimeSpan.FromMilliseconds(0.2)) Thread.SpinWait(10);
            }
        }

        public void Dispose()
        {
            _stops = true;
            _thread.Join();
            for (var i = 0; i < _played.Count; i += 2) _test.Hear(_played[i], _played[i + 1]);
        }
    }

    private protected async Task PlayFileAsync(int file) => await OpenAsync(_files.Paths[file]);

    /// <summary>Has the player open a file that is listened to next.</summary>
    private protected virtual Task OpenAsync(string path) => _player.OpenAsync(path);

    /// <summary>Plays the first file for the given time, in full.</summary>
    private protected async Task PlayAsync(double seconds = 1)
    {
        await PlayFileAsync(0);
        ListenUntil(() => _heard.Count >= seconds * Rate, "the time is over");
        Assert.All(_heard, heard => Assert.Equal((0, 1f), (heard.File, heard.Gain)));
    }

    private protected void Do(Action<Player> command, PlayerState state)
    {
        command(_player);
        WaitUntil(() => _player.Current.State == state, state.ToString());
    }

    private protected static int FrameAt(TimeSpan position) => (int)(Math.Round(position.TotalSeconds * Rate) % Files.Period);

    private protected static void AssertFallsAsTheCurve(Heard[] fade) => FadeCurve.AssertFollowed([.. fade.Select(heard => heard.Gain)]);
}
