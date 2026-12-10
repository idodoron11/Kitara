using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// <b>Derived fields</b>: computed from a stored <b>Track</b>'s own <b>Fields</b> when the track list
/// reads them, never stored (LT-06 composition rules).
/// </summary>
public sealed class DerivedFieldTests : IDisposable
{
    private readonly string _root = TestMedia.TempFolder();
    private readonly string _music;
    private readonly SqliteLibrary _library;

    public DerivedFieldTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
        _library = SqliteLibrary.Open(Path.Combine(_root, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ArtistAndTitle_joins_the_artists_and_the_title_with_a_dash()
    {
        Track("both.flac", ("ARTIST", "Abba"), ("TITLE", "Waterloo"));
        Track("two-artists.flac", ("ARTIST", "Zed"), ("ARTIST", "AC/DC"), ("TITLE", "Song"));
        Track("no-artist.flac", ("TITLE", "Alone"));
        Track("no-title.flac", ("ARTIST", "Nameless"));
        Track("nothing.flac");

        var values = await Read(FieldCode.ArtistAndTitle);

        Assert.Equal("Abba - Waterloo", values["both.flac"].Text);
        Assert.Equal("Zed; AC/DC - Song", values["two-artists.flac"].Text);
        Assert.Equal("Alone", values["no-artist.flac"].Text);
        Assert.Equal("Nameless", values["no-title.flac"].Text);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task TrackAndTitle_puts_the_two_digit_track_number_before_the_title()
    {
        Track("both.flac", ("TRACKNUMBER", "3"), ("TITLE", "Song"));
        Track("no-number.flac", ("TITLE", "Song"));
        Track("no-title.flac", ("TRACKNUMBER", "12"));
        Track("nothing.flac");

        var values = await Read(FieldCode.TrackAndTitle);

        Assert.Equal("03. Song", values["both.flac"].Text);
        Assert.Equal("Song", values["no-number.flac"].Text);
        Assert.Equal("12", values["no-title.flac"].Text);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task DiscAndTrackNo_formats_the_disc_as_0_and_the_track_as_00_and_shows_a_hash_without_them()
    {
        Track("both.flac", ("DISCNUMBER", "1"), ("TRACKNUMBER", "3"));
        Track("disc-ten.flac", ("DISCNUMBER", "10/12"), ("TRACKNUMBER", "112"));
        Track("track-only.flac", ("TRACKNUMBER", "7"));
        Track("disc-only.flac", ("DISCNUMBER", "2"));
        Track("nothing.flac");

        var values = await Read(FieldCode.DiscAndTrackNo);

        Assert.Equal("1-03", values["both.flac"].Text);
        Assert.Equal("10-112", values["disc-ten.flac"].Text);
        Assert.Equal("07", values["track-only.flac"].Text);
        Assert.Equal("#", values["disc-only.flac"].Text);
        Assert.Equal("#", values["nothing.flac"].Text);
    }

    [Fact]
    public async Task AlbumAndYear_puts_the_year_in_brackets_after_the_album()
    {
        Track("both.flac", ("ALBUM", "Abbey Road"), ("DATE", "1969-09-26"));
        Track("album-only.flac", ("ALBUM", "Abbey Road"));
        Track("year-only.flac", ("DATE", "1969"));
        Track("nothing.flac");

        var values = await Read(FieldCode.AlbumAndYear);

        Assert.Equal("Abbey Road [1969]", values["both.flac"].Text);
        Assert.Equal("Abbey Road", values["album-only.flac"].Text);
        Assert.Equal("[1969]", values["year-only.flac"].Text);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task DisplayTitle_is_the_title_or_work_and_roman_movement_when_show_movement_is_set()
    {
        (string, string)[] classical = [("TITLE", "Andante"), ("WORK", "Symphony No. 5"), ("MOVEMENT", "2"), ("MOVEMENTNAME", "Andante")];
        Track("shown.flac", [.. classical, ("SHOWMOVEMENT", "1")]);
        Track("fourteenth.flac", ("WORK", "Suite"), ("MOVEMENT", "14"), ("MOVEMENTNAME", "Finale"), ("SHOWMOVEMENT", "1"));
        Track("not-shown.flac", classical);
        Track("plain.flac", ("TITLE", "Song"));
        Track("nothing.flac");

        var values = await Read(FieldCode.DisplayTitle);

        Assert.Equal("Symphony No. 5: II. Andante", values["shown.flac"].Text);
        Assert.Equal("Suite: XIV. Finale", values["fourteenth.flac"].Text);
        Assert.Equal("Andante", values["not-shown.flac"].Text);
        Assert.Equal("Song", values["plain.flac"].Text);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task YearOnly_is_the_year_part_of_the_year_field()
    {
        Track("full-date.flac", ("DATE", "2010-04-02"));
        Track("year.flac", ("DATE", "1998"));
        Track("nothing.flac");

        var values = await Read(FieldCode.YearOnly);

        Assert.Equal(2010, values["full-date.flac"].Number);
        Assert.Equal(1998, values["year.flac"].Number);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task Decade_is_taken_from_the_year()
    {
        Track("sixties.flac", ("DATE", "1969-09-26"));
        Track("round.flac", ("DATE", "2000"));
        Track("nothing.flac");

        var values = await Read(FieldCode.Decade);

        Assert.Equal("1960s", values["sixties.flac"].Text);
        Assert.Equal("2000s", values["round.flac"].Text);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task The_artist_splits_hold_every_artist_with_the_artist_role()
    {
        Track("two.flac", ("ARTIST", "Zed"), ("ARTIST", "AC/DC"));
        Track("joined.flac", ("ARTIST", "artist1;artist2"));
        Track("nothing.flac");

        var tracks = await ReadAll(
            FieldCode.Artists,
            FieldCode.ArtistPeople,
            FieldCode.ArtistsWithArtistRole,
            FieldCode.ArtistsWithPerformerRole,
            FieldCode.ArtistsWithGuestRole,
            FieldCode.ArtistsWithRemixerRole);

        foreach (var field in new[] { FieldCode.Artists, FieldCode.ArtistPeople, FieldCode.ArtistsWithArtistRole })
        {
            Assert.Equal(["Zed", "AC/DC"], Texts(tracks["two.flac"][field]));
            Assert.Equal(["artist1", "artist2"], Texts(tracks["joined.flac"][field]));
            Assert.True(tracks["nothing.flac"][field].IsEmpty);
        }

        foreach (var field in new[] { FieldCode.ArtistsWithPerformerRole, FieldCode.ArtistsWithGuestRole, FieldCode.ArtistsWithRemixerRole })
        {
            Assert.All(tracks.Values, track => Assert.True(track[field].IsEmpty));
        }
    }

    [Fact]
    public async Task Composers_and_ComposerPeople_hold_every_composer()
    {
        Track("two.flac", ("COMPOSER", "Lennon; McCartney"));
        Track("one.flac", ("COMPOSER", "Bach"));
        Track("nothing.flac");

        var tracks = await ReadAll(FieldCode.Composers, FieldCode.ComposerPeople);

        foreach (var field in new[] { FieldCode.Composers, FieldCode.ComposerPeople })
        {
            Assert.Equal(["Lennon", "McCartney"], Texts(tracks["two.flac"][field]));
            Assert.Equal("Bach", tracks["one.flac"][field].Text);
            Assert.True(tracks["nothing.flac"][field].IsEmpty);
        }
    }

    [Fact]
    public async Task Genres_and_GenreSplits_hold_every_genre()
    {
        Track("split.flac", ("GENRE", "Rock; Pop"));
        Track("repeated.flac", ("GENRE", "Jazz"), ("GENRE", "Blues"));
        Track("nothing.flac");

        var tracks = await ReadAll(FieldCode.Genres, FieldCode.GenreSplits);

        foreach (var field in new[] { FieldCode.Genres, FieldCode.GenreSplits })
        {
            Assert.Equal(["Rock", "Pop"], Texts(tracks["split.flac"][field]));
            Assert.Equal(["Jazz", "Blues"], Texts(tracks["repeated.flac"][field]));
            Assert.True(tracks["nothing.flac"][field].IsEmpty);
        }
    }

    [Fact]
    public async Task HasLyrics_tells_whether_the_track_has_lyrics()
    {
        Track("lyrics.flac", ("LYRICS", "La la la"));
        Track("nothing.flac");

        var values = await Read(FieldCode.HasLyrics);

        Assert.True(values["lyrics.flac"].Boolean);
        Assert.False(values["nothing.flac"].Boolean);
    }

    [Fact]
    public async Task FileReplayGain_is_the_track_gain_else_the_album_gain()
    {
        Track("both.flac", ("REPLAYGAIN_TRACK_GAIN", "-7.50 dB"), ("REPLAYGAIN_ALBUM_GAIN", "-3.00 dB"));
        Track("album-only.flac", ("REPLAYGAIN_ALBUM_GAIN", "-3.00 dB"));
        Track("nothing.flac");

        var values = await Read(FieldCode.FileReplayGain);

        Assert.Equal(-7.5, values["both.flac"].Number);
        Assert.Equal(-3, values["album-only.flac"].Number);
        Assert.True(values["nothing.flac"].IsEmpty);
    }

    [Fact]
    public async Task Derived_fields_not_computed_yet_read_as_empty()
    {
        Track("song.flac", ("ARTIST", "Abba"), ("TITLE", "Waterloo"), ("ALBUM", "Waterloo"), ("GENRE", "Pop"));
        var notComputed = FieldRegistry.All.Where(f => f.StorageClass == StorageClass.Derived && !f.IsComputed).Select(f => f.Code).ToArray();

        var tracks = await ReadAll(notComputed);

        Assert.NotEmpty(notComputed);
        Assert.All(notComputed, field => Assert.True(tracks["song.flac"][field].IsEmpty, field.ToString()));
    }

    [Fact]
    public async Task Derived_fields_are_read_together_with_their_stored_inputs()
    {
        Track("song.flac", ("ARTIST", "Abba"), ("TITLE", "Waterloo"), ("DATE", "1974"));

        var tracks = await ReadAll(FieldCode.Artist, FieldCode.ArtistAndTitle, FieldCode.Year, FieldCode.Decade);

        Assert.Equal("Abba", tracks["song.flac"][FieldCode.Artist].Text);
        Assert.Equal("Abba - Waterloo", tracks["song.flac"][FieldCode.ArtistAndTitle].Text);
        Assert.Equal(new DateTime(1974, 1, 1), tracks["song.flac"][FieldCode.Year].Date);
        Assert.Equal("1970s", tracks["song.flac"][FieldCode.Decade].Text);
    }

    /// <summary>Adds an untitled FLAC file holding exactly the given Vorbis comments (a key may repeat).</summary>
    private void Track(string name, params (string Key, string Value)[] comments) =>
        TaggedMedia.Edit(TaggedMedia.Tone(_music, name), file =>
        {
            var xiph = file.Tag<TagLib.Ogg.XiphComment>(TagLib.TagTypes.Xiph);
            foreach (var group in comments.GroupBy(comment => comment.Key))
            {
                xiph.SetField(group.Key, group.Select(comment => comment.Value).ToArray());
            }
        });

    /// <summary>Scans the music folder, then reads <paramref name="field"/> for every Track, keyed by file name.</summary>
    /// <summary>The values a list field holds in a row, as the track list gives them (<see cref="ListValues.Split"/>).</summary>
    private static string[] Texts(FieldValue value) => [.. ListValues.Split(value).Select(item => item.Text!)];

    private async Task<Dictionary<string, FieldValue>> Read(FieldCode field) =>
        (await ReadAll(field)).ToDictionary(track => track.Key, track => track.Value[field], StringComparer.Ordinal);

    /// <summary>Scans the music folder, then reads the fields for every Track, keyed by file name.</summary>
    private async Task<Dictionary<string, Dictionary<FieldCode, FieldValue>>> ReadAll(params FieldCode[] fields)
    {
        await _library.ScanAsync([_music], Token);
        var list = await _library.ReadTrackListAsync(new TrackListQuery([.. fields, FieldCode.FilePath]), Token);
        var tracks = new Dictionary<string, Dictionary<FieldCode, FieldValue>>(StringComparer.Ordinal);
        for (var row = 0; row < list.Count; row++)
        {
            tracks[Path.GetFileName(list.Value(row, FieldCode.FilePath).Text!)] = fields.ToDictionary(field => field, field => list.Value(row, field));
        }

        return tracks;
    }
}
