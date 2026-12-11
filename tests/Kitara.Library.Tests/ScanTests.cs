using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// A <b>Scan</b> of a large folder: progress, cancel, the summary, the re-scan rules and which
/// files it takes. Real SQLite, real files; the Tags module is real except where a test needs to
/// see which files the Library reads.
/// </summary>
public sealed class ScanTests : IDisposable
{
    private static readonly FieldCode[] ListFields = [FieldCode.Title, FieldCode.FilePath, FieldCode.FileDateAdded];

    private readonly string _root = TestMedia.TempFolder();
    private readonly string _libraryFolder;
    private readonly string _music;
    private readonly RecordingTagReader _reader = new(new TagReader());
    private readonly ListLogger<SqliteLibrary> _log = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
    private SqliteLibrary? _library;

    public ScanTests()
    {
        _libraryFolder = Path.Combine(_root, "library");
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
    }

    private SqliteLibrary Library => _library ??= SqliteLibrary.Open(_libraryFolder, _reader, _log, _clock);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _library?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Progress_events_report_n_of_m_and_the_tracks_added_so_far()
    {
        Track("a.mp3", "A");
        Track("b.mp3", "B");
        Track("c.mp3", "C");
        Junk("broken.mp3", 40 * 1024);
        var events = new List<ScanProgress>();
        Library.ScanProgressed += (_, progress) => { lock (events) events.Add(progress); };

        var summary = await Library.ScanAsync([_music], Token);

        lock (events)
        {
            Assert.Equal(new ScanProgress(0, 4, 0), events[0]);
            Assert.Equal(new ScanProgress(4, 4, 3), events[^1]);
            Assert.All(events, e => Assert.Equal(4, e.Total));
            Assert.Equal(Enumerable.Range(0, 5), events.Select(e => e.Scanned).Distinct());
            Assert.Equal(events.Select(e => e.Added).Order(), events.Select(e => e.Added));
        }

        Assert.Equal(new ScanSummary(3, 0, 1), summary);
    }

    [Fact]
    public async Task Cancelling_mid_scan_keeps_the_tracks_already_read_and_reads_no_more()
    {
        Track("000.mp3", "Zero");
        for (var i = 1; i < 250; i++) File.Copy(Path.Combine(_music, "000.mp3"), Path.Combine(_music, $"{i:000}.mp3"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _reader.OnRead = count => { if (count == 130) cancel.Cancel(); };

        var summary = await Library.ScanAsync([_music], cancel.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal(130, summary.Added);
        Assert.Equal(130, _reader.Paths.Count);
        Assert.Equal(130, (await List()).Count);
    }

    [Fact]
    public async Task The_summary_counts_added_skipped_and_unreadable_files()
    {
        Track("a.mp3", "A");
        Track("b.mp3", "B");
        await Library.ScanAsync([_music], Token);
        Track("c.mp3", "C");
        Junk("broken.mp3", 40 * 1024);

        var summary = await Library.ScanAsync([_music], Token);

        Assert.Equal(new ScanSummary(Added: 1, Skipped: 2, Unreadable: 1), summary);
        Assert.False(summary.Cancelled);
    }

    [Fact]
    public async Task A_rescan_of_an_unchanged_tree_adds_nothing_and_reads_no_file()
    {
        Track("a.mp3", "A");
        Track("b.mp3", "B");
        await Library.ScanAsync([_music], Token);
        _reader.Paths.Clear();

        var summary = await Library.ScanAsync([_music], Token);

        Assert.Empty(_reader.Paths);
        Assert.Equal(new ScanSummary(Added: 0, Skipped: 2, Unreadable: 0), summary);
        Assert.Equal(2, (await List()).Count);
    }

    [Fact]
    public async Task Touching_one_files_modified_time_rereads_only_that_file()
    {
        Track("a.mp3", "A");
        var touched = Track("b.mp3", "B");
        Track("c.mp3", "C");
        await Library.ScanAsync([_music], Token);
        _reader.Paths.Clear();
        File.SetLastWriteTime(touched, File.GetLastWriteTime(touched).AddHours(1));

        var summary = await Library.ScanAsync([_music], Token);

        Assert.Equal([touched], _reader.Paths);
        Assert.Equal(new ScanSummary(Added: 0, Skipped: 2, Unreadable: 0, Updated: 1), summary);
        Assert.Equal(3, (await List()).Count);
    }

    [Fact]
    public async Task A_changed_file_gets_its_new_tags_while_its_date_added_survives()
    {
        var path = Track("song.mp3", "Old title");
        await Library.ScanAsync([_music], Token);
        var added = (await List()).Value(0, FieldCode.FileDateAdded).Date;
        _clock.Now = _clock.Now.AddDays(30);
        using (var file = TagLib.File.Create(path))
        {
            file.GetTag(TagLib.TagTypes.Id3v2, create: true).Title = "New title, a little longer";
            file.Save();
        }

        // The tag fits its padding (same size) and the stored modified time is to the second: as a
        // later edit would, move the modified time on.
        File.SetLastWriteTime(path, File.GetLastWriteTime(path).AddMinutes(5));
        var changes = new List<LibraryChange>();
        Library.Changed += (_, change) => { lock (changes) changes.Add(change); };
        await Library.ScanAsync([_music], Token);

        var list = await List();
        Assert.Equal(1, list.Count);
        Assert.Equal("New title, a little longer", list.Value(0, FieldCode.Title).Text);
        Assert.Equal(added, list.Value(0, FieldCode.FileDateAdded).Date);
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero).ToLocalTime().DateTime, added);
        lock (changes) Assert.Equal(1, changes.Sum(c => c.TracksUpdated));
    }

    [Fact]
    public async Task A_scan_takes_every_listed_extension_except_cda_and_asx_and_nothing_else()
    {
        var reader = new RecordingTagReader(new UnsupportedTagReader());
        using var library = SqliteLibrary.Open(_libraryFolder, reader, NullLogger<SqliteLibrary>.Instance);
        var listed = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", "supported-file-extensions.tsv"))
            .Skip(1)
            .Select(line => line.Split('\t')[0])
            .ToList();
        Assert.Contains(".cda", listed);
        Assert.Contains(".asx", listed);
        foreach (var extension in listed) Junk("file" + extension, 20 * 1024);
        foreach (var extension in new[] { ".mp4", ".mkv", ".avi", ".jpg", ".png", ".pdf", ".cue", ".m3u", ".m3u8", ".pls", ".txt", ".log" })
        {
            Junk("other" + extension, 40 * 1024);
        }

        var summary = await library.ScanAsync([_music], Token);

        Assert.Equal(
            listed.Except([".cda", ".asx"]).Order(StringComparer.Ordinal),
            reader.Paths.Select(Path.GetExtension).Order(StringComparer.Ordinal));
        Assert.Equal(listed.Count - 2, summary.Added);
    }

    [Fact]
    public async Task A_file_under_20_KB_is_skipped_and_one_of_exactly_20_KB_is_taken()
    {
        var reader = new RecordingTagReader(new UnsupportedTagReader());
        using var library = SqliteLibrary.Open(_libraryFolder, reader, NullLogger<SqliteLibrary>.Instance);
        Junk("small.mp3", (20 * 1024) - 1);
        var taken = Junk("exact.mp3", 20 * 1024);

        await library.ScanAsync([_music], Token);

        Assert.Equal([taken], reader.Paths);
    }

    [Fact]
    public async Task A_file_whose_reading_throws_is_counted_unreadable_and_logged_and_the_scan_goes_on()
    {
        Track("a.mp3", "A");
        var throwing = Track("b.mp3", "B");
        Track("c.mp3", "C");
        var reader = new ThrowingTagReader(new TagReader(), throwing);
        using var library = SqliteLibrary.Open(_libraryFolder, reader, _log);

        var summary = await library.ScanAsync([_music], Token);

        Assert.Equal(new ScanSummary(Added: 2, Skipped: 0, Unreadable: 1), summary);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(throwing, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_thrown_by_a_reader_is_not_taken_for_an_unreadable_file()
    {
        var throwing = Track("a.mp3", "A");
        var reader = new ThrowingTagReader(new TagReader(), throwing, new OperationCanceledException());
        using var library = SqliteLibrary.Open(_libraryFolder, reader, _log);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ScanAsync([_music], Token));
    }

    [Fact]
    public async Task An_unreadable_file_is_counted_logged_and_not_added()
    {
        var broken = Junk("broken.flac", 40 * 1024);

        var summary = await Library.ScanAsync([_music], Token);

        Assert.Equal(1, summary.Unreadable);
        Assert.Equal(0, summary.Added);
        Assert.Equal(0, (await List()).Count);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(broken, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dsd_files_are_added_although_they_do_not_play_yet()
    {
        // Decision 2: a file is added when its tags or properties can be read; DSD plays from milestone 19.
        TaggedMedia.Edit(DsdMedia.Dsf(_music, "a.dsf"), file => file.Tag<TagLib.Id3v2.Tag>(TagLib.TagTypes.Id3v2).Title = "DSF");
        DsdMedia.Dsdiff(_music, "b.dff", new TestTags(Title: "DSDIFF"));
        DsdMedia.Dsdiff(_music, "c.dsd", place: DsdMedia.Id3Place.None, diinTitle: "DSD by DIIN");

        var summary = await Library.ScanAsync([_music], Token);

        Assert.Equal(new ScanSummary(3, 0, 0), summary);
        var list = await List();
        Assert.Equal(["DSD by DIIN", "DSDIFF", "DSF"], Enumerable.Range(0, list.Count).Select(row => list.Value(row, FieldCode.Title).Text).Order());
    }

    [Fact]
    public async Task Each_track_gets_the_file_format_of_its_extension()
    {
        TaggedMedia.Tone(_music, "a.mp3");
        TaggedMedia.Tone(_music, "b.flac");
        DsdMedia.Dsf(_music, "c.dsf");

        await Library.ScanAsync([_music], Token);

        Assert.Equal(
            [("a.mp3", "1"), ("b.flac", "3"), ("c.dsf", "17")],
            await FileFormats());
    }

    [Fact]
    public async Task Every_scanned_extension_gets_the_codec_number_of_the_supported_file_list()
    {
        using var library = SqliteLibrary.Open(_libraryFolder, new UnsupportedTagReader(), NullLogger<SqliteLibrary>.Instance);
        var codecs = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", "supported-file-extensions.tsv"))
            .Skip(1)
            .Select(line => line.Split('\t'))
            .Where(columns => columns[0] is not ".cda" and not ".asx")
            .ToDictionary(columns => "file" + columns[0], columns => columns[2]);
        foreach (var name in codecs.Keys) Junk(name, 20 * 1024);

        await library.ScanAsync([_music], Token);

        Assert.Equal(
            codecs.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, (string?)c.Value)),
            await FileFormats(library));
    }

    [Fact]
    public async Task A_track_without_a_file_format_gets_one_when_its_file_is_read_again()
    {
        var path = Track("a.mp3", "A");
        await Library.ScanAsync([_music], Token);
        _library!.Dispose();
        _library = null;
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_libraryFolder, SqliteLibrary.DatabaseFileName)};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE track SET f{(int)FieldCode.FileFormat} = NULL"; // as a Track scanned before FileFormat was filled
            command.ExecuteNonQuery();
        }

        Assert.Equal([("a.mp3", (string?)null)], await FileFormats());
        File.SetLastWriteTime(path, File.GetLastWriteTime(path).AddMinutes(5));
        await Library.ScanAsync([_music], Token);

        Assert.Equal([("a.mp3", (string?)"1")], await FileFormats());
    }

    private Task<TrackList> List() => Library.ReadTrackListAsync(new TrackListQuery(ListFields), Token);

    /// <summary>(file name, FileFormat text) of every Track, by file name.</summary>
    private async Task<List<(string, string?)>> FileFormats(ILibrary? library = null)
    {
        var list = await (library ?? Library).ReadTrackListAsync(new TrackListQuery([FieldCode.FileName, FieldCode.FileFormat]), Token);
        return Enumerable.Range(0, list.Count)
            .Select(row => (list.Value(row, FieldCode.FileName).Text!, list.Value(row, FieldCode.FileFormat).Text))
            .OrderBy(entry => entry.Item1, StringComparer.Ordinal)
            .ToList();
    }

    private string Track(string name, string title) => TaggedMedia.Mp3(_music, name, new TestTags(Title: title));

    private string Junk(string name, int bytes)
    {
        var path = Path.Combine(_music, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    /// <summary>Records every path the Library reads, then reads it with the inner reader.</summary>
    private sealed class RecordingTagReader(ITagReader inner) : ITagReader
    {
        public List<string> Paths { get; } = [];

        /// <summary>Called with the number of reads so far, after each read.</summary>
        public Action<int>? OnRead { get; set; }

        public TagReadResult Read(string path)
        {
            int count;
            lock (Paths)
            {
                Paths.Add(path);
                count = Paths.Count;
            }

            var result = inner.Read(path);
            OnRead?.Invoke(count);
            return result;
        }
    }

    /// <summary>Throws reading one path (as TagLib# does on some malformed data); reads the rest with the inner reader.</summary>
    private sealed class ThrowingTagReader(ITagReader inner, string throwingPath, Exception? exception = null) : ITagReader
    {
        public TagReadResult Read(string path) =>
            path == throwingPath ? throw exception ?? new ArgumentOutOfRangeException(nameof(path)) : inner.Read(path);
    }

    /// <summary>Takes every file as a type with no tag support, so it is added untagged.</summary>
    private sealed class UnsupportedTagReader : ITagReader
    {
        public TagReadResult Read(string path) => TagReadResult.Unsupported("test");
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
