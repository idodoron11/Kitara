using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>Which <b>Tracks</b> overlap, over a scripted player: there every file plays for 100 s.</summary>
public sealed class CrossfadeRulesTests : LibraryTestBase
{
    private static readonly CrossfadeSettings Settings = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(0.5), ExceptAlbums: true);
    private static readonly Crossfade Overlap = new(Settings.Period, Settings.FadeIn);

    private readonly ScriptedPlayer _player = new();
    private readonly NowPlaying _nowPlaying;

    public CrossfadeRulesTests()
    {
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(1));
        _nowPlaying.SetCrossfade(Settings);
    }

    public override void Dispose()
    {
        _nowPlaying.Dispose();
        base.Dispose();
    }

    /// <summary>Plays the first of two Tracks, known to be 100 s long, with the other after it.</summary>
    private async Task PlayAsync(TestTags first, TestTags second)
    {
        TaggedMedia.Mp3(_music, "1.mp3", first with { Title = "1" });
        TaggedMedia.Mp3(_music, "2.mp3", second with { Title = "2" });
        await ScanAsync();
        SetField(FieldCode.FileDuration, TimeSpan.FromSeconds(100).Ticks, "1", "2");
        await _nowPlaying.PlayNowAsync([_tracks["1"], _tracks["2"]], 0);
    }

    private Task PlayAsync() => PlayAsync(new TestTags(), new TestTags());

    private void PlayAt(double seconds)
    {
        _nowPlaying.Seek(TimeSpan.FromSeconds(seconds));
        _nowPlaying.Settle(_player);
    }

    private (string? Next, Crossfade? Overlaps) Prepared() => (Path.GetFileNameWithoutExtension(_player.Next), _player.NextOverlaps);

    [Fact]
    public async Task The_next_track_is_prepared_3_5_s_before_the_overlap()
    {
        await PlayAsync();

        PlayAt(91.4);
        Assert.Null(_player.Next);
        PlayAt(91.5);
        Assert.Equal(("2", Overlap), Prepared());
    }

    [Fact]
    public async Task A_track_that_joins_without_a_gap_is_prepared_as_late_as_without_crossfade()
    {
        await PlayAsync();
        SetField(FieldCode.DisableCrossfade, 1, "2");

        PlayAt(96.4);
        Assert.Null(_player.Next);
        PlayAt(96.5);
        Assert.Equal(("2", null), Prepared());
    }

    public static TheoryData<TestTags, TestTags, bool> Albums => new()
    {
        // The next track of the same album
        { new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 3), new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 4), false },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 4), false }, // without a disc it is the first
        { new(Album: "X", AlbumArtist: "A", Artist: "A", TrackNo: 3), new(Album: "x", AlbumArtist: "a", Artist: "A with B", TrackNo: 4), false },
        { new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 9), new(Album: "X", AlbumArtist: "A", DiscNo: 2, TrackNo: 1), false },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 9), new(Album: "X", AlbumArtist: "A", DiscNo: 2, TrackNo: 1), false },
        { new(Album: "X", AlbumArtist: "A", DiscNo: 1), new(Album: "X", AlbumArtist: "A", DiscNo: 2, TrackNo: 1), false },
        // Another of it
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A", TrackNo: 5), true },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A", TrackNo: 2), true },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A", TrackNo: 3), true },
        { new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 3), new(Album: "X", AlbumArtist: "A", DiscNo: 2, TrackNo: 4), true },
        { new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 9), new(Album: "X", AlbumArtist: "A", DiscNo: 3, TrackNo: 1), true },
        { new(Album: "X", AlbumArtist: "A", DiscNo: 2, TrackNo: 9), new(Album: "X", AlbumArtist: "A", DiscNo: 1, TrackNo: 1), true },
        // Numbers that are missing say nothing
        { new(Album: "X", AlbumArtist: "A"), new(Album: "X", AlbumArtist: "A"), true },
        { new(Album: "X", AlbumArtist: "A"), new(Album: "X", AlbumArtist: "A", TrackNo: 1), true },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A"), true },
        // Not the same album
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "Y", AlbumArtist: "A", TrackNo: 4), true },
        { new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "B", TrackNo: 4), true },
        { new(Artist: "A", TrackNo: 3), new(Artist: "A", TrackNo: 4), true },
    };

    [Theory]
    [MemberData(nameof(Albums))]
    public async Task Consecutive_tracks_of_an_album_do_not_overlap(TestTags first, TestTags second, bool overlaps)
    {
        await PlayAsync(first, second);

        PlayAt(97);

        Assert.Equal(("2", overlaps ? Overlap : null), Prepared());
    }

    [Fact]
    public async Task They_do_when_albums_are_no_exception()
    {
        await PlayAsync(new(Album: "X", AlbumArtist: "A", TrackNo: 3), new(Album: "X", AlbumArtist: "A", TrackNo: 4));

        _nowPlaying.SetCrossfade(Settings with { ExceptAlbums = false });
        PlayAt(97);

        Assert.Equal(("2", Overlap), Prepared());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public async Task A_track_marked_not_to_crossfade_does_not_at_either_end(string marked)
    {
        await PlayAsync();
        SetField(FieldCode.DisableCrossfade, 1, marked);

        PlayAt(97);

        Assert.Equal(("2", null), Prepared());
    }

    [Theory]
    [InlineData(RepeatMode.One, "1", "1")]
    [InlineData(RepeatMode.All, "2", "1")]
    public async Task Repeating_a_track_or_the_list_overlaps_too(RepeatMode repeat, string from, string expected)
    {
        await PlayAsync(new(Album: "X", TrackNo: 1), new(Album: "X", TrackNo: 2));
        _nowPlaying.SetRepeat(repeat);
        if (from == "2") _nowPlaying.Next();

        PlayAt(97);

        Assert.Equal((expected, Overlap), Prepared());
    }

    [Theory]
    [InlineData(30, 100, true)]
    [InlineData(30, 33.5, true)]
    [InlineData(30, 33.4, false)]
    [InlineData(30, 0, true)] // not known
    public async Task A_next_track_too_short_for_the_period_and_the_lead_does_not_overlap(double period, double length, bool overlaps)
    {
        await PlayAsync();
        SetField(FieldCode.FileDuration, TimeSpan.FromSeconds(length).Ticks, "2");
        var settings = Settings with { Period = TimeSpan.FromSeconds(period) };

        _nowPlaying.SetCrossfade(settings);
        PlayAt(97);

        Assert.Equal(("2", overlaps ? new Crossfade(settings.Period, settings.FadeIn) : null), Prepared());
    }

    [Theory]
    [InlineData(96.5, true)]
    [InlineData(96.6, false)]
    public async Task A_playing_track_too_short_for_the_period_and_the_lead_does_not_overlap(double period, bool overlaps)
    {
        await PlayAsync();
        SetField(FieldCode.FileDuration, TimeSpan.FromSeconds(1000).Ticks, "2");
        var settings = Settings with { Period = TimeSpan.FromSeconds(period) };

        _nowPlaying.SetCrossfade(settings);
        PlayAt(97);

        Assert.Equal(("2", overlaps ? new Crossfade(settings.Period, settings.FadeIn) : null), Prepared());
    }

    [Fact]
    public async Task With_a_stop_after_current_nothing_is_prepared()
    {
        await PlayAsync();
        PlayAt(97);

        _nowPlaying.ToggleStopAfterCurrent();
        _nowPlaying.Settle(_player);

        Assert.Null(_player.Next);
    }

    [Fact]
    public async Task What_a_scan_finds_out_about_the_next_track_counts_at_once()
    {
        await PlayAsync();
        PlayAt(97);
        Assert.Equal(("2", Overlap), Prepared());

        SetField(FieldCode.DisableCrossfade, 1, "2");
        TaggedMedia.Mp3(_music, "3.mp3", new TestTags(Title: "3"));
        await ScanAsync();

        WaitUntilPrepared(null); // and no command that would put right what the scan left as it was
    }

    [Fact]
    public async Task A_change_of_the_settings_reaches_the_player_at_once()
    {
        await PlayAsync();
        PlayAt(97);
        Assert.Equal(("2", Overlap), Prepared());

        _nowPlaying.SetCrossfade(Settings with { Period = TimeSpan.FromSeconds(8) });
        WaitUntilPrepared(Overlap with { Period = TimeSpan.FromSeconds(8) });

        _nowPlaying.SetCrossfade(null);
        WaitUntilPrepared(null);
    }

    /// <summary>Waits until the second Track may start, in this way, without another command: each of those has the player told anew.</summary>
    private void WaitUntilPrepared(Crossfade? overlap) =>
        Assert.True(SpinWait.SpinUntil(() => Prepared() == ("2", overlap) && !_player.IsNextHeld, TimeSpan.FromSeconds(10)), $"{Prepared()} is prepared");

    [Fact]
    public void A_period_of_nothing_is_no_crossfade()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _nowPlaying.SetCrossfade(Settings with { Period = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => _nowPlaying.SetCrossfade(Settings with { FadeIn = TimeSpan.FromSeconds(-1) }));
    }
}
