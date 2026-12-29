using Kitara.Audio;
using Kitara.Audio.Tests;

namespace Kitara.Playback.Tests;

/// <summary>
/// What always holds for the sound, whatever is asked of the player in whatever order: many random operations from
/// seeded numbers, most of them skips and controls within an overlap, over the real engine.
/// </summary>
public sealed class RandomSkipTests : OverlapTestBase
{
    /// <summary>How many seeds run; KITARA_RANDOM_SEEDS asks for more than the usual few.</summary>
    private static readonly int SeedCount = int.TryParse(Environment.GetEnvironmentVariable("KITARA_RANDOM_SEEDS"), out var count) ? count : 10;

    private const int Steps = 60;

    /// <summary>Ramps of 5 ms that can come together: the cut of what is heard, that of an overlap, a fade in, the volume, and the start or end of a file, which takes twice as long.</summary>
    private const int Ramps = 5;

    private bool _isMoved; // to the device that is not the default one
    private Crossfade? _next; // how the one that follows by itself overlaps

    // What each is on the left and on the right.
    private static readonly (double Left, double Right)[] Levels = [(1, 0), (0, 1), (-1, 0), (0, -1), (0.5, 0.5)];

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, SeedCount)];

    /// <summary>A file at one level that rises and falls in 10 ms, so it may begin and end anywhere without a click.</summary>
    private string WriteRounded(int file) => TestMedia.WriteWav(_folder, $"{file}.wav", Rate, (3 + file) * Rate, i =>
    {
        var level = 16384 * Math.Min(1, Math.Min(i, ((3 + file) * Rate) - i) / 480.0);
        return ((short)(Levels[file].Left * level), (short)(Levels[file].Right * level));
    });

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task No_order_of_commands_makes_a_click_or_leaves_another_file_playing_than_the_last(int seed)
    {
        var random = new Random(seed);
        string[] files = [.. Enumerable.Range(0, Levels.Length).Select(WriteRounded)];
        var bad = Path.Combine(_folder, "bad.wav"); // it can't be opened
        await File.WriteAllTextAsync(bad, "not audio", TestContext.Current.CancellationToken);
        var done = new List<string>();
        Crossfade PickCrossfade() => new(TimeSpan.FromSeconds(random.Next(1, 4)), TimeSpan.FromSeconds(random.NextDouble() * 2 * random.Next(2)));
        string Pick() => files[random.Next(files.Length)];

        async Task DoAsync()
        {
            var path = random.Next(5) == 0 ? bad : Pick();
            var crossfade = random.Next(4) == 0 ? null : PickCrossfade();
            var how = $"{Path.GetFileNameWithoutExtension(path)} {(crossfade is null ? "alone" : $"over {crossfade.Period.TotalSeconds} s, {crossfade.FadeIn.TotalSeconds:0.###} s")}";
            switch (random.Next(13))
            {
                case 0 or 1 or 2 or 3:
                    done.Add($"open {how}");
                    var opened = await _player.OpenAsync(path, crossfade).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                    Assert.Equal((path == bad ? PlayerState.Stopped : PlayerState.Playing, path, path == bad), (opened.State, opened.Path, opened.LastError is not null));
                    break;
                case 4:
                    done.Add("pause");
                    _player.Pause();
                    break;
                case 5 or 6:
                    done.Add("play");
                    _player.Play();
                    break;
                case 7:
                    var place = random.NextDouble() * 4;
                    done.Add($"seek {place:0.###}");
                    _player.Seek(TimeSpan.FromSeconds(place));
                    break;
                case 8:
                    done.Add("stop");
                    _player.Stop();
                    break;
                case 9:
                    done.Add($"follow with {how}");
                    _next = crossfade;
                    _ = _player.PrepareNextAsync(path, crossfade);
                    break;
                case 10:
                    var gain = random.Next(3) / 2.0;
                    done.Add($"volume {gain}");
                    _player.SetVolume(gain);
                    break;
                case 11:
                    done.Add("another device");
                    MoveTo(_isMoved ? null : _headphones);
                    _isMoved = !_isMoved;
                    break;
                default:
                    var smooth = random.Next(2) == 0;
                    done.Add($"smooth {smooth}");
                    _player.SetSmoothFades(smooth);
                    break;
            }
        }

        try
        {
            await _player.OpenAsync(files[0]);
            for (var step = 0; step < Steps; step++)
            {
                await DoAsync();
                if (random.Next(3) == 0) continue; // the next one comes with nothing heard in between
                await SettleAsync();
                var frames = random.Next(2) == 0 ? random.Next(400) : random.Next(Rate);
                done.Add($"{frames} frames from {_heard.Count}, {_player.Current.State} {Path.GetFileName(_player.Current.Path)} {_player.Current.Position}");
                Take(frames);
            }

            _player.SetVolume(1);
            var last = Pick();
            Assert.Equal(last, (await _player.OpenAsync(last, PickCrossfade())).Path);
            await SettleAsync();
            var from = _heard.Count;
            ListenUntil(() => _heard.Count >= from + (Rate / 10) && (_heard[^1].Left != 0 || _heard[^1].Right != 0), "something is heard");
            _player.Seek(TimeSpan.FromSeconds(0.5)); // which ends all else
            await SettleAsync();
            ListenTo(_heard.Count + Rate);

            Assert.Equal((PlayerState.Playing, last), (_player.Current.State, _player.Current.Path));
            var (left, right) = Levels[Array.IndexOf(files, last)];
            AssertGains(_heard[^1], left, right);
            AssertNoClick(Ramps);
        }
        catch (Exception ex) when (ex is Xunit.Sdk.IAssertionException or TimeoutException)
        {
            Assert.Fail($"seed {seed}, after {string.Join(", ", done.TakeLast(30))}: {ex.Message}");
        }
    }

    /// <summary>Waits until all that was asked so far has reached the player.</summary>
    private async Task SettleAsync()
    {
        await _player.HoldNextAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        _player.LetNextStart(_next);
    }

    /// <summary>Takes up to so many frames, as far as there are any: paused, stopped or at the end there are none.</summary>
    private void Take(int frames)
    {
        var end = _heard.Count + frames;
        for (var dry = 0; _heard.Count < end && dry < 5;)
        {
            var before = _heard.Count;
            Listen(Math.Min(48, end - before));
            dry = _heard.Count == before ? dry + 1 : 0;
        }
    }
}
