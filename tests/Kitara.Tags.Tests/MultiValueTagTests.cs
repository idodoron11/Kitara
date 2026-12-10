using Kitara.Audio.Tests;
using Kitara.Fields;
using TagLib;
using TagLib.Id3v2;

namespace Kitara.Tags.Tests;

/// <summary>
/// <b>Multi-value fields</b> read through <see cref="ITagReader"/>: a format's own lists (NUL-separated
/// ID3v2 text, repeated Vorbis keys) and values split on <c>;</c> (Keywords on <c>,</c> and <c>;</c>),
/// never on <c>/</c> (storage model, LT-10).
/// </summary>
public sealed class MultiValueTagTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void A_nul_separated_id3v2_list_is_read_whole(byte version)
    {
        var path = Mp3(version, id3 =>
        {
            id3.SetTextFrame("TPE1", "Artist A", "Artist B", "Artist C");
            id3.SetTextFrame("TCOM", "Composer A", "Composer B");
            id3.SetTextFrame("TCON", "Rock", "Pop");
            id3.SetTextFrame("TPE2", "Album Artist A", "Album Artist B");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal(["Artist A", "Artist B", "Artist C"], Texts(fields, FieldCode.Artist));
        Assert.Equal(["Composer A", "Composer B"], Texts(fields, FieldCode.Composer));
        Assert.Equal(["Rock", "Pop"], Texts(fields, FieldCode.Genre));
        Assert.Equal(["Album Artist A", "Album Artist B"], Texts(fields, FieldCode.AlbumArtist));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void A_slash_never_splits_a_value(byte version)
    {
        var path = Mp3(version, id3 =>
        {
            id3.SetTextFrame("TPE1", "AC/DC");
            id3.SetTextFrame("TCOM", "Lennon/McCartney");
            id3.SetTextFrame("TCON", "Drum/Bass");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal(["AC/DC"], Texts(fields, FieldCode.Artist));
        Assert.Equal(["Lennon/McCartney"], Texts(fields, FieldCode.Composer));
        Assert.Equal(["Drum/Bass"], Texts(fields, FieldCode.Genre));
    }

    [Theory]
    [InlineData("TPE1", FieldCode.Artist)]
    [InlineData("TPE2", FieldCode.AlbumArtist)]
    [InlineData("TCOM", FieldCode.Composer)]
    [InlineData("TCON", FieldCode.Genre)]
    [InlineData("TIT1", FieldCode.Grouping)]
    [InlineData("TEXT", FieldCode.Lyricist)]
    [InlineData("TMOO", FieldCode.Mood)]
    [InlineData("TXXX:OCCASION", FieldCode.Occasion)]
    public void A_multi_value_field_is_split_on_semicolons_trimmed_with_empty_parts_dropped(string frame, FieldCode code)
    {
        var path = Mp3(4, id3 => SetText(id3, frame, "First;Second ; ;  Third;"));

        var fields = _reader.Read(path).Fields;

        Assert.Equal(["First", "Second", "Third"], Texts(fields, code));
    }

    [Fact]
    public void Semicolon_parts_and_nul_separated_values_make_one_list_in_order()
    {
        var path = Mp3(3, id3 => id3.SetTextFrame("TPE1", "A; B", "C"));

        Assert.Equal(["A", "B", "C"], Texts(_reader.Read(path).Fields, FieldCode.Artist));
    }

    [Fact]
    public void Keywords_split_on_commas_and_semicolons()
    {
        var path = Mp3(4, id3 => SetText(id3, "TXXX:KEYWORDS", "live, acoustic; demo,,remastered"));

        Assert.Equal(["live", "acoustic", "demo", "remastered"], Texts(_reader.Read(path).Fields, FieldCode.Keywords));
    }

    [Fact]
    public void Fields_that_are_not_multi_value_are_not_split()
    {
        var path = Mp3(4, id3 =>
        {
            id3.SetTextFrame("TIT2", "Title; with a semicolon");
            id3.SetTextFrame("TALB", "Album, with a comma");
            id3.SetTextFrame("TPE1", "Artist, with a comma");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal(["Title; with a semicolon"], Texts(fields, FieldCode.Title));
        Assert.Equal(["Album, with a comma"], Texts(fields, FieldCode.Album));
        Assert.Equal(["Artist, with a comma"], Texts(fields, FieldCode.Artist));
    }

    [Fact]
    public void A_vorbis_list_is_read_from_repeated_keys()
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, "list.flac"), file =>
        {
            var xiph = file.Tag<TagLib.Ogg.XiphComment>(TagTypes.Xiph);
            xiph.SetField("ARTIST", "AC/DC", "Second Artist");
            xiph.SetField("GENRE", "Rock", "Hard Rock; Blues");
            xiph.SetField("COMPOSER", "Composer A", "Composer B");
        });

        var fields = _reader.Read(path).Fields;

        Assert.Equal(["AC/DC", "Second Artist"], Texts(fields, FieldCode.Artist));
        Assert.Equal(["Rock", "Hard Rock", "Blues"], Texts(fields, FieldCode.Genre));
        Assert.Equal(["Composer A", "Composer B"], Texts(fields, FieldCode.Composer));
    }

    private static IEnumerable<string?> Texts(FieldValues fields, FieldCode code) => fields.GetList(code).Select(value => value.Text);

    private static void SetText(TagLib.Id3v2.Tag id3, string frame, string text)
    {
        if (frame.StartsWith("TXXX:", StringComparison.Ordinal))
        {
            UserTextInformationFrame.Get(id3, frame["TXXX:".Length..], create: true).Text = [text];
        }
        else
        {
            id3.SetTextFrame(frame, text);
        }
    }

    private string Mp3(byte version, Action<TagLib.Id3v2.Tag> write) =>
        TaggedMedia.Edit(TaggedMedia.Tone(_folder, "song.mp3"), file =>
        {
            var id3 = file.Tag<TagLib.Id3v2.Tag>(TagTypes.Id3v2);
            id3.Version = version;
            write(id3);
        });
}
