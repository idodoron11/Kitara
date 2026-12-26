using Avalonia.Threading;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.TrackList;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Playback;

namespace Kitara.App.Features.PlayingTracks;

/// <summary>What a row shows for an <b>Entry</b>.</summary>
/// <param name="Title">Its title; its file's name without one.</param>
public sealed record EntryText(string Title, string Artist, string Time);

/// <summary>
/// The texts of the <b>Entries</b> in view, read off the UI thread a block at a time as they come into
/// view, so a list of any length costs only what shows. A <b>Track</b>'s come from the <b>Library</b>
/// and are read again when it changes; the old ones show until then. A file's, also that of a Track
/// that left the Library, come from its tags. UI-thread-only; disposed by its creator.
/// </summary>
public sealed class EntryTexts : IDisposable
{
    private const int CacheGeneration = 2_000;

    private static readonly FieldCode[] Fields = [FieldCode.Title, FieldCode.Artist, FieldCode.FileDuration];
    private static readonly EntryText NotRead = new("", "", "");

    private readonly ILibrary _library;
    private readonly TwoGenerationCache<string, EntryText> _files = new(CacheGeneration);
    private readonly HashSet<TrackId> _gone = []; // Tracks the Library does not have
    private TwoGenerationCache<TrackId, EntryText> _tracks = new(CacheGeneration);
    private IReadOnlyList<Entry> _inView = [];
    private IReadOnlyList<Entry> _around = [];
    private bool _libraryChanged;
    private bool _reading;
    private bool _disposed;

    public EntryTexts(ILibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        _library = library;
        _library.Changed += OnLibraryChanged;
    }

    /// <summary>Raised after more texts were read, or read again.</summary>
    public event EventHandler? Changed;

    /// <summary>The text of <paramref name="entry"/> as far as it is known: blank for a <b>Track</b> not read yet, the file's name for a file.</summary>
    public EntryText Of(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Track is { } track && !_gone.Contains(track)) return _tracks.TryGet(track, out var known) ? known : NotRead;
        return _files.TryGet(entry.Path, out var read) ? read : TextOf(entry.FileFields ?? FieldValues.Empty, entry.Path);
    }

    /// <summary>
    /// Has the texts of the <b>Entries</b> read that are in view, and those of the <b>Tracks</b> around
    /// them, which soon may be. What was asked for before and is not in view any more is not read.
    /// </summary>
    public void Show(IReadOnlyList<Entry> inView, IReadOnlyList<Entry> around)
    {
        (_inView, _around) = (inView, around);
        Read();
    }

    public void Dispose()
    {
        _disposed = true;
        _library.Changed -= OnLibraryChanged;
    }

    // Raised on the Library's writer thread.
    private void OnLibraryChanged(object? sender, LibraryChange change) => Dispatcher.UIThread.Post(() =>
    {
        _libraryChanged = true;
        Read();
    });

    private async void Read()
    {
        if (_reading) return; // it goes on until nothing in view is missing
        _reading = true;
        try
        {
            while (!_disposed && await ReadNextAsync())
            {
                if (!_disposed) Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (_disposed || ex is ObjectDisposedException)
        {
            // The Library closed during the read: nothing is shown any more.
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>Reads all missing <b>Tracks</b> at once, or else one file, which may take long; false when nothing is missing.</summary>
    private async Task<bool> ReadNextAsync()
    {
        var again = _libraryChanged;
        _libraryChanged = false;
        var entries = _around.Where(entry => entry.Track is { } track && (again || (!_gone.Contains(track) && !_tracks.TryGet(track, out _))))
            .DistinctBy(entry => entry.Track).ToList();
        if (again || entries.Count > 0)
        {
            var found = await _library.ReadFieldsAsync([.. entries.Select(entry => entry.Track!.Value)], Fields);
            if (again)
            {
                _tracks = new(CacheGeneration);
                _gone.Clear();
            }

            foreach (var entry in entries)
            {
                var track = entry.Track!.Value;
                if (found.TryGetValue(track, out var fields)) _tracks.Add(track, TextOf(fields, entry.Path));
                else _gone.Add(track);
            }

            return true;
        }

        var file = _inView.FirstOrDefault(entry =>
            (entry.Track is not { } track || _gone.Contains(track)) && entry.FileFields is null && !_files.TryGet(entry.Path, out _));
        if (file is null) return false;
        _files.Add(file.Path, TextOf(await _library.ReadFileFieldsAsync(file.Path), file.Path));
        return true;
    }

    private static EntryText TextOf(FieldValues fields, string path) => new(
        fields[FieldCode.Title].Text ?? Path.GetFileName(path),
        ListValues.Display(fields.GetList(FieldCode.Artist).Select(value => value.Text)) ?? "",
        CellFormat.Text(FieldCode.FileDuration, fields[FieldCode.FileDuration]));
}
