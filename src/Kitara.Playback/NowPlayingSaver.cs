using Kitara.Library;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>
/// Saves the <b>Now Playing list</b> in the <b>Library</b>, one write at a time: what changes while a
/// write runs is saved when it is done, only as it is then. A list that did not change is not
/// written again, only its <b>Queued entries</b> and its <b>Skip list</b> if they did, and where playback
/// is; from one that only lost <b>Entries</b> those are removed. A failed write is logged, and tried again with the next save.
/// </summary>
internal sealed partial class NowPlayingSaver(ILibrary library, ILogger logger)
{
    private readonly Lock _gate = new();
    private (IReadOnlyList<Entry> Entries, IReadOnlyList<Entry> Queued, IReadOnlySet<EntryId> Skipped, SavedPlayback Playback)? _wanted;
    private Task? _writing;

    // What the Library holds; used by one write at a time.
    private IReadOnlyList<Entry>? _savedEntries = [];
    private IReadOnlyList<Entry> _savedQueued = [];
    private IReadOnlySet<EntryId>? _savedSkipped;
    private SavedPlayback _savedPlayback = SavedPlayback.None;

    /// <summary>Says what the Library already holds, before the first <see cref="Save"/>.</summary>
    /// <param name="entries">Null for a list to be replaced, whatever it is.</param>
    public void StartFrom(IReadOnlyList<Entry>? entries, IReadOnlyList<Entry> queued, IReadOnlySet<EntryId> skipped, SavedPlayback playback)
    {
        _savedEntries = entries;
        _savedQueued = queued;
        _savedSkipped = skipped;
        _savedPlayback = playback;
    }

    /// <summary>Saves the list, its <b>Queued entries</b>, its <b>Skip list</b> and where playback is; returns at once.</summary>
    /// <param name="entries">The same object as before means the same list.</param>
    /// <param name="queued">In the order they play; the same object as before means the same ones.</param>
    /// <param name="skipped">The same object as before means the same ones.</param>
    public void Save(IReadOnlyList<Entry> entries, IReadOnlyList<Entry> queued, IReadOnlySet<EntryId> skipped, SavedPlayback playback)
    {
        lock (_gate)
        {
            _wanted = (entries, queued, skipped, playback);
            _writing ??= Task.Run(WriteAsync);
        }
    }

    /// <summary>Waits until everything given to <see cref="Save"/> is written, or failed to be.</summary>
    public void WaitUntilSaved()
    {
        Task? writing;
        lock (_gate) writing = _writing;
        writing?.Wait();
    }

    private async Task WriteAsync()
    {
        while (true)
        {
            IReadOnlyList<Entry> entries, queued;
            IReadOnlySet<EntryId> skipped;
            SavedPlayback playback;
            lock (_gate)
            {
                if (_wanted is not { } wanted)
                {
                    _writing = null;
                    return;
                }

                (entries, queued, skipped, playback) = wanted;
                _wanted = null;
            }

            try
            {
                if (_savedEntries is not null && !ReferenceEquals(entries, _savedEntries) && FindRemoved(_savedEntries, entries) is { } removed)
                {
                    await library.SaveRemovedAsync(removed, PlacesOf(queued, entries), PlacesOf(skipped, entries), playback).ConfigureAwait(false);
                }
                else if (!ReferenceEquals(entries, _savedEntries))
                {
                    var saved = entries.Select(entry => new SavedEntry(entry.Track, entry.Path)).ToArray();
                    await library.SaveNowPlayingAsync(new SavedNowPlaying(saved, playback) { Queued = PlacesOf(queued, entries), Skipped = PlacesOf(skipped, entries) }).ConfigureAwait(false);
                }
                else if (!ReferenceEquals(queued, _savedQueued) || !ReferenceEquals(skipped, _savedSkipped))
                {
                    if (!ReferenceEquals(skipped, _savedSkipped)) await library.SaveSkippedAsync(PlacesOf(skipped, entries), playback).ConfigureAwait(false);
                    if (!ReferenceEquals(queued, _savedQueued)) await library.SaveQueuedAsync(PlacesOf(queued, entries), playback).ConfigureAwait(false);
                }
                else if (playback != _savedPlayback)
                {
                    await library.SavePlaybackAsync(playback).ConfigureAwait(false);
                }

                _savedEntries = entries;
                _savedQueued = queued;
                _savedSkipped = skipped;
                _savedPlayback = playback;
            }
            catch (Exception ex)
            {
                LogNotSaved(logger, ex);
            }
        }
    }

    /// <summary>The places in <paramref name="before"/> of the Entries that <paramref name="now"/> lacks; null when it differs in another way, or lacks most of them.</summary>
    private static List<int>? FindRemoved(IReadOnlyList<Entry> before, IReadOnlyList<Entry> now)
    {
        var count = before.Count - now.Count;
        if (count <= 0 || count > now.Count) return null;
        var removed = new List<int>(count);
        for (var place = 0; place < before.Count; place++)
        {
            var kept = place - removed.Count;
            if (kept < now.Count && ReferenceEquals(before[place], now[kept])) continue;
            if (removed.Count == count) return null;
            removed.Add(place);
        }

        return removed;
    }

    private static int[] PlacesOf(IReadOnlyList<Entry> queued, IReadOnlyList<Entry> entries)
    {
        if (queued.Count == 0) return [];
        var places = new Dictionary<EntryId, int>(entries.Count);
        for (var i = 0; i < entries.Count; i++) places[entries[i].Id] = i;
        return [.. queued.Select(entry => places[entry.Id])];
    }

    private static int[] PlacesOf(IReadOnlySet<EntryId> skipped, IReadOnlyList<Entry> entries) =>
        skipped.Count == 0 ? [] : [.. Enumerable.Range(0, entries.Count).Where(place => skipped.Contains(entries[place].Id))];

    [LoggerMessage(Level = LogLevel.Error, Message = "The Now Playing list could not be saved")]
    private static partial void LogNotSaved(ILogger logger, Exception exception);
}
