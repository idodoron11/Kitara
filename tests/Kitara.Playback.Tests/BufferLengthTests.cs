using Kitara.Audio;
using Kitara.Audio.Tests;

namespace Kitara.Playback.Tests;

/// <summary>However much of the file was read ahead, all that acts on the sound acts at once: each test is the same with the normal buffer and with the longest, full.</summary>
public sealed class BufferLengthTests(FadeTestBase.Files files) : FadeTestBase(files)
{
    private async Task PlayWithFullBufferAsync(int seconds, IFileEqualiser? equaliser = null)
    {
        _player.SetBufferLength(TimeSpan.FromSeconds(seconds));
        await _player.OpenAsync(_files.Paths[0], equaliser: equaliser);
        WaitUntilFull(seconds);
        Assert.Equal(4800, Listen(4800).Length);
        WaitUntilFull(seconds);
    }

    private void WaitUntilFull(int seconds) =>
        WaitUntil(() => _output.LeftIn(_output.PlayingDeck) >= Math.Min((long)seconds * Rate, (30 * Rate) - 4800), "the buffer is full, or has the whole file");

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task The_volume_changes_within_5_ms(int seconds)
    {
        await PlayWithFullBufferAsync(seconds);

        _player.SetVolume(0.5);

        Assert.Equal(0.5f, Listen(RampFrames)[^1].Gain, 1e-3f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task The_equaliser_changes_within_5_ms(int seconds)
    {
        var equaliser = new FileEqualiser();
        await PlayWithFullBufferAsync(seconds, equaliser);

        equaliser.Curve = new EqualiserCurve(-6, new double[10]);
        _player.UpdateEqualiser();

        Assert.Equal(Math.Pow(10, -6 / 20.0), Listen(RampFrames)[^1].Gain, 1e-3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task A_pause_fades_out_at_once_and_play_goes_on_at_the_next_frame(int seconds)
    {
        await PlayWithFullBufferAsync(seconds);

        Do(player => player.Pause(), PlayerState.Paused);
        AssertFallsAsTheCurve(ListenToSilence());
        Assert.Equal(4800 + (Rate / 2), _heard.Count);
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(0.6), "it is paused there");

        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.Gain > 0, "it plays", step: 1);
        Assert.Equal(4800 + (Rate / 2), _last.Frame);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task A_seek_is_heard_after_a_cut_of_5_ms(int seconds)
    {
        await PlayWithFullBufferAsync(seconds);

        _player.Seek(TimeSpan.FromSeconds(20));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(20), "it is there");

        Assert.Equal(RampFrames, ListenToSilence().Length);
        ListenUntil(() => _last.Gain > 0, "it plays there", step: 1);
        Assert.Equal((0, FrameAt(TimeSpan.FromSeconds(20))), (_last.File, _last.Frame));
        WaitUntil(() => _output.LeftIn(0) >= Math.Min(seconds, 9) * Rate, "it reads ahead again");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task Another_file_starts_after_half_a_second_of_fade(int seconds)
    {
        await PlayWithFullBufferAsync(seconds);

        await _player.OpenAsync(_files.Paths[1]);

        Assert.Equal(Rate / 2, ListenToSilence().Length);
        ListenUntil(() => _last.Gain > 0, "it plays", step: 1);
        Assert.Equal((1, 0), (_last.File, _last.Frame));
    }

    [Fact]
    public async Task Another_length_applies_to_what_plays_without_opening_the_device_again()
    {
        await PlayWithFullBufferAsync(1);
        _player.SetBufferLength(TimeSpan.FromSeconds(30));
        WaitUntilFull(30);
        _player.SetBufferLength(TimeSpan.FromSeconds(1));

        Listen(29 * Rate); // which checks that no frame is missing
        ListenUntil(() => _player.Current.HasEnded, "it has ended");

        Assert.Equal(30 * Rate, _heard.Count);
        Assert.Equal(0, _breaking.Moves);
    }
}
