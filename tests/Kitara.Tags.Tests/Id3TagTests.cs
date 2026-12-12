using Kitara.Audio.Tests;
using Kitara.Fields;
using TagLib;
using TagLib.Id3v2;

namespace Kitara.Tags.Tests;

/// <summary>ID3 (v2.2, v2.3, v2.4, v1) and APEv2 tags in MP3 files, read through <see cref="ITagReader"/>.</summary>
public sealed class Id3TagTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_id3v22_tag_is_read_with_its_frames_mapped_to_their_v23_names()
    {
        var result = _reader.Read(TaggedMedia.Committed(_folder, "id3v22.mp3"));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Id3v2));
        var fields = result.Fields;
        Assert.Equal("Two Point Two", fields[FieldCode.Title].Text);
        Assert.Equal("Old Tagger", fields[FieldCode.Artist].Text);
        Assert.Equal("Three-Letter Frames", fields[FieldCode.Album].Text);
        Assert.Equal(new DateTime(1998, 1, 1), fields[FieldCode.Year].Date);
        Assert.Equal(4, fields[FieldCode.TrackNo].Number);
        Assert.Equal(9, fields[FieldCode.TrackCount].Number);
        Assert.Equal("Jazz", fields[FieldCode.Genre].Text);
        Assert.Equal("A Composer", fields[FieldCode.Composer].Text);
        Assert.Equal("A Lyricist", fields[FieldCode.Lyricist].Text); // TXT = TEXT
        Assert.Equal("The Original Artist", fields[FieldCode.OriginalArtist].Text); // TOA = TOPE
        Assert.Equal("Written as ID3v2.2", fields[FieldCode.Comment].Text);
        Assert.Equal("Mellow", fields[FieldCode.Mood].Text); // TXX:MOOD
    }

    [Fact]
    public void A_file_tagged_by_another_player_gives_every_value_it_wrote()
    {
        // Tagged by another player, with its own choices of frames, encodings and
        // separators (Media/Committed/ORIGIN.txt lists every value it was given).
        var result = _reader.Read(TaggedMedia.Committed(_folder, "player-tagged.mp3"));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.Id3v2 | TagBlocks.Id3v1, result.Blocks);
        var fields = result.Fields;
        Assert.Equal(["AC/DC", "Björk"], fields.GetList(FieldCode.Artist).Select(value => value.Text));
        Assert.Equal("AC/DC", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal("AC/DC Album", fields[FieldCode.Album].Text);
        Assert.Equal(new DateTime(2026, 1, 1), fields[FieldCode.Year].Date);
        Assert.Equal(["Rock", "Electronic"], fields.GetList(FieldCode.Genre).Select(value => value.Text));
        Assert.Equal(2, fields[FieldCode.TrackNo].Number);
        Assert.Equal(10, fields[FieldCode.TrackCount].Number);
        Assert.Equal(1, fields[FieldCode.DiscNo].Number);
        Assert.Equal(2, fields[FieldCode.DiscCount].Number);
        Assert.Equal("My comment", fields[FieldCode.Comment].Text);
        Assert.Equal(70, fields[FieldCode.Rating].Rating); // POPM byte 186: 3½ stars
        var others = fields[FieldCode.OtherTags].Text?.Split('\n');
        Assert.NotNull(others);
        Assert.Contains("TXXX:MYMOOD=My Custom Mood", others); // a custom tag the user defined
        Assert.Contains("TXXX:DISPLAY ARTIST=AC/DC; Björk", others); // the artists as the user typed them
    }

    [Fact]
    public void An_id3v23_tag_gives_the_core_fields_by_frame()
    {
        var path = Mp3(version: 3, id3 =>
        {
            id3.SetTextFrame("TIT2", "Title");
            id3.SetTextFrame("TPE1", "Artist");
            id3.SetTextFrame("TPE2", "Album Artist");
            id3.SetTextFrame("TALB", "Album");
            id3.SetTextFrame("TCOM", "Composer");
            id3.SetTextFrame("TPE3", "Conductor");
            id3.SetTextFrame("TEXT", "Lyricist");
            id3.SetTextFrame("TCON", "Rock");
            id3.SetTextFrame("TDRC", "1971");
            id3.SetTextFrame("TRCK", "3/10");
            id3.SetTextFrame("TPOS", "2/2");
            id3.SetTextFrame("TIT1", "Grouping");
            id3.SetTextFrame("TPUB", "Publisher");
            id3.SetTextFrame("TBPM", "128");
            id3.SetTextFrame("TCMP", "1");
            id3.SetTextFrame("TOPE", "Original Artist");
            id3.SetTextFrame("TSOP", "Artist, The");
            id3.SetTextFrame("MVNM", "Allegro");
            id3.SetTextFrame("MVIN", "1/4");
            UserTextInformationFrame.Get(id3, "Work", create: true).Text = ["Symphony"];
            UserTextInformationFrame.Get(id3, "OCCASION", create: true).Text = ["Party"];
            UserTextInformationFrame.Get(id3, "replaygain_track_gain", create: true).Text = ["-6.50 dB"];
            CommentsFrame.Get(id3, "", "eng", create: true).Text = "A comment";
            UnsynchronisedLyricsFrame.Get(id3, "", "eng", create: true).Text = "Line one\nLine two";
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal("Title", fields[FieldCode.Title].Text);
        Assert.Equal("Artist", fields[FieldCode.Artist].Text);
        Assert.Equal("Album Artist", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal("Album", fields[FieldCode.Album].Text);
        Assert.Equal("Composer", fields[FieldCode.Composer].Text);
        Assert.Equal("Conductor", fields[FieldCode.Conductor].Text);
        Assert.Equal("Lyricist", fields[FieldCode.Lyricist].Text);
        Assert.Equal("Rock", fields[FieldCode.Genre].Text);
        Assert.Equal(new DateTime(1971, 1, 1), fields[FieldCode.Year].Date);
        Assert.Equal(DatePrecision.Year, fields[FieldCode.Year].DatePrecision);
        Assert.Equal(3, fields[FieldCode.TrackNo].Number);
        Assert.Equal(10, fields[FieldCode.TrackCount].Number);
        Assert.Equal(2, fields[FieldCode.DiscNo].Number);
        Assert.Equal(2, fields[FieldCode.DiscCount].Number);
        Assert.Equal("Grouping", fields[FieldCode.Grouping].Text);
        Assert.Equal("Publisher", fields[FieldCode.Publisher].Text);
        Assert.Equal(128, fields[FieldCode.BeatsPerMin].Number);
        Assert.True(fields[FieldCode.CompilationFlag].Boolean);
        Assert.Equal("Original Artist", fields[FieldCode.OriginalArtist].Text);
        Assert.Equal("Artist, The", fields[FieldCode.SortArtist].Text);
        Assert.Equal("Allegro", fields[FieldCode.MovementName].Text);
        Assert.Equal(1, fields[FieldCode.MovementNo].Number);
        Assert.Equal(4, fields[FieldCode.MovementCount].Number);
        Assert.Equal("Symphony", fields[FieldCode.Work].Text);
        Assert.Equal("Party", fields[FieldCode.Occasion].Text);
        Assert.Equal(-6.5, fields[FieldCode.ReplayGainTrack].Number);
        Assert.Equal("A comment", fields[FieldCode.Comment].Text);
        Assert.Equal("Line one\nLine two", fields[FieldCode.Lyrics].Text);
    }

    [Fact]
    public void An_id3v24_tag_gives_its_full_date_and_v24_frames()
    {
        var path = Mp3(version: 4, id3 =>
        {
            id3.SetTextFrame("TIT2", "Four");
            id3.SetTextFrame("TDRC", "2004-05-12");
            id3.SetTextFrame("TMOO", "Calm");
            id3.SetTextFrame("TDOR", "1999");
        });

        var result = _reader.Read(path);

        Assert.Equal("Four", result.Fields[FieldCode.Title].Text);
        Assert.Equal(new DateTime(2004, 5, 12), result.Fields[FieldCode.Year].Date);
        Assert.Equal(DatePrecision.Day, result.Fields[FieldCode.Year].DatePrecision);
        Assert.Equal("Calm", result.Fields[FieldCode.Mood].Text);
        Assert.Equal(new DateTime(1999, 1, 1), result.Fields[FieldCode.OriginalYear].Date);
    }

    [Fact]
    public void An_id3v1_tag_alone_gives_its_fields()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "v1.mp3"), file =>
        {
            file.RemoveTags(TagTypes.Id3v2); // TagLib# adds an empty ID3v2 tag to every MP3 it opens
            var v1 = file.Tag<TagLib.Id3v1.Tag>(TagTypes.Id3v1);
            v1.Title = "Version One";
            v1.Performers = ["Old Artist"];
            v1.Album = "Old Album";
            v1.Year = 1985;
            v1.Comment = "v1 comment";
            v1.Track = 5;
            v1.Genres = ["Blues"];
        });

        var result = _reader.Read(path);

        Assert.Equal(TagBlocks.Id3v1, result.Blocks);
        Assert.Equal("Version One", result.Fields[FieldCode.Title].Text);
        Assert.Equal("Old Artist", result.Fields[FieldCode.Artist].Text);
        Assert.Equal("Old Album", result.Fields[FieldCode.Album].Text);
        Assert.Equal(new DateTime(1985, 1, 1), result.Fields[FieldCode.Year].Date);
        Assert.Equal("v1 comment", result.Fields[FieldCode.Comment].Text);
        Assert.Equal(5, result.Fields[FieldCode.TrackNo].Number);
        Assert.Equal("Blues", result.Fields[FieldCode.Genre].Text);
    }

    [Fact]
    public void An_apev2_tag_on_an_mp3_gives_its_fields()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "ape.mp3"), file =>
        {
            file.RemoveTags(TagTypes.Id3v1 | TagTypes.Id3v2);
            var ape = file.Tag<TagLib.Ape.Tag>(TagTypes.Ape);
            ape.SetValue("Title", "From APE");
            ape.SetValue("Artist", "APE Artist");
            ape.SetValue("Track", "2/12");
            ape.SetValue("Year", "2001");
            ape.SetValue("ContentGroup", "APE Grouping");
        });

        var result = _reader.Read(path);

        Assert.Equal(TagBlocks.Ape, result.Blocks);
        Assert.Equal("From APE", result.Fields[FieldCode.Title].Text);
        Assert.Equal("APE Artist", result.Fields[FieldCode.Artist].Text);
        Assert.Equal(2, result.Fields[FieldCode.TrackNo].Number);
        Assert.Equal(12, result.Fields[FieldCode.TrackCount].Number);
        Assert.Equal(new DateTime(2001, 1, 1), result.Fields[FieldCode.Year].Date);
        Assert.Equal("APE Grouping", result.Fields[FieldCode.Grouping].Text);
    }

    [Fact]
    public void Each_field_comes_from_id3v2_then_apev2_then_id3v1()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "all.mp3"), file =>
        {
            var id3 = file.Tag<TagLib.Id3v2.Tag>(TagTypes.Id3v2);
            id3.SetTextFrame("TIT2", "ID3v2 title");
            var ape = file.Tag<TagLib.Ape.Tag>(TagTypes.Ape);
            ape.SetValue("Title", "APE title");
            ape.SetValue("Album", "APE album");
            var v1 = file.Tag<TagLib.Id3v1.Tag>(TagTypes.Id3v1);
            v1.Title = "v1 title";
            v1.Album = "v1 album";
            v1.Comment = "v1 comment";
        });

        var result = _reader.Read(path);

        Assert.Equal(TagBlocks.Id3v2 | TagBlocks.Ape | TagBlocks.Id3v1, result.Blocks);
        Assert.Equal("ID3v2 title", result.Fields[FieldCode.Title].Text);
        Assert.Equal("APE album", result.Fields[FieldCode.Album].Text);
        Assert.Equal("v1 comment", result.Fields[FieldCode.Comment].Text);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(13, 10)]
    [InlineData(1, 20)]
    [InlineData(54, 30)]
    [InlineData(64, 40)]
    [InlineData(118, 50)]
    [InlineData(128, 60)]
    [InlineData(186, 70)]
    [InlineData(196, 80)]
    [InlineData(242, 90)]
    [InlineData(255, 100)]
    public void A_popm_rating_byte_maps_to_its_half_star(byte popm, int rating)
    {
        var path = Mp3(version: 3, id3 => PopularimeterFrame.Get(id3, "Kitara", create: true).Rating = popm);

        Assert.Equal(rating, _reader.Read(path).Fields[FieldCode.Rating].Rating);
    }

    [Theory]
    [InlineData(20, 20)] // between the half-star bytes: the whole-star band (1-31)
    [InlineData(100, 60)] // 96-159
    [InlineData(230, 100)] // 224-255
    public void A_popm_byte_that_is_not_a_half_star_byte_maps_to_its_whole_star_band(byte popm, int rating)
    {
        var path = Mp3(version: 3, id3 => PopularimeterFrame.Get(id3, "Windows Media Player 9 Series", create: true).Rating = popm);

        Assert.Equal(rating, _reader.Read(path).Fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void The_kitara_popm_frame_wins_over_another_players()
    {
        var path = Mp3(version: 3, id3 =>
        {
            PopularimeterFrame.Get(id3, "Windows Media Player 9 Series", create: true).Rating = 255;
            PopularimeterFrame.Get(id3, "Kitara", create: true).Rating = 64;
        });

        Assert.Equal(40, _reader.Read(path).Fields[FieldCode.Rating].Rating);
    }

    [Fact]
    public void An_rva2_frame_gives_the_relative_volume_adjustment_in_db()
    {
        var path = Mp3(version: 4, id3 =>
            RelativeVolumeFrame.Get(id3, "track", create: true).SetVolumeAdjustment(ChannelType.MasterVolume, -3.5f));

        Assert.Equal(-3.5, _reader.Read(path).Fields[FieldCode.RelativeVolumeAdjustment].Number);
    }

    [Fact]
    public void An_rvad_frame_gives_the_relative_volume_adjustment_in_db()
    {
        // Both channels increased by 0x8000 / 2^16 = half: a factor of 1.5, 20·log10(1.5) = 3.52 dB.
        var path = Mp3(version: 3, id3 =>
            id3.AddFrame(new UnknownFrame("RVAD", new ByteVector([3, 16, 0x80, 0x00, 0x80, 0x00]))));

        Assert.Equal(3.52, _reader.Read(path).Fields[FieldCode.RelativeVolumeAdjustment].Number);
    }

    [Fact]
    public void Tags_with_no_field_go_to_other_tags()
    {
        var path = Mp3(version: 3, id3 =>
        {
            id3.SetTextFrame("TIT2", "Has others");
            id3.SetTextFrame("TSRC", "USRC17607839");
            UserTextInformationFrame.Get(id3, "MY CUSTOM TAG", create: true).Text = ["custom value"];
            CommentsFrame.Get(id3, "iTunNORM", "eng", create: true).Text = "00000A";
        });

        var others = _reader.Read(path).Fields[FieldCode.OtherTags].Text;

        Assert.NotNull(others);
        var lines = others.Split('\n');
        Assert.Contains("TSRC=USRC17607839", lines);
        Assert.Contains("TXXX:MY CUSTOM TAG=custom value", lines);
        Assert.Contains("COMM:iTunNORM=00000A", lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("TIT2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3)] // UTF-16
    [InlineData(4)] // UTF-8
    public void Unicode_text_is_read_whole(byte version)
    {
        const string title = "Ünïcødé — 日本語の歌 🎵";
        var path = Mp3(version, id3 =>
        {
            id3.SetTextFrame("TIT2", title);
            id3.SetTextFrame("TPE1", "Мумий Тролль");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal(title, fields[FieldCode.Title].Text);
        Assert.Equal("Мумий Тролль", fields[FieldCode.Artist].Text);
    }

    [Fact]
    public void Control_characters_are_stripped_and_line_breaks_kept_only_in_multi_line_fields()
    {
        var path = Mp3(version: 4, id3 =>
        {
            id3.SetTextFrame("TIT2", "Tab\there\u0001 bell\u0007 unit\u001Fsep\r\nend");
            CommentsFrame.Get(id3, "", "eng", create: true).Text = "First line\u0002\nSecond line";
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal("Tabhere bell unitsepend", fields[FieldCode.Title].Text);
        Assert.Equal("First line\nSecond line", fields[FieldCode.Comment].Text);
    }

    private string Mp3(byte version, Action<TagLib.Id3v2.Tag> write, string name = "song.mp3") =>
        TaggedMedia.Edit(TaggedMedia.Tone(_folder, name), file =>
        {
            var id3 = file.Tag<TagLib.Id3v2.Tag>(TagTypes.Id3v2);
            id3.Version = version;
            write(id3);
        });
}
