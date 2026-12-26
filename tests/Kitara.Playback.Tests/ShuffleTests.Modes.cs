using Kitara.Fields;
using Kitara.Library;
using Microsoft.Data.Sqlite;

namespace Kitara.Playback.Tests;

/// <summary>What shuffle prefers: higher rated or recently added Tracks, or the same or a different artist.</summary>
public sealed partial class ShuffleTests
{
    /// <summary>Runs <paramref name="sql"/> on the Library's database, for what Kitara cannot edit yet and for big Libraries.</summary>
    private void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_folder, "library", SqliteLibrary.DatabaseFileName)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.True(command.ExecuteNonQuery() > 0);
    }

    /// <summary>
    /// Fills the Library with <paramref name="count"/> Tracks that all play the same file, and gives
    /// them in order. <paramref name="assignments"/> are SQL that sets their columns from "n", 0 and up.
    /// </summary>
    private async Task<TrackId[]> FillAsync(int count, string assignments)
    {
        await AddAsync("A1");
        var fields = string.Join(", ", new[] { FieldCode.FilePath, FieldCode.Title, FieldCode.Artist }.Select(field => $"f{(int)field}"));
        Execute(
            $"WITH RECURSIVE number(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM number WHERE n < {count - 1}) " +
            $"INSERT INTO track (path_key, cue_track, section, status, {fields}) " +
            $"SELECT path_key || n, cue_track, section, status, {fields} FROM track, number");
        Execute($"UPDATE track SET {assignments.Replace("[n]", $"(id - {_tracks["A1"].Value})", StringComparison.Ordinal)}");
        return [.. Enumerable.Range(0, count).Select(n => new TrackId(_tracks["A1"].Value + n))];
    }

    /// <summary>The place each Track of the shuffled list has in <paramref name="tracks"/>, for one seed.</summary>
    private async Task<int[]> ShuffledPlacesAsync(TrackId[] tracks, ShuffleSettings settings, int seed)
    {
        StartOver(seed);
        _nowPlaying.SetShuffleSettings(settings);
        await _nowPlaying.PlayShuffledAsync(tracks);
        var places = _nowPlaying.Current.Entries.Select(entry => (int)(entry.Track!.Value.Value - tracks[0].Value)).ToArray();
        Assert.Equal(tracks.Length, places.Distinct().Count());
        return places;
    }

    /// <summary>The mean rank of the first 100 picks from 1500 Tracks, best first in the list, over 50 seeds.</summary>
    private async Task<double> MeanRankOfFirstPicksAsync(TrackId[] tracks, ShuffleSettings settings)
    {
        var means = new List<double>();
        for (var seed = 0; seed < 50; seed++) means.Add((await ShuffledPlacesAsync(tracks, settings, seed)).Take(100).Average());
        return means.Average();
    }

    [Fact]
    public async Task Higher_rated_tracks_tend_to_come_first_and_loved_ones_count_as_the_best()
    {
        // The first tenth is loved but unrated; the ratings fall from 100 to 10 after it, then none.
        var tracks = await FillAsync(1500,
            $"f{(int)FieldCode.RatingLoveBan} = CASE WHEN [n] < 150 THEN 'L' WHEN [n] >= 1350 THEN 'B' END, " +
            $"f{(int)FieldCode.Rating} = CASE WHEN [n] >= 150 AND [n] < 1350 THEN 100 - 10 * (([n] - 150) / 120) END");

        var mean = await MeanRankOfFirstPicksAsync(tracks, new ShuffleSettings(Mode: ShuffleMode.HigherRated));

        Assert.InRange(mean, 300, 499); // in the top third, but no strict order
        var loved = (await ShuffledPlacesAsync(tracks, new ShuffleSettings(Mode: ShuffleMode.HigherRated), seed: 1)).Take(100).Count(place => place < 150);
        Assert.True(loved > 20, $"{loved} loved"); // 10 at random
    }

    [Fact]
    public async Task Recently_added_tracks_tend_to_come_first()
    {
        var tracks = await FillAsync(1500, $"f{(int)FieldCode.FileDateAdded} = date('2026-06-01', '-' || [n] || ' days')");

        Assert.InRange(await MeanRankOfFirstPicksAsync(tracks, new ShuffleSettings(Mode: ShuffleMode.RecentlyAdded)), 300, 499);
    }

    [Fact]
    public async Task With_nothing_to_tell_tracks_apart_a_preference_does_not_favour_the_top_of_the_list()
    {
        var tracks = await FillAsync(1500, "section = section");

        Assert.InRange(await MeanRankOfFirstPicksAsync(tracks, new ShuffleSettings(Mode: ShuffleMode.HigherRated)), 700, 800);
    }

    [Theory]
    [InlineData(ShuffleMode.HigherRated)]
    [InlineData(ShuffleMode.RecentlyAdded)]
    public async Task By_album_the_albums_own_rating_or_date_added_counts_and_albums_stay_whole(ShuffleMode mode)
    {
        // 150 albums of 10. The Tracks' own ratings say the opposite; an album is as new as its newest Track.
        var tracks = await FillAsync(1500,
            $"f{(int)FieldCode.Album} = 'Album ' || ([n] / 10), f{(int)FieldCode.TrackNo} = [n] % 10 + 1, " +
            $"f{(int)FieldCode.RatingAlbum} = 100 - 10 * ([n] / 150), f{(int)FieldCode.Rating} = 10 * ([n] / 150), " +
            $"f{(int)FieldCode.FileDateAdded} = CASE WHEN [n] % 10 = 4 THEN date('2026-06-01', '-' || ([n] / 10) || ' days') ELSE '2001-01-01' END");
        var settings = new ShuffleSettings(ShuffleBy.Album, Mode: mode);

        Assert.InRange(await MeanRankOfFirstPicksAsync(tracks, settings), 300, 499);

        var places = await ShuffledPlacesAsync(tracks, settings, seed: 1);
        Assert.All(places.Chunk(10), album => Assert.Equal(Enumerable.Range(album[0], 10), album));
        Assert.All(places.Chunk(10), album => Assert.Equal(0, album[0] % 10));
    }

    [Fact]
    public async Task A_preference_keeps_sequences_whole_and_the_rest_of_the_playing_one_first()
    {
        await AddAsync(Albums);
        KeepInSequence("A1", "A2", "A3", "B1", "B2", "B3");
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(Mode: ShuffleMode.HigherRated));
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 1); // A2
        await ShuffleAsync();

        var played = await PlayOnAsync();

        Assert.Equal("A3", played[0]);
        Assert.Equal(Albums.Except(["A2"]), played.Order());
        Assert.Contains("B1 B2 B3", string.Join(" ", played));
    }

    /// <summary>30 artists with 50 Tracks each, in turn: the artist of a Track is its place % 30.</summary>
    private Task<TrackId[]> FillArtistsAsync() => FillAsync(1500, $"f{(int)FieldCode.Artist} = 'Artist ' || ([n] % 30)");

    /// <summary>How often a Track in the list is by the same artist as the one before it, from 0 to 1.</summary>
    private static double SameArtistRate(int[] places) =>
        places.Zip(places.Skip(1)).Count(pair => pair.First % 30 == pair.Second % 30) / (places.Length - 1.0);

    [Fact]
    public async Task At_the_same_artist_end_every_track_of_an_artist_plays_before_another_artist()
    {
        var tracks = await FillArtistsAsync();
        // Selecting by album has no part in it.
        var settings = new ShuffleSettings(ShuffleBy.Album, Mode: ShuffleMode.Artist, SameArtistBias: 1);

        var first = await ShuffledPlacesAsync(tracks, settings, seed: 1);
        var second = await ShuffledPlacesAsync(tracks, settings, seed: 2);

        Assert.All(first.Chunk(50), artist => Assert.Single(artist.Select(place => place % 30).Distinct()));
        Assert.NotEqual(first.Chunk(50).Select(artist => artist[0] % 30), second.Chunk(50).Select(artist => artist[0] % 30));
        Assert.NotEqual(first[..50].Order(), first[..50]);

        // While something plays, its artist goes on.
        await _nowPlaying.PlayNowAsync(tracks, 7);
        await ShuffleAsync();
        for (var i = 0; i < 5; i++)
        {
            _nowPlaying.Next();
            await SettleAsync();
            Assert.Equal(7, (_nowPlaying.Current.Playing!.Entry.Track!.Value.Value - tracks[0].Value) % 30);
        }
    }

    [Fact]
    public async Task The_nearer_the_slider_is_to_different_artist_the_more_often_the_artist_is_drawn_anew()
    {
        var tracks = await FillArtistsAsync();
        async Task<double> RateAsync(double bias) =>
            SameArtistRate(await ShuffledPlacesAsync(tracks, new ShuffleSettings(Mode: ShuffleMode.Artist, SameArtistBias: bias), seed: 3));

        // Drawn anew for each pick, the same artist comes up again about once in 30.
        Assert.InRange(await RateAsync(-1), 0.01, 0.07);
        Assert.InRange(await RateAsync(0), 0.45, 0.6);
        Assert.InRange(await RateAsync(0.5), 0.7, 0.85);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task By_artist_a_new_round_does_not_begin_with_what_just_played(double bias)
    {
        await AddAsync(Ten); // all by one artist
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(Mode: ShuffleMode.Artist, SameArtistBias: bias));
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        await PlayOnAsync(9);

        var ends = new HashSet<string>();
        for (var round = 0; round < 10; round++)
        {
            var last = Playing;
            var played = await PlayOnAsync(10);
            Assert.NotEqual(last, played[0]);
            Assert.Equal(Ten, played.Order());
            ends.Add(played[^1]);
        }

        Assert.True(ends.Count > 1);
    }

    [Fact]
    public async Task The_upcoming_entries_follow_the_mode_as_it_changes_and_are_what_plays()
    {
        var tracks = await FillArtistsAsync();
        await _nowPlaying.PlayNowAsync(tracks, 7);
        await ShuffleAsync();
        var before = _nowPlaying.Current.Upcoming;

        foreach (var settings in new[]
        {
            new ShuffleSettings(Mode: ShuffleMode.HigherRated),
            new ShuffleSettings(Mode: ShuffleMode.RecentlyAdded),
            new ShuffleSettings(Mode: ShuffleMode.Artist, SameArtistBias: 1),
        })
        {
            _nowPlaying.SetShuffleSettings(settings);
            await SettleAsync();
            var upcoming = _nowPlaying.Current.Upcoming;
            Assert.NotEqual(before, upcoming);
            Assert.Equal(NowPlaying.UpcomingLimit, upcoming.Count);
            before = upcoming;
            for (var i = 0; i < 3; i++)
            {
                _nowPlaying.Next();
                await SettleAsync();
                Assert.Equal(upcoming[i], _nowPlaying.Current.Playing!.Entry);
            }
        }

        // The artist that plays goes on with its other Tracks.
        var artist = ArtistOf(_nowPlaying.Current.Playing!.Entry);
        Assert.All(_nowPlaying.Current.Upcoming.Take(30), entry => Assert.Equal(artist, ArtistOf(entry)));

        long ArtistOf(Entry entry) => (entry.Track!.Value.Value - tracks[0].Value) % 30;
    }
}
