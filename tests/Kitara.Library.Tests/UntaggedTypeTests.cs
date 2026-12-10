using System.Collections.Concurrent;
using System.Text;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// Files Tags gives no audio properties for are probed with Audio's FFmpeg; files with no tags
/// (types with no tag support such as <c>.mka</c> and <c>.aac</c>) take their file name as title.
/// </summary>
public sealed class UntaggedTypeTests : IDisposable
{
    private static readonly FieldCode[] Fields =
    [
        FieldCode.Title, FieldCode.Artist, FieldCode.FilePath, FieldCode.FileDuration, FieldCode.FileSampleRate,
        FieldCode.FileChannels, FieldCode.FileBitrate,
    ];

    private readonly string _root = TestMedia.TempFolder();
    private readonly string _music;
    private readonly RecordingProbe _probe = new();
    private readonly SqliteLibrary _library;

    public UntaggedTypeTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
        _library = SqliteLibrary.Open(Path.Combine(_root, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance, probe: _probe);
    }

    public void Dispose()
    {
        _library.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("live take.mka", "matroska", "vorbis", 6)] // 3 s of Vorbis is under 20 KB
    [InlineData("live take.aac", "adts", "aac", 3)]
    public async Task An_untagged_type_is_added_with_its_probed_audio_properties_and_its_file_name_as_title(string name, string muxer, string encoder, int seconds)
    {
        EncodedMedia.Write(Path.Combine(_music, name), muxer, encoder, 44100, seconds * 44100);

        var summary = await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Added);
        Assert.Equal([name], _probe.Probed.Select(Path.GetFileName));
        var track = (await ReadTracks())[name];
        Assert.Equal("live take", track[FieldCode.Title].Text);
        Assert.True(track[FieldCode.Artist].IsEmpty);
        Assert.InRange(track[FieldCode.FileDuration].Time!.Value, TimeSpan.FromSeconds(seconds - 0.05), TimeSpan.FromSeconds(seconds + 0.05));
        Assert.Equal(44100d, track[FieldCode.FileSampleRate].Number);
        Assert.Equal(2d, track[FieldCode.FileChannels].Number);
        Assert.True(track[FieldCode.FileBitrate].Number > 0);
    }

    [Fact]
    public async Task A_file_tags_gives_no_properties_for_is_probed_and_others_are_not()
    {
        // TagLib# gives no properties for TTA (the fork reads only its APEv2 tag); it does for FLAC.
        TaggedMedia.Edit(TaggedMedia.Tone(_music, "true audio.tta"), file =>
            ((TagLib.Ape.Tag)file.GetTag(TagLib.TagTypes.Ape, create: true)).SetValue("Title", "TTA Title"));
        TaggedMedia.Flac(_music, "lossless.flac", new TestTags(Title: "FLAC Title"));

        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(["true audio.tta"], _probe.Probed.Select(Path.GetFileName));
        var tracks = await ReadTracks();
        Assert.Equal("TTA Title", tracks["true audio.tta"][FieldCode.Title].Text);
        Assert.Equal(44100d, tracks["true audio.tta"][FieldCode.FileSampleRate].Number);
        Assert.InRange(tracks["true audio.tta"][FieldCode.FileDuration].Time!.Value, TimeSpan.FromSeconds(2.99), TimeSpan.FromSeconds(3.01));
        Assert.Equal("FLAC Title", tracks["lossless.flac"][FieldCode.Title].Text);
    }

    [Fact]
    public async Task A_file_whose_only_tag_is_one_kitara_does_not_read_takes_its_file_name_as_title()
    {
        // WavPack reads only its APEv2 tag (LT-25); TagLib# still finds the ID3v1 tag at its end.
        var path = TaggedMedia.Tone(_music, "id3 only.wv");
        using (var stream = new FileStream(path, FileMode.Append))
        {
            stream.Write(new TagLib.Id3v1.Tag { Title = "Ignored", Performers = ["Ignored Artist"] }.Render().Data);
        }

        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal("id3 only", (await ReadTracks())["id3 only.wv"][FieldCode.Title].Text);
    }

    [Fact]
    public async Task A_type_kitara_cannot_play_is_added_with_its_tag_and_no_properties()
    {
        // An OptimFROG-like file (header, filler, APEv2 tag): FFmpeg cannot probe OptimFROG.
        var path = Path.Combine(_music, "frog.ofr");
        File.WriteAllBytes(path, [.. "OFR "u8, .. new byte[30_000]]);
        TaggedMedia.Edit(path, file =>
            ((TagLib.Ape.Tag)file.GetTag(TagLib.TagTypes.Ape, create: true)).SetValue("Artist", "Frog Artist"));

        var summary = await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Added);
        Assert.Equal(["frog.ofr"], _probe.Probed.Select(Path.GetFileName));
        var track = (await ReadTracks())["frog.ofr"];
        Assert.Equal("Frog Artist", track[FieldCode.Artist].Text);
        Assert.True(track[FieldCode.Title].IsEmpty); // the file has a tag: no title from the file name
        Assert.True(track[FieldCode.FileSampleRate].IsEmpty);
        Assert.True(track[FieldCode.FileDuration].IsEmpty);
    }

    private async Task<Dictionary<string, Dictionary<FieldCode, FieldValue>>> ReadTracks()
    {
        var list = await _library.ReadTrackListAsync(new TrackListQuery(Fields), TestContext.Current.CancellationToken);
        return Enumerable.Range(0, list.Count).ToDictionary(
            row => Path.GetFileName(list.Value(row, FieldCode.FilePath).Text!),
            row => Fields.ToDictionary(field => field, field => list.Value(row, field)));
    }

    /// <summary>Audio's FFmpeg probe, recording the files it was asked about.</summary>
    private sealed class RecordingProbe : IAudioProbe
    {
        private readonly FFmpegAudioProbe _inner = new();
        private readonly ConcurrentQueue<string> _probed = new();

        public IReadOnlyList<string> Probed => [.. _probed];

        public AudioProperties? Probe(string path)
        {
            _probed.Enqueue(path);
            return _inner.Probe(path);
        }
    }
}
