using System.Buffers.Binary;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The fades of pause, stop, resume and of a file replaced by another, measured on what the capture
/// output plays: the files say in every frame which one it is, which of its frames, and at what gain.
/// </summary>
public sealed class FadeTests : IClassFixture<FadeTests.Files>, IDisposable
{
    private const int Rate = 48000;

    /// <summary>The longest that a cut may take: 5 ms.</summary>
    private const int RampFrames = Rate / 200;

    private readonly Files _files;
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly BreakingEngine _breaking;
    private readonly Player _player;
    private readonly List<Heard> _heard = [];
    private Heard _last = Heard.Nothing;
    private bool _mayJump; // once: a seek while playing moves on without a fade

    public FadeTests(Files files)
    {
        _files = files;
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _breaking = new BreakingEngine(_engine);
        _player = new Player(_breaking, NullLogger<Player>.Instance);
    }

    public void Dispose()
    {
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
    }

    /// <summary>One frame that was played.</summary>
    /// <param name="File">The place of its file in <see cref="Files.Paths"/>; -1 when it is silent.</param>
    /// <param name="Frame">Its place in the file, which starts again every <see cref="Files.Period"/> frames.</param>
    private readonly record struct Heard(int File, int Frame, float Gain)
    {
        public static Heard Nothing { get; } = new(-1, 0, 0);

        public bool Follows(Heard before) => File == before.File && Frame == (before.Frame + 1) % Files.Period;
    }

    /// <summary>Three files of 30 s at the output's rate, whose frames can be told apart at any gain.</summary>
    public sealed class Files : IDisposable
    {
        public const int Period = 32767;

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
            Brief = Write("brief.wav", Signs[0], Rate * 3 / 10);
        }

        private string Write(string name, (int Left, int Right) signs, int frames)
        {
            var path = TestMedia.WriteToneWav(_folder, name, Rate, frames, amplitude: 0);
            var bytes = File.ReadAllBytes(path);
            for (var i = 0; i < frames; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + (i * 4)), (short)(signs.Left * ((i % Period) + 1)));
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(46 + (i * 4)), (short)(signs.Right * Level));
            }

            File.WriteAllBytes(path, bytes);
            return path;
        }

        internal static float LevelOf(float right) => Math.Abs(right) * 32768 / Level;

        internal static int FileOf(float left, float right) => Array.IndexOf(Signs, (Math.Sign(left), Math.Sign(right)));

        internal static int FrameOf(float left, float right) => (int)Math.Round(Math.Abs(left / right) * Level) - 1;

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    /// <summary>The real engine, which also reports a failure when told to.</summary>
    private sealed class BreakingEngine(IAudioEngine inner) : IAudioEngine
    {
        public void Break(AudioError error) => Failed?.Invoke(this, new AudioFailedEventArgs(error, "broke"));

        public event EventHandler<AudioFailedEventArgs>? Failed;

        public AudioOpenResult Open(string path) => inner.Open(path);
        public AudioOpenResult Prepare(string path) => inner.Prepare(path);
        public void SwitchToPrepared() => inner.SwitchToPrepared();
        public AudioError Play(TimeSpan fadeIn) => inner.Play(fadeIn);
        public void FadeOut(TimeSpan length) => inner.FadeOut(length);
        public bool IsFadedOut => inner.IsFadedOut;
        public AudioError Pause() => inner.Pause();
        public void Seek(TimeSpan position) => inner.Seek(position);
        public void SetVolume(double gain) => inner.SetVolume(gain);
        public void Close() => inner.Close();
        public TimeSpan Position => inner.Position;
        public bool HasEnded => inner.HasEnded;
        public event EventHandler? Ended { add => inner.Ended += value; remove => inner.Ended -= value; }
        public event EventHandler? FadedOut { add => inner.FadedOut += value; remove => inner.FadedOut -= value; }
        public event EventHandler<TimeSpan>? DurationChanged { add => inner.DurationChanged += value; remove => inner.DurationChanged -= value; }
        public void Dispose() { } // the test class owns the inner engine
    }

    // ------------------------------------------------------------------ listening

    /// <summary>
    /// Plays up to <paramref name="frames"/> frames, 10 ms at a time as a device does, and checks that
    /// they hold no click: what is heard goes on frame by frame with a gain that glides, or begins from silence.
    /// </summary>
    private Heard[] Listen(int frames)
    {
        var from = _heard.Count;
        var period = new float[480 * 2];
        while (_heard.Count - from < frames)
        {
            var got = _capture.Drain(period.AsSpan(0, Math.Min(480, frames - (_heard.Count - from)) * 2));
            if (got == 0) break;
            for (var i = 0; i < got; i++) Hear(period[i * 2], period[(i * 2) + 1]);
            if (_last.Gain == 0) break; // the end of a fade out; what comes next is for the next call
        }

        return [.. _heard.Skip(from)];
    }

    private void Hear(float left, float right)
    {
        var now = right == 0 ? Heard.Nothing : new Heard(Files.FileOf(left, right), Files.FrameOf(left, right), Files.LevelOf(right));
        // The steepest: up and in a cut 5 ms for all of it; down at the start of an 80 ms fade its curve, 1 / ln(100) in a hundredth of the time.
        const float Rise = 1.01f / RampFrames, Fall = 1.01f * 0.2171f / (Rate * 80 / 1000 / 100f);
        if (_last.Gain == 0)
        {
            Assert.True(now.Gain <= Rise || now.Frame == 0 || _mayJump, $"began with a click: {now}");
            _mayJump = false;
        }
        else
        {
            Assert.True(now.Gain - _last.Gain is <= Rise and >= -Fall, $"the level jumped: {_last}, {now}");
            if (now.Gain > 0 && !now.Follows(_last))
            {
                Assert.True(_mayJump, $"frames are missing: {_last}, {now}");
                _mayJump = false;
            }
        }

        _last = now;
        _heard.Add(now);
    }

    /// <summary>Plays until <paramref name="condition"/> holds.</summary>
    private void ListenUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; the player: {_player.Current}");
            if (Listen(480).Length == 0) Thread.Sleep(1);
        }
    }

    private void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}; the player: {_player.Current}");

    /// <summary>Plays until the output is silent and holds, and returns what was heard until then.</summary>
    private Heard[] ListenToSilence()
    {
        var from = _heard.Count;
        // Not only by IsFadedOut, which is over once another file starts.
        ListenUntil(() => _capture.IsFadedOut || (_heard.Count > from && _last.Gain == 0), "it is silent");
        return [.. _heard.Skip(from)];
    }

    private async Task PlayFileAsync(int file) => await _player.OpenAsync(_files.Paths[file]);

    /// <summary>Plays the first file for the given time, in full.</summary>
    private async Task PlayAsync(double seconds = 1)
    {
        await PlayFileAsync(0);
        ListenUntil(() => _heard.Count >= seconds * Rate, "the time is over");
        Assert.All(_heard, heard => Assert.Equal((0, 1f), (heard.File, heard.Gain)));
    }

    private void Do(Action<Player> command, PlayerState state)
    {
        command(_player);
        WaitUntil(() => _player.Current.State == state, state.ToString());
    }

    private static int FrameAt(TimeSpan position) => (int)(Math.Round(position.TotalSeconds * Rate) % Files.Period);

    private static void AssertFallsAsTheCurve(Heard[] fade)
    {
        for (var i = 1; i < fade.Length; i++) Assert.True(fade[i].Gain <= fade[i - 1].Gain, "the level rose");
        // 1 - ln(p) / ln(100), worked out by hand for p per cent of the time.
        foreach (var (percent, expected) in new[] { (1, 1.0), (5, 0.6505), (10, 0.5), (25, 0.3010), (50, 0.1505), (75, 0.0625), (100, 0.0) })
            Assert.Equal(expected, fade[(fade.Length * percent / 100) - 1].Gain, 0.002);
    }

    // ------------------------------------------------------------------ each fade

    [Theory]
    [InlineData(true, 500)]
    [InlineData(false, 80)]
    public async Task Stop_fades_out_on_its_curve(bool smooth, int milliseconds)
    {
        _player.SetSmoothFades(smooth);
        await PlayAsync();

        Do(player => player.Stop(), PlayerState.Stopped); // at once, though it is still heard

        Assert.Equal(TimeSpan.Zero, _player.Current.Position);
        var fade = ListenToSilence();
        Assert.Equal(Rate * milliseconds / 1000, fade.Length);
        AssertFallsAsTheCurve(fade);
        Assert.Empty(Listen(480));
    }

    [Fact]
    public async Task Pause_fades_out_on_its_curve_and_resume_fades_in_from_the_next_frame()
    {
        await PlayAsync();

        Do(player => player.Pause(), PlayerState.Paused);
        var fade = ListenToSilence();

        Assert.Equal(Rate / 2, fade.Length);
        AssertFallsAsTheCurve(fade);
        Assert.Empty(Listen(480));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(1.5), "the position is where it went silent");

        Do(player => player.Play(), PlayerState.Playing);
        var resumed = Listen(Rate / 2);
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(1.5)), resumed[0].Frame);
        Assert.Equal(resumed.Select(heard => heard.Gain).Order(), resumed.Select(heard => heard.Gain));
        Assert.InRange(Array.FindIndex(resumed, heard => heard.Gain == 1), Rate * 24 / 100, Rate * 26 / 100);
    }

    [Fact]
    public async Task Without_smooth_fades_pause_takes_5_ms_and_resume_50()
    {
        _player.SetSmoothFades(false);
        await PlayAsync();

        Do(player => player.Pause(), PlayerState.Paused);

        Assert.InRange(ListenToSilence().Length, 1, RampFrames);
        WaitUntil(() => _player.Current.Position == TimeSpan.FromMilliseconds(1005), "the position is where it went silent");
        Do(player => player.Play(), PlayerState.Playing);
        var resumed = Listen(Rate / 10);
        Assert.Equal(FrameAt(TimeSpan.FromMilliseconds(1005)), resumed[0].Frame);
        Assert.InRange(Array.FindIndex(resumed, heard => heard.Gain == 1), Rate * 49 / 1000, Rate * 51 / 1000);
    }

    [Theory]
    [InlineData(true, Rate / 2)]
    [InlineData(false, RampFrames)]
    public async Task Another_file_starts_in_full_once_the_one_that_plays_has_faded_out(bool smooth, int frames)
    {
        _player.SetSmoothFades(smooth);
        await PlayAsync();

        await PlayFileAsync(1);

        Assert.Equal((PlayerState.Playing, _files.Paths[1], TimeSpan.Zero), (_player.Current.State, _player.Current.Path, _player.Current.Position));
        var fade = ListenToSilence();
        Assert.Equal(frames, fade.Length);
        Assert.All(fade.SkipLast(1), heard => Assert.Equal(0, heard.File));
        if (smooth) AssertFallsAsTheCurve(fade);
        var from = _heard.Count;
        ListenUntil(() => _heard.Count >= from + 4800, "the new file plays");
        Assert.Equal(Enumerable.Range(0, 4800).Select(i => new Heard(1, i, 1)), _heard.Skip(from).Take(4800));
        WaitUntil(() => _player.Current.Position >= TimeSpan.FromSeconds(0.1), "the position is the new file's");
    }

    [Fact]
    public async Task Another_file_starts_at_once_while_paused()
    {
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(1.5), "the pause is over");

        await PlayFileAsync(1);

        Assert.Equal(new Heard(1, 0, 1), Listen(480)[0]);
    }

    [Theory]
    [InlineData(PlayerState.Paused)]
    [InlineData(PlayerState.Stopped)]
    public async Task Another_file_does_not_wait_for_the_rest_of_a_pause_or_a_stop(PlayerState state)
    {
        await PlayAsync();
        Do(player => { if (state == PlayerState.Paused) player.Pause(); else player.Stop(); }, state);
        Listen(4800);

        await PlayFileAsync(1);

        Assert.Equal(RampFrames, ListenToSilence().Length);
        ListenUntil(() => _last.File == 1, "the new file plays");
    }

    [Theory]
    [InlineData(AudioError.CorruptFile)]
    [InlineData(AudioError.DeviceLost)]
    public async Task An_error_stops_without_a_fade(AudioError error)
    {
        await PlayAsync();

        _breaking.Break(error);

        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "stopped");
        Assert.Equal(error, _player.Current.LastError?.Error);
        Assert.Empty(Listen(480));
    }

    [Fact]
    public async Task A_file_that_cannot_open_lets_the_one_that_plays_fade_out()
    {
        await PlayAsync();

        var opened = await _player.OpenAsync(Path.Combine(Path.GetTempPath(), "missing.wav"));

        Assert.Equal((PlayerState.Stopped, AudioError.UnreadableFile), (opened.State, opened.LastError?.Error));
        AssertFallsAsTheCurve(ListenToSilence());
        Assert.Empty(Listen(480));
        await PlayFileAsync(1);
        ListenUntil(() => _last.File == 1, "a file that can open plays");
    }

    [Theory]
    [InlineData(AudioError.CorruptFile)]
    [InlineData(AudioError.DeviceLost)]
    public async Task The_new_file_plays_when_the_old_one_fails_while_it_fades_out(AudioError error)
    {
        await PlayAsync();
        await PlayFileAsync(1);
        Listen(480);

        _breaking.Break(error);

        WaitUntil(() => _engine.Position == TimeSpan.Zero, "the new file is in its place");
        _last = Heard.Nothing; // the failure ended the old one at once
        ListenUntil(() => _last.File == 1, "the new file plays");
        Assert.Equal((PlayerState.Playing, null), (_player.Current.State, _player.Current.LastError));
        Assert.Contains(new Heard(1, 0, 1), _heard);
    }

    [Fact]
    public async Task An_error_during_the_fade_of_a_stop_changes_nothing()
    {
        await PlayAsync();
        Do(player => player.Stop(), PlayerState.Stopped);

        _breaking.Break(AudioError.DeviceLost);
        Do(player => player.Play(), PlayerState.Playing); // queued after it

        Assert.Null(_player.Current.LastError);
        _last = Heard.Nothing; // the failure ended it at once
        Assert.Equal(new Heard(0, 0, 1), Listen(480)[0]);
    }

    // ------------------------------------------------------------------ the end of the file

    [Fact]
    public async Task A_file_that_ends_while_a_pause_fades_out_stays_paused_and_play_then_goes_on_past_its_end()
    {
        await _player.OpenAsync(_files.Brief);
        Listen(4800);
        Do(player => player.Pause(), PlayerState.Paused);

        ListenUntil(() => _player.Current.Position == TimeSpan.FromSeconds(0.3), "it is at its end");

        Assert.Equal((PlayerState.Paused, false), (_player.Current.State, _player.Current.HasEnded));
        Do(player => player.Play(), PlayerState.Stopped);
        Assert.True(_player.Current.HasEnded);
    }

    [Fact]
    public async Task A_file_that_ends_while_it_fades_out_makes_way_for_the_new_one()
    {
        await _player.OpenAsync(_files.Brief);
        Listen(4800);

        await PlayFileAsync(1);

        _last = Heard.Nothing; // the end of the file is not faded to 0
        ListenAcrossTheEnd();
        Assert.Contains(new Heard(1, 0, 1), _heard);
        Assert.False(_player.Current.HasEnded);
    }

    /// <summary>Plays on into the second file, over the end of the first, where the level is what the fade had reached.</summary>
    private void ListenAcrossTheEnd()
    {
        var buffer = new float[480 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (_last.File != 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "the new file does not play");
            var got = _capture.Drain(buffer);
            for (var i = 0; i < got; i++)
            {
                _last = new Heard(Files.FileOf(buffer[i * 2], buffer[(i * 2) + 1]), Files.FrameOf(buffer[i * 2], buffer[(i * 2) + 1]), Files.LevelOf(buffer[(i * 2) + 1]));
                _heard.Add(_last);
            }

            if (got == 0) Thread.Sleep(1);
        }
    }

    // ------------------------------------------------------------------ one command during the fade of another

    public enum Asked
    {
        Pause,
        Play,
        Stop,
        Open,
        Seek,
    }

    /// <summary>Where the commands lead, whatever is still heard.</summary>
    private (PlayerState State, int File) _expected;

    /// <summary>Set by a command that goes to another place: the frame to be heard from there on, after how many others.</summary>
    private (int Frame, int After)? _start;

    private bool HasReachedStart()
    {
        if (_start is not { } start) return true;
        if (!_heard.Skip(start.After).Any(heard => heard.File == _expected.File && heard.Frame == start.Frame)) return false;
        _start = null;
        return true;
    }

    private async Task AskAsync(Asked command, int file, TimeSpan position)
    {
        var state = _expected.State;
        switch (command)
        {
            case Asked.Pause:
                if (state == PlayerState.Playing) _expected.State = PlayerState.Paused;
                _player.Pause();
                break;
            case Asked.Play:
                if (state == PlayerState.Stopped) _start = (0, _heard.Count);
                _expected.State = PlayerState.Playing;
                _player.Play();
                break;
            case Asked.Stop:
                _expected.State = PlayerState.Stopped;
                _player.Stop();
                break;
            case Asked.Open:
                _expected = (PlayerState.Playing, file);
                _start = (0, _heard.Count);
                await PlayFileAsync(file);
                break;
            case Asked.Seek:
                if (state == PlayerState.Stopped) return;
                _start = (FrameAt(position), _heard.Count);
                _mayJump |= state == PlayerState.Playing;
                _player.Seek(position);
                WaitUntil(() => _player.Current.Position == position, "it is at the position");
                break;
        }

        WaitUntil(() => _player.Current.State == _expected.State && _player.Current.Path == _files.Paths[_expected.File], $"{command} has run");
    }

    /// <summary>Lets every fade end and checks that the player is, and sounds, as it was asked last.</summary>
    private void AssertSettles()
    {
        var (state, file) = _expected;
        switch (state)
        {
            case PlayerState.Playing:
                ListenUntil(() => HasReachedStart() && _last.File == file && _last.Gain == 1, "the file plays in full");
                WaitUntil(() => Math.Abs((_player.Current.Position - _engine.Position).TotalSeconds) < 0.001, "the position is the engine's");
                break;
            case PlayerState.Paused:
                ListenUntil(() => _player.Current.Position == _engine.Position && Listen(480).Length == 0, "the pause is over");
                var at = _player.Current.Position;
                if (!HasReachedStart()) Assert.Equal(_start!.Value.Frame, FrameAt(at));
                _start = null;
                var paused = _heard.Count;
                Do(player => player.Play(), PlayerState.Playing);
                ListenUntil(() => _last.Gain == 1, "it plays in full again");
                Assert.Equal((file, FrameAt(at)), (_heard[paused].File, _heard[paused].Frame));
                break;
            case PlayerState.Stopped:
                ListenToSilence();
                Assert.Empty(Listen(480));
                var before = _heard.Count;
                Do(player => player.Play(), PlayerState.Playing);
                ListenUntil(() => _heard.Count > before, "it plays again");
                Assert.Equal(new Heard(file, 0, 1), _heard[before]);
                _start = null;
                break;
        }

        _mayJump = false;
        Assert.Equal(_files.Paths[file], _player.Current.Path);
        Assert.Null(_player.Current.LastError);
    }

    public static TheoryData<bool, Asked, Asked, int> Interruptions()
    {
        var data = new TheoryData<bool, Asked, Asked, int>();
        foreach (var smooth in new[] { true, false })
            foreach (var first in new[] { Asked.Pause, Asked.Stop, Asked.Open, Asked.Play })
                foreach (var second in Enum.GetValues<Asked>())
                    foreach (var after in smooth ? new[] { 0, 1, 480, 4800, 23_999 } : [0, 100, 1000])
                        data.Add(smooth, first, second, after);
        return data;
    }

    [Theory]
    [MemberData(nameof(Interruptions))]
    public async Task A_command_during_a_fade_leads_to_the_state_asked_for_last_without_a_click(bool smooth, Asked first, Asked second, int after)
    {
        _player.SetSmoothFades(smooth);
        _expected = (PlayerState.Playing, 0);
        await PlayAsync(0.1);
        if (first == Asked.Play)
        {
            await AskAsync(Asked.Pause, 0, default);
            ListenToSilence();
            WaitUntil(() => _player.Current.Position == _engine.Position, "the pause is over");
        }

        await AskAsync(first, 1, default);
        Listen(after);
        var target = TimeSpan.FromSeconds(7);
        await AskAsync(second, 2, target);

        if (second == Asked.Seek && _expected.State == PlayerState.Paused)
        {
            ListenUntil(() => _player.Current.Position == _engine.Position && Listen(480).Length == 0, "the pause is over");
            Assert.Equal(target, _player.Current.Position); // not further, though the fade went on
        }

        AssertSettles();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Commands_in_a_burst_lead_to_the_state_asked_for_last(bool smooth)
    {
        _player.SetSmoothFades(smooth);
        _expected = (PlayerState.Playing, 0);
        await PlayAsync(0.1);
        _player.Pause();
        _player.Play();
        _player.Stop();
        _player.Play();
        _player.Pause();
        _ = _player.OpenAsync(_files.Paths[1]);
        _player.Pause();
        _player.TogglePlayPause();
        await _player.OpenAsync(_files.Paths[2]);
        _player.Pause();

        WaitUntil(() => _player.Current.State == PlayerState.Paused && _player.Current.Path == _files.Paths[2], "all have run");
        _expected = (PlayerState.Paused, 2);
        _start = (0, _heard.Count);
        AssertSettles();
        Assert.DoesNotContain(_heard, heard => heard.File == 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Random_commands_at_random_moments_never_click_and_lead_to_the_state_asked_for_last(int seed)
    {
        var random = new Random(seed);
        _expected = (PlayerState.Playing, 0);
        await PlayAsync(0.1);
        for (var i = 0; i < 60; i++)
        {
            if (random.Next(5) == 0) _player.SetSmoothFades(random.Next(2) == 0);
            await AskAsync((Asked)random.Next(5), (_expected.File + 1 + random.Next(2)) % 3, TimeSpan.FromSeconds(random.Next(1, 10)));
            Listen(random.Next(4) switch { 0 => 0, 1 => random.Next(500), 2 => random.Next(5000), _ => random.Next(30_000) });
            if (random.Next(6) == 0) AssertSettles();
            if (_expected.State != _player.Current.State) _expected.State = _player.Current.State; // settling plays on
        }

        AssertSettles();
    }
}
