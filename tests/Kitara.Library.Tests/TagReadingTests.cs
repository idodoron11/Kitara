using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>The <b>Tags</b> read from files of several types, as the <b>Library</b> stores them for each <b>Track</b>.</summary>
public sealed class TagReadingTests : IDisposable
{
    private static readonly FieldCode[] Fields =
        [FieldCode.Title, FieldCode.Artist, FieldCode.Album, FieldCode.Year, FieldCode.Rating, FieldCode.FilePath];

    private readonly string _root = TestMedia.TempFolder();
    private readonly string _music;
    private readonly SqliteLibrary _library;

    public TagReadingTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
        _library = SqliteLibrary.Open(Path.Combine(_root, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
    }

    public void Dispose()
    {
        _library.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Tracks_of_several_types_hold_the_tags_read_from_their_files()
    {
        TaggedMedia.Committed(_music, "id3v22.mp3");
        TaggedMedia.Committed(_music, "info-id3.wav");
        TaggedMedia.Edit(TaggedMedia.Tone(_music, "vorbis.ogg"), file =>
        {
            var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph, create: true);
            xiph.SetField("TITLE", "Vorbis Title");
            xiph.SetField("ARTIST", "Vorbis Artist");
            xiph.SetField("DATE", "2010-04-02");
            xiph.SetField("RATING", "90");
        });
        TaggedMedia.Edit(TaggedMedia.Tone(_music, "itunes.m4a"), file =>
        {
            var apple = (TagLib.Mpeg4.AppleTag)file.GetTag(TagLib.TagTypes.Apple, create: true);
            apple.Title = "MP4 Title";
            apple.Album = "MP4 Album";
            apple.SetText("rate", "40");
        });
        TaggedMedia.Edit(TaggedMedia.Tone(_music, "windows.wma"), file =>
        {
            var asf = (TagLib.Asf.Tag)file.GetTag(TagLib.TagTypes.Asf, create: true);
            asf.Title = "WMA Title";
            asf.SetDescriptors("WM/SharedUserRating", new TagLib.Asf.ContentDescriptor("WM/SharedUserRating", 99u));
        });

        var summary = await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(5, summary.Added);
        var tracks = await ReadTracks();
        Assert.Equal(("Two Point Two", "Old Tagger", "Three-Letter Frames"), Texts(tracks["id3v22.mp3"]));
        Assert.Equal(new DateTime(1998, 1, 1), tracks["id3v22.mp3"][FieldCode.Year].Date);
        Assert.Equal(("ID3 Title", "ID3 Artist", "Info Album"), Texts(tracks["info-id3.wav"]));
        Assert.Equal(("Vorbis Title", "Vorbis Artist", null), Texts(tracks["vorbis.ogg"]));
        Assert.Equal(new DateTime(2010, 4, 2), tracks["vorbis.ogg"][FieldCode.Year].Date);
        Assert.Equal(90, tracks["vorbis.ogg"][FieldCode.Rating].Rating);
        Assert.Equal(("MP4 Title", null, "MP4 Album"), Texts(tracks["itunes.m4a"]));
        Assert.Equal(40, tracks["itunes.m4a"][FieldCode.Rating].Rating);
        Assert.Equal("WMA Title", tracks["windows.wma"][FieldCode.Title].Text);
        Assert.Equal(100, tracks["windows.wma"][FieldCode.Rating].Rating);
    }

    [Fact]
    public async Task A_file_with_a_damaged_tag_is_still_added_with_what_could_be_read()
    {
        TaggedMedia.Committed(_music, "damaged-id3v2.mp3");

        var summary = await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Added);
        Assert.Equal(0, summary.Unreadable);
        var track = (await ReadTracks())["damaged-id3v2.mp3"];
        Assert.Equal(("Survivor", "Damaged Tagger", null), Texts(track));
    }

    private async Task<Dictionary<string, Dictionary<FieldCode, FieldValue>>> ReadTracks()
    {
        var list = await _library.ReadTrackListAsync(new TrackListQuery(Fields), TestContext.Current.CancellationToken);
        return Enumerable.Range(0, list.Count).ToDictionary(
            row => Path.GetFileName(list.Value(row, FieldCode.FilePath).Text!),
            row => Fields.ToDictionary(field => field, field => list.Value(row, field)));
    }

    private static (string?, string?, string?) Texts(Dictionary<FieldCode, FieldValue> track) =>
        (track[FieldCode.Title].Text, track[FieldCode.Artist].Text, track[FieldCode.Album].Text);
}
