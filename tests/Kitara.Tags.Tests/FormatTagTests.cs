using Kitara.Audio.Tests;
using Kitara.Fields;
using TagLib;

namespace Kitara.Tags.Tests;

/// <summary>
/// The tag formats of the other file types TagLib# reads (Vorbis comments, MP4 atoms, ASF
/// attributes, RIFF INFO, AIFF, APEv2 types), read through <see cref="ITagReader"/>.
/// </summary>
public sealed class FormatTagTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("song.ogg")]
    [InlineData("song.opus")]
    [InlineData("song.flac")]
    public void A_vorbis_comment_gives_its_fields_by_key(string name)
    {
        var path = Vorbis(name, xiph =>
        {
            xiph.SetField("TITLE", "Vorbis Title");
            xiph.SetField("ARTIST", "First", "Second");
            xiph.SetField("ALBUMARTIST", "The Band");
            xiph.SetField("ALBUM", "Vorbis Album");
            xiph.SetField("DATE", "1999-03");
            xiph.SetField("TRACKNUMBER", "4");
            xiph.SetField("TRACKTOTAL", "11");
            xiph.SetField("DISCNUMBER", "1/2");
            xiph.SetField("ORGANIZATION", "Label Records");
            xiph.SetField("CONTENTGROUP", "Group");
            xiph.SetField("CONDUCTOR", "Conductor");
            xiph.SetField("COMMENT", "Vorbis comment");
            xiph.SetField("LYRICS", "La la");
            xiph.SetField("BPM", "90");
            xiph.SetField("RATING", "80");
        });

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Xiph));
        var fields = result.Fields;
        Assert.Equal("Vorbis Title", fields[FieldCode.Title].Text);
        Assert.Equal(["First", "Second"], fields.GetList(FieldCode.Artist).Select(v => v.Text));
        Assert.Equal("The Band", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal("Vorbis Album", fields[FieldCode.Album].Text);
        Assert.Equal(new DateTime(1999, 3, 1), fields[FieldCode.Year].Date);
        Assert.Equal(DatePrecision.Month, fields[FieldCode.Year].DatePrecision);
        Assert.Equal(4, fields[FieldCode.TrackNo].Number);
        Assert.Equal(11, fields[FieldCode.TrackCount].Number);
        Assert.Equal(1, fields[FieldCode.DiscNo].Number);
        Assert.Equal(2, fields[FieldCode.DiscCount].Number);
        Assert.Equal("Label Records", fields[FieldCode.Publisher].Text);
        Assert.Equal("Group", fields[FieldCode.Grouping].Text);
        Assert.Equal("Conductor", fields[FieldCode.Conductor].Text);
        Assert.Equal("Vorbis comment", fields[FieldCode.Comment].Text);
        Assert.Equal("La la", fields[FieldCode.Lyrics].Text);
        Assert.Equal(90, fields[FieldCode.BeatsPerMin].Number);
        Assert.Equal(80, fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void Vorbis_aliases_are_read_when_the_primary_key_is_absent()
    {
        var path = Vorbis("aliases.ogg", xiph =>
        {
            xiph.SetField("BAND", "Band Alias");
            xiph.SetField("LABEL", "Label Alias");
            xiph.SetField("GROUPING", "Grouping Alias");
            xiph.SetField("TOTALTRACKS", "8");
            xiph.SetField("DESCRIPTION", "Description Alias");
            xiph.SetField("UNSYNCEDLYRICS", "Lyrics Alias");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal("Band Alias", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal("Label Alias", fields[FieldCode.Publisher].Text);
        Assert.Equal("Grouping Alias", fields[FieldCode.Grouping].Text);
        Assert.Equal(8, fields[FieldCode.TrackCount].Number);
        Assert.Equal("Description Alias", fields[FieldCode.Comment].Text);
        Assert.Equal("Lyrics Alias", fields[FieldCode.Lyrics].Text);
    }

    [Fact]
    public void The_primary_vorbis_key_wins_over_its_alias_in_any_order()
    {
        var path = Vorbis("both.ogg", xiph =>
        {
            xiph.SetField("BAND", "Alias");
            xiph.SetField("ALBUMARTIST", "Primary");
        });

        Assert.Equal("Primary", _reader.Read(path).Fields[FieldCode.AlbumArtist].Text);
    }

    [Fact]
    public void An_opus_r128_gain_is_read_as_replaygain()
    {
        // -1280 / 256 = -5 dB against -23 LUFS = 0 dB ReplayGain (-18 LUFS).
        var path = Vorbis("gain.opus", xiph => xiph.SetField("R128_TRACK_GAIN", "-1280"));

        Assert.Equal(0, _reader.Read(path).Fields[FieldCode.ReplayGainTrack].Number);
    }

    [Theory]
    [InlineData("RATING", "0", 0)]
    [InlineData("RATING", "50", 50)]
    [InlineData("RATING", "100", 100)]
    [InlineData("RATING", "67", 70)] // nearest half star
    [InlineData("RATING WMP", "75", 80)]
    public void A_vorbis_rating_is_stars_times_20(string key, string value, int rating)
    {
        var path = Vorbis("rated.flac", xiph => xiph.SetField(key, value));

        Assert.Equal(rating, _reader.Read(path).Fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void A_rating_that_does_not_parse_goes_to_other_tags()
    {
        var path = Vorbis("bad-rating.flac", xiph => xiph.SetField("RATING", "great"));

        var fields = _reader.Read(path).Fields;

        Assert.True(fields[FieldCode.Rating].IsEmpty);
        Assert.Contains("RATING=great", fields[FieldCode.OtherTags].Text!.Split('\n'));
    }

    [Fact]
    public void Mp4_atoms_give_their_fields()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "song.m4a"), file =>
        {
            var apple = file.Tag<TagLib.Mpeg4.AppleTag>(TagTypes.Apple);
            apple.Title = "MP4 Title";
            apple.Performers = ["MP4 Artist"];
            apple.AlbumArtists = ["MP4 Album Artist"];
            apple.Album = "MP4 Album";
            apple.Composers = ["MP4 Composer"];
            apple.Genres = ["Electronic"];
            apple.Track = 6;
            apple.TrackCount = 13;
            apple.Disc = 1;
            apple.DiscCount = 3;
            apple.BeatsPerMinute = 124;
            apple.SetText(Atom("©day"), "2012-07-01T07:00:00Z");
            apple.SetText(Atom("©con"), "MP4 Conductor");
            apple.SetText(Atom("©grp"), "MP4 Grouping");
            apple.SetText("rate", "60");
            apple.SetDashBox("com.apple.iTunes", "MOOD", "Happy");
            apple.SetDashBox("com.apple.iTunes", "UNMAPPED THING", "kept");
        });

        var result = _reader.Read(path);

        Assert.True(result.Blocks.HasFlag(TagBlocks.Mp4));
        var fields = result.Fields;
        Assert.Equal("MP4 Title", fields[FieldCode.Title].Text);
        Assert.Equal("MP4 Artist", fields[FieldCode.Artist].Text);
        Assert.Equal("MP4 Album Artist", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal("MP4 Album", fields[FieldCode.Album].Text);
        Assert.Equal("MP4 Composer", fields[FieldCode.Composer].Text);
        Assert.Equal("Electronic", fields[FieldCode.Genre].Text);
        Assert.Equal(6, fields[FieldCode.TrackNo].Number);
        Assert.Equal(13, fields[FieldCode.TrackCount].Number);
        Assert.Equal(1, fields[FieldCode.DiscNo].Number);
        Assert.Equal(3, fields[FieldCode.DiscCount].Number);
        Assert.Equal(124, fields[FieldCode.BeatsPerMin].Number);
        Assert.Equal(new DateTime(2012, 7, 1, 7, 0, 0), fields[FieldCode.Year].Date);
        Assert.Equal("MP4 Conductor", fields[FieldCode.Conductor].Text);
        Assert.Equal("MP4 Grouping", fields[FieldCode.Grouping].Text);
        Assert.Equal(60, fields[FieldCode.Rating].Rating);
        Assert.Equal("Happy", fields[FieldCode.Mood].Text);
        Assert.Contains("----:com.apple.iTunes:UNMAPPED THING=kept", fields[FieldCode.OtherTags].Text!.Split('\n'));
    }

    [Fact]
    public void Asf_attributes_give_their_fields()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "song.wma"), file =>
        {
            var asf = file.Tag<TagLib.Asf.Tag>(TagTypes.Asf);
            asf.Title = "WMA Title";
            asf.ContentDescriptionObject.Author = "WMA Artist";
            asf.SetDescriptorString("WMA Album", "WM/AlbumTitle");
            asf.SetDescriptorString("WMA Album Artist", "WM/AlbumArtist");
            asf.SetDescriptorString("2003", "WM/Year");
            asf.SetDescriptors("WM/TrackNumber", new TagLib.Asf.ContentDescriptor("WM/TrackNumber", 9u));
            asf.SetDescriptorString("2/3", "WM/PartOfSet");
            asf.SetDescriptorString("Ambient", "WM/Genre");
            asf.SetDescriptorString("WMA Lyricist", "WM/Writer");
            asf.SetDescriptorString("Rainy day", "musicbee/OCCASION");
        });

        var result = _reader.Read(path);

        Assert.True(result.Blocks.HasFlag(TagBlocks.Asf));
        var fields = result.Fields;
        Assert.Equal("WMA Title", fields[FieldCode.Title].Text);
        Assert.Equal("WMA Artist", fields[FieldCode.Artist].Text);
        Assert.Equal("WMA Album", fields[FieldCode.Album].Text);
        Assert.Equal("WMA Album Artist", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal(new DateTime(2003, 1, 1), fields[FieldCode.Year].Date);
        Assert.Equal(9, fields[FieldCode.TrackNo].Number);
        Assert.Equal(2, fields[FieldCode.DiscNo].Number);
        Assert.Equal(3, fields[FieldCode.DiscCount].Number);
        Assert.Equal("Ambient", fields[FieldCode.Genre].Text);
        Assert.Equal("WMA Lyricist", fields[FieldCode.Lyricist].Text);
        Assert.Equal("Rainy day", fields[FieldCode.Occasion].Text);
    }

    [Theory]
    [InlineData(1u, 20)]
    [InlineData(25u, 40)]
    [InlineData(50u, 60)]
    [InlineData(75u, 80)]
    [InlineData(99u, 100)]
    public void A_wma_shared_user_rating_maps_to_stars(uint value, int rating)
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "rated.wma"), file =>
            file.Tag<TagLib.Asf.Tag>(TagTypes.Asf).SetDescriptors(
                "WM/SharedUserRating", new TagLib.Asf.ContentDescriptor("WM/SharedUserRating", value)));

        Assert.Equal(rating, _reader.Read(path).Fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void A_wav_gives_its_riff_info_and_id3_chunk_with_id3_preferred()
    {
        var result = _reader.Read(TaggedMedia.Committed(_folder, "info-id3.wav"));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.Id3v2 | TagBlocks.RiffInfo, result.Blocks);
        var fields = result.Fields;
        Assert.Equal("ID3 Title", fields[FieldCode.Title].Text);
        Assert.Equal("ID3 Artist", fields[FieldCode.Artist].Text);
        Assert.Equal("ID3 Genre", fields[FieldCode.Genre].Text);
        Assert.Equal("Info Album", fields[FieldCode.Album].Text);
        Assert.Equal("Only in INFO", fields[FieldCode.Comment].Text);
        Assert.Equal("Info Composer", fields[FieldCode.Composer].Text);
        Assert.Equal("Info Lyricist", fields[FieldCode.Lyricist].Text);
        Assert.Equal("Info Album Artist", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal(3, fields[FieldCode.TrackNo].Number);
        Assert.Equal(new DateTime(2004, 1, 1), fields[FieldCode.Year].Date);
        Assert.Contains("ISFT=make-media.py", fields[FieldCode.OtherTags].Text!.Split('\n'));
        var properties = Assert.IsType<AudioProperties>(result.Properties);
        Assert.Equal(8000, properties.SampleRate);
    }

    [Fact]
    public void A_wav_with_only_riff_info_gives_its_fields()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "info.wav"), file =>
        {
            var info = file.Tag<TagLib.Riff.InfoTag>(TagTypes.RiffInfo);
            info.SetValue("INAM", "Only Info");
            info.SetValue("IART", "Info Artist");
            info.SetValue("IRTD", "40");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal("Only Info", fields[FieldCode.Title].Text);
        Assert.Equal("Info Artist", fields[FieldCode.Artist].Text);
        Assert.Equal(40, fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void An_aiff_gives_its_id3_chunk()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "song.aiff"), file =>
        {
            var id3 = file.Tag<TagLib.Id3v2.Tag>(TagTypes.Id3v2);
            id3.SetTextFrame("TIT2", "AIFF Title");
            id3.SetTextFrame("TPE1", "AIFF Artist");
        });

        var result = _reader.Read(path);

        Assert.True(result.Blocks.HasFlag(TagBlocks.Id3v2));
        Assert.Equal("AIFF Title", result.Fields[FieldCode.Title].Text);
        Assert.Equal("AIFF Artist", result.Fields[FieldCode.Artist].Text);
    }

    [Theory]
    [InlineData("song.ape")]
    [InlineData("song.wv")]
    [InlineData("song.mpc")]
    public void An_apev2_type_gives_its_apev2_tag(string name)
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, name), file =>
        {
            var ape = file.Tag<TagLib.Ape.Tag>(TagTypes.Ape);
            ape.SetValue("Title", "APE Title");
            ape.SetValue("Artist", "APE Artist");
            ape.SetValue("Album Artist", "APE Album Artist");
            ape.SetValue("Disc", "2");
            ape.SetValue("Rating", "60");
        });

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Ape));
        Assert.Equal("APE Title", result.Fields[FieldCode.Title].Text);
        Assert.Equal("APE Artist", result.Fields[FieldCode.Artist].Text);
        Assert.Equal("APE Album Artist", result.Fields[FieldCode.AlbumArtist].Text);
        Assert.Equal(2, result.Fields[FieldCode.DiscNo].Number);
        Assert.Equal(60, result.Fields[FieldCode.Rating].Rating);
        Assert.NotNull(result.Properties);
    }

    [Fact]
    public void An_apev2_type_ignores_an_id3v1_tag()
    {
        // Appended by hand, so the file has no APEv2 tag: TagLib# then makes one in memory with the
        // ID3v1 tag's values, which must not be read either.
        var path = TaggedMedia.Tone(_folder, "id3.wv");
        using (var stream = new FileStream(path, FileMode.Append))
        {
            stream.Write(new TagLib.Id3v1.Tag { Title = "Not read", Performers = ["Not read"] }.Render().Data);
        }

        var result = _reader.Read(path);

        Assert.Equal(TagBlocks.None, result.Blocks);
        Assert.Equal(0, result.Fields.Count);
    }

    /// <summary>An MP4 atom name: its "©" is the single byte 0xA9.</summary>
    private static ByteVector Atom(string name) => ByteVector.FromString(name, StringType.Latin1);

    private string Vorbis(string name, Action<TagLib.Ogg.XiphComment> write) =>
        TaggedMedia.Edit(TaggedMedia.Tone(_folder, name), file => write(file.Tag<TagLib.Ogg.XiphComment>(TagTypes.Xiph)));
}
