namespace Kitara.Audio.Tests;

/// <summary>An output that is open exclusively and gets every file at one rate, or those above it.</summary>
public sealed partial class ExclusiveTests
{
    private const int High = 96000, Highest = 192000;

    private const double Tone = 997, ToneLevel = 0.4; // Hz, and of full scale

    private static double ToneAt(double seconds) => ToneLevel * Math.Sin(2 * Math.PI * Tone * seconds);

    /// <summary>A piece of one long tone, in 24 bits.</summary>
    private string TonePiece(string name, int rate, int from, int frames)
    {
        const int full = 1 << 23;
        return TestMedia.WritePcm(_folder, name, rate, 24, [.. Enumerable.Range(0, frames * 2).Select(i => (int)Math.Round(full * ToneAt((from + (i / 2)) / (double)rate)))]);
    }

    /// <summary>What was heard between two frames is the tone without a flaw, of which the first one is at the given time.</summary>
    private void AssertTone(int from, int to, double startsAt, int rate)
    {
        Assert.True(to * 2 <= _heard.Count);
        var worst = Enumerable.Range(from, to - from).Max(i => Math.Abs((_heard[i * 2] / (double)(1L << 31)) - ToneAt(startsAt + ((i - from) / (double)rate))));
        Assert.True(worst < 1e-4, $"it is off by {worst:g3}"); // -80 dB; a click at a cut is above that by far
    }

    /// <summary>How far the tone that was heard is ahead of that which is at the given time in the first frame, in seconds; less than half a wave.</summary>
    private double LeadOfTone(int from, int to, double startsAt, int rate)
    {
        var (inPhase, ahead) = (0.0, 0.0);
        for (var i = from; i < to; i++)
        {
            var angle = 2 * Math.PI * Tone * (startsAt + ((i - from) / (double)rate));
            inPhase += _heard[i * 2] * Math.Sin(angle);
            ahead += _heard[i * 2] * Math.Cos(angle);
        }

        return Math.Atan2(ahead, inPhase) / (2 * Math.PI * Tone);
    }

    [Theory]
    [InlineData(High, false, Cd, High)]
    [InlineData(High, false, Highest, High)]
    [InlineData(48000, false, High, 48000)]
    [InlineData(High, true, Cd, Cd)]
    [InlineData(High, true, High, High)]
    [InlineData(High, true, Highest, High)]
    public void A_file_is_sent_at_the_fixed_rate_or_only_from_a_higher_one(int fixedRate, bool onlyFromHigher, int fileRate, int expected)
    {
        _engine.FixedRate = new FixedRate(fixedRate, onlyFromHigher);

        Start(File("1.wav", fileRate, frames: fileRate / 2).Path);

        Assert.Equal(new AudioFormat(expected, 2, IsExclusive: true), _capture.Format);
        TakeToEnd();
        Assert.InRange(_heard.Count / 2, (expected / 2) - 2, (expected / 2) + 2);
        Assert.InRange(_engine.Position.TotalSeconds, 0.4999, 0.5001);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_at_the_fixed_rate_arrives_unchanged(bool onlyFromHigher)
    {
        var (path, samples) = File("noise.wav", High, bits: 24, frames: High);
        _engine.FixedRate = new FixedRate(High, onlyFromHigher);

        Start(path);
        TakeToEnd();

        Assert.Equal(samples.Length, _heard.Count);
        AssertHeard(0, samples);
    }

    [Theory]
    [InlineData(Cd, High)]
    [InlineData(Cd, 48000)]
    [InlineData(48000, Cd)]
    public async Task Two_files_cut_from_one_tone_join_without_a_flaw_at_the_fixed_rate(int fileRate, int fixedRate)
    {
        _capture.Devices = [_dac with { ExclusiveRates = null }];
        _engine.FixedRate = new FixedRate(fixedRate);
        Start(TonePiece("1.wav", fileRate, 0, fileRate));
        await PrepareNextAsync(TonePiece("2.wav", fileRate, fileRate, fileRate));

        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Equal(2 * fixedRate, _heard.Count / 2);
        var edge = fixedRate / 50; // the tone begins and breaks off there
        AssertTone(edge, (2 * fixedRate) - edge, edge / (double)fixedRate, fixedRate);
    }

    [Theory]
    [InlineData(Cd, 48000)]
    [InlineData(48000, High)]
    [InlineData(Highest, Cd)]
    public async Task Files_of_several_rates_join_at_the_fixed_one(int first, int second)
    {
        _engine.FixedRate = new FixedRate(High);
        Start(File("1.wav", first, frames: first / 2).Path);
        await PrepareNextAsync(File("2.wav", second, frames: second / 2, seed: 2).Path);

        Assert.True(_engine.CanJoinPrepared);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Single(_openedAt);
        Assert.InRange(_heard.Count / 2, High - 4, High + 4);
    }

    [Fact]
    public void A_seek_goes_to_the_same_place_at_the_fixed_rate()
    {
        _engine.FixedRate = new FixedRate(High);
        Start(TonePiece("1.wav", Cd, 0, 2 * Cd));
        Take(4800);

        _engine.Seek(TimeSpan.FromSeconds(1.25));
        Assert.Equal(TimeSpan.FromSeconds(1.25), _engine.Position);
        var from = _heard.Count / 2;
        Take(High / 2);

        AssertTone(from, from + (High / 2), 1.25, High);
        Assert.Equal(1.75, _engine.Position.TotalSeconds, precision: 4);
    }

    [Fact]
    public async Task A_fixed_rate_that_the_device_refuses_gives_way_to_its_own_for_every_file()
    {
        _engine.FixedRate = new FixedRate(Highest);
        Start(File("1.wav", Cd, frames: Cd / 2).Path);
        Assert.Equal((new AudioFormat(48000, 2, IsExclusive: true), null), (_capture.Format, _engine.ExclusiveDenial));
        await PrepareNextAsync(File("2.wav", High, frames: High / 2, seed: 2).Path);

        Assert.True(_engine.CanJoinPrepared);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Single(_openedAt);
        Assert.False(_engine.NeedsOtherRate);
        Assert.InRange(_heard.Count / 2, 48000 - 4, 48000 + 4);
    }

    [Fact]
    public void A_fixed_rate_that_was_refused_is_not_asked_for_again()
    {
        var asked = new RatesOutput(_capture);
        using var engine = new AudioEngine(asked, Microsoft.Extensions.Logging.Abstractions.NullLogger<AudioEngine>.Instance) { OutputDevice = _dac.Device, OutputIsExclusive = true, FixedRate = new FixedRate(Highest) };

        foreach (var rate in new[] { Cd, High }) Assert.Equal(AudioError.None, engine.Open(File("1.wav", rate).Path).Error);

        Assert.Equal([Highest, 48000], asked.Rates);
    }

    private sealed class RatesOutput(IAudioOutput inner) : ForwardingOutput(inner)
    {
        public List<int> Rates { get; } = [];

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
        {
            Rates.Add(format.SampleRate);
            return base.Open(format, device);
        }
    }

    [Theory]
    [InlineData(null, High)]
    [InlineData(High, null)]
    [InlineData(High, 48000)]
    public void The_sound_goes_on_at_the_same_position_when_the_fixed_rate_changes(int? before, int? after)
    {
        FixedRate? Fixed(int? rate) => rate is { } value ? new FixedRate(value) : null;
        _engine.FixedRate = Fixed(before);
        Start(TonePiece("1.wav", Cd, 0, 2 * Cd));
        Take((before ?? Cd) / 2);

        _engine.FixedRate = Fixed(after);
        Assert.True(_engine.NeedsOtherRate);
        Assert.Equal(AudioError.None, Reopen());

        var rate = after ?? Cd;
        Assert.Equal((new AudioFormat(rate, 2, IsExclusive: true), false), (_capture.Format, _engine.NeedsOtherRate));
        var place = _engine.Position.TotalSeconds;
        Assert.InRange(place, 0.5, 0.52);
        _heard.Clear();
        Take(rate / 2);
        var ramp = rate / 100; // the sound comes back over 5 ms
        var lead = LeadOfTone(ramp, rate / 2, place + (ramp / (double)rate), rate);
        Assert.InRange(lead, -1.0 / Cd, 1.0 / Cd); // it goes on at a frame of the file, and the position can be between two
        AssertTone(ramp, rate / 2, place + (ramp / (double)rate) + lead, rate);
    }

    [Theory]
    [InlineData(Cd, High, true)]
    [InlineData(Cd, Cd, false)]
    [InlineData(High, High, true)]
    public void A_fixed_rate_that_what_plays_has_already_needs_no_change_of_the_device(int fileRate, int fixedRate, bool onlyFromHigher)
    {
        Start(File("1.wav", fileRate).Path);

        _engine.FixedRate = new FixedRate(fixedRate, onlyFromHigher);

        Assert.False(_engine.NeedsOtherRate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // it is in its deck by then
    public async Task A_prepared_file_that_no_longer_has_the_same_rate_waits_and_arrives_unchanged(bool changesTwice)
    {
        var second = File("2.wav", Cd, seed: 2);
        _engine.FixedRate = new FixedRate(High);
        Start(File("1.wav", High).Path);
        await PrepareNextAsync(second.Path);
        _engine.JoinPrepared();

        _engine.FixedRate = null;
        if (changesTwice)
        {
            _engine.FixedRate = new FixedRate(High);
            Assert.True(_engine.CanJoinPrepared);
            _engine.JoinPrepared();
            _engine.FixedRate = new FixedRate(High, OnlyFromHigher: true);
        }

        Assert.Equal((false, false), (_engine.NeedsOtherRate, _engine.CanJoinPrepared));
        TakeToEnd();
        Assert.Equal(12000, _heard.Count / 2); // of the first alone
        Assert.Equal(AudioError.None, _engine.SwitchToPrepared());
        var start = _heard.Count / 2;
        _engine.Play();
        TakeToEnd(2);
        AssertHeard(start, second.Samples);
    }

    [Fact]
    public async Task A_prepared_file_that_has_the_same_rate_from_now_on_joins()
    {
        var first = File("1.wav", High);
        Start(first.Path);
        await PrepareNextAsync(File("2.wav", Cd, frames: Cd / 2, seed: 2).Path);
        Assert.False(_engine.CanJoinPrepared);

        _engine.FixedRate = new FixedRate(High);

        Assert.Equal((false, true), (_engine.NeedsOtherRate, _engine.CanJoinPrepared));
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();
        AssertHeard(0, first.Samples);
        Assert.InRange((_heard.Count / 2) - 12000, (High / 2) - 2, (High / 2) + 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void In_shared_mode_the_fixed_rate_has_no_effect(bool isDenied)
    {
        if (isDenied) _capture.Devices = [Denies(ExclusiveDenial.InUse)];
        else _engine.OutputIsExclusive = false;
        _engine.FixedRate = new FixedRate(High);
        Start(File("1.wav", Cd).Path);
        Assert.Equal(new AudioFormat(48000, 2), _capture.Format);

        _engine.FixedRate = new FixedRate(Cd);

        Assert.False(_engine.NeedsOtherRate);
        Assert.Equal(isDenied ? ExclusiveDenial.InUse : null, _engine.ExclusiveDenial);
    }
}
