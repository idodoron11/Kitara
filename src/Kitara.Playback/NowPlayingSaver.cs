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
    private SavedState? _wanted;
    private Task? _writing;

    private SavedState? _saved; // what the Library holds; null when that is to be replaced, whatever it is; used by one write at a time

    /// <summary>Says what the Library already holds, before the first <see cref="Save"/>; null for a list to be replaced, whatever it is.</summary>
    public void StartFrom(SavedState? saved) => _saved = saved;

    /// <summary>Saves <paramref name="state"/>; returns at once.</summary>
    public void Save(SavedState state)
    {
        lock (_gate)
        {
            _wanted = state;
            _writing ??= Task.Run(WriteWantedAsync);
        }
    }

    /// <summary>Waits until everything given to <see cref="Save"/> is written, or failed to be.</summary>
    public void WaitUntilSaved()
    {
        Task? writing;
        lock (_gate) writing = _writing;
        writing?.Wait();
    }

    private async Task WriteWantedAsync()
    {
        while (true)
        {
            SavedState wanted;
            lock (_gate)
            {
                if (_wanted is null)
                {
                    _writing = null;
                    return;
                }

                wanted = _wanted;
                _wanted = null;
            }

            try
            {
                await WriteAsync(wanted, _saved).ConfigureAwait(false);
                _saved = wanted;
            }
            catch (Exception ex)
            {
                LogNotSaved(logger, ex);
            }
        }
    }

    /// <summary>Writes <paramref name="state"/> over <paramref name="saved"/>: only what differs.</summary>
    private async Task WriteAsync(SavedState state, SavedState? saved)
    {
        var (entries, queued, skipped, playback) = state;
        if (saved is null || !ReferenceEquals(entries, saved.Entries))
        {
            if (saved is not null && FindRemoved(saved.Entries, entries) is { } removed)
            {
                await library.SaveRemovedAsync(removed, PlacesOf(queued, entries), PlacesOf(skipped, entries), playback).ConfigureAwait(false);
                return;
            }

            var all = entries.Select(entry => new SavedEntry(entry.Track, entry.Path)).ToArray();
            await library.SaveNowPlayingAsync(new SavedNowPlaying(all, playback) { Queued = PlacesOf(queued, entries), Skipped = PlacesOf(skipped, entries) }).ConfigureAwait(false);
            return;
        }

        var isSkippedSaved = ReferenceEquals(skipped, saved.Skipped);
        var isQueuedSaved = ReferenceEquals(queued, saved.Queued);
        if (!isSkippedSaved) await library.SaveSkippedAsync(PlacesOf(skipped, entries), playback).ConfigureAwait(false);
        if (!isQueuedSaved) await library.SaveQueuedAsync(PlacesOf(queued, entries), playback).ConfigureAwait(false);
        if (isSkippedSaved && isQueuedSaved && playback != saved.Playback) await library.SavePlaybackAsync(playback).ConfigureAwait(false);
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
