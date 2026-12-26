using Kitara.Library;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>
/// Saves the <b>Now Playing list</b> in the <b>Library</b>, one write at a time: what changes while a
/// write runs is saved when it is done, only as it is then. A list that did not change is not
/// written again, only where playback is. A failed write is logged, and tried again with the next save.
/// </summary>
internal sealed partial class NowPlayingSaver(ILibrary library, ILogger logger)
{
    private readonly Lock _gate = new();
    private (IReadOnlyList<Entry> Entries, SavedPlayback Playback)? _wanted;
    private Task? _writing;

    // What the Library holds; used by one write at a time.
    private IReadOnlyList<Entry>? _savedEntries = [];
    private SavedPlayback _savedPlayback = SavedPlayback.None;

    /// <summary>Says what the Library already holds, before the first <see cref="Save"/>.</summary>
    /// <param name="entries">Null for a list to be replaced, whatever it is.</param>
    public void StartFrom(IReadOnlyList<Entry>? entries, SavedPlayback playback)
    {
        _savedEntries = entries;
        _savedPlayback = playback;
    }

    /// <summary>Saves the list and where playback is; returns at once.</summary>
    /// <param name="entries">The same object as before means the same list.</param>
    public void Save(IReadOnlyList<Entry> entries, SavedPlayback playback)
    {
        lock (_gate)
        {
            _wanted = (entries, playback);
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
            IReadOnlyList<Entry> entries;
            SavedPlayback playback;
            lock (_gate)
            {
                if (_wanted is not { } wanted)
                {
                    _writing = null;
                    return;
                }

                (entries, playback) = wanted;
                _wanted = null;
            }

            try
            {
                if (!ReferenceEquals(entries, _savedEntries))
                {
                    var saved = entries.Select(entry => new SavedEntry(entry.Track, entry.Path)).ToArray();
                    await library.SaveNowPlayingAsync(new SavedNowPlaying(saved, playback)).ConfigureAwait(false);
                }
                else if (playback != _savedPlayback)
                {
                    await library.SavePlaybackAsync(playback).ConfigureAwait(false);
                }

                _savedEntries = entries;
                _savedPlayback = playback;
            }
            catch (Exception ex)
            {
                LogNotSaved(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The Now Playing list could not be saved")]
    private static partial void LogNotSaved(ILogger logger, Exception exception);
}
