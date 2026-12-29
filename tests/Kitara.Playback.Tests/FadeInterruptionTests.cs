namespace Kitara.Playback.Tests;

/// <summary>Commands during the fades of others: the player ends as asked last, and nothing clicks on the way.</summary>
public abstract class FadeInterruptionTestBase(FadeTestBase.Files files) : FadeTestBase(files)
{
    public enum Asked
    {
        Pause,
        Play,
        Stop,
        Open,
        Seek,
        Device,
    }

    /// <summary>Where the commands lead, whatever is still heard.</summary>
    private protected (PlayerState State, int File) _expected;

    /// <summary>Set by a command that goes to another place: the frame to be heard from there on, after how many others.</summary>
    private protected (int Frame, int After)? _start;

    private bool _isMoved; // to the device that is not the default one

    private bool HasReachedStart()
    {
        if (_start is not { } start) return true;
        if (!_heard.Skip(start.After).Any(heard => heard.File == _expected.File && heard.Frame == start.Frame)) return false;
        _start = null;
        return true;
    }

    private protected async Task AskAsync(Asked command, int file, TimeSpan position)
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
                _player.Seek(position);
                WaitUntil(() => _player.Current.Position == position, "it is at the position");
                break;
            case Asked.Device:
                MoveTo(_isMoved ? null : _headphones);
                _isMoved = !_isMoved;
                break;
        }

        WaitUntil(() => _player.Current.State == _expected.State && _player.Current.Path == _files.Paths[_expected.File], $"{command} has run");
    }

    /// <summary>Lets every fade end and checks that the player is, and sounds, as it was asked last.</summary>
    private protected void AssertSettles()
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

        _expected.State = PlayerState.Playing; // each case has played on
        Assert.Equal(_files.Paths[file], _player.Current.Path);
        Assert.Null(_player.Current.LastError);
    }

    public static TheoryData<Asked, Asked, int> InterruptionsAfter(int[] frames)
    {
        var data = new TheoryData<Asked, Asked, int>();
        foreach (var first in new[] { Asked.Pause, Asked.Stop, Asked.Open, Asked.Play, Asked.Seek })
            foreach (var second in Enum.GetValues<Asked>())
                foreach (var after in frames)
                    data.Add(first, second, after);
        return data;
    }

    /// <summary>One command, and another once so many frames have played.</summary>
    private protected async Task InterruptAsync(bool smooth, Asked first, Asked second, int after)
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

        await AskAsync(first, 1, TimeSpan.FromSeconds(3));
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
}

/// <summary>Every fade interrupted by every command, with smooth fades.</summary>
public sealed class SmoothFadeInterruptionTests(FadeTestBase.Files files) : FadeInterruptionTestBase(files)
{
    [Theory]
    [MemberData(nameof(InterruptionsAfter), new[] { 0, 1, 480, 4800, 23_999 })]
    public Task A_command_during_a_fade_leads_to_the_state_asked_for_last_without_a_click(Asked first, Asked second, int after) =>
        InterruptAsync(true, first, second, after);
}

/// <summary>Every fade interrupted by every command, with the short fades.</summary>
public sealed class ShortFadeInterruptionTests(FadeTestBase.Files files) : FadeInterruptionTestBase(files)
{
    [Theory]
    [MemberData(nameof(InterruptionsAfter), new[] { 0, 100, 1000 })]
    public Task A_command_during_a_fade_leads_to_the_state_asked_for_last_without_a_click(Asked first, Asked second, int after) =>
        InterruptAsync(false, first, second, after);
}

/// <summary>Many commands in a row.</summary>
public sealed class ManyCommandsDuringFadesTests(FadeTestBase.Files files) : FadeInterruptionTestBase(files)
{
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
            await AskAsync((Asked)random.Next(6), (_expected.File + 1 + random.Next(2)) % 3, TimeSpan.FromSeconds(random.Next(1, 10)));
            Listen(random.Next(4) switch { 0 => 0, 1 => random.Next(500), 2 => random.Next(5000), _ => random.Next(30_000) });
            if (random.Next(6) == 0) AssertSettles();
        }

        AssertSettles();
    }
}
