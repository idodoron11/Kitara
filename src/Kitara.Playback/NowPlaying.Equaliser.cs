using Kitara.Audio;
using Kitara.Fields;

namespace Kitara.Playback;

// Which curve each file has: the player asks the equaliser given with the file, on any thread.
public sealed partial class NowPlaying
{
    /// <summary>
    /// How long the next Entry waits for what the Library says about its curve. It is asked seconds before that Entry starts. A Library that takes
    /// longer must not leave a gap: the Entry then has its curve once it is known.
    /// </summary>
    internal static readonly TimeSpan LongestWaitForCurve = TimeSpan.FromMilliseconds(500);

    /// <summary>The equaliser of an Entry, from one start of it to the next.</summary>
    internal sealed class EntryEqualiser(NowPlaying nowPlaying) : IFileEqualiser
    {
        private readonly Lock _lock = new();
        private volatile TrackEqualiser _track = TrackEqualiser.None;
        private bool _isKnown; // whether anything was said about it yet

        public TrackEqualiser Track => _track;

        public EqualiserCurve? Curve => nowPlaying._equaliser?.CurveFor(_track);

        /// <summary>What is being read about it now; what was asked earlier is of no interest any more. Now Playing's thread only.</summary>
        public Task<FieldValues>? Reading { get; set; }

        /// <summary>Takes what the <b>Fields</b> say. A preset of its own that the user left, maybe before it was known, stays left while it is the same one.</summary>
        /// <returns>Whether that is something new.</returns>
        public bool Follow(FieldValues fields)
        {
            var said = TrackEqualiser.Of(fields);
            lock (_lock)
            {
                var before = _track;
                var isNew = said.Preset != before.Preset || !said.Genres.SequenceEqual(before.Genres);
                if (isNew) _track = said with { IsPresetLeft = before.IsPresetLeft && (said.Preset == before.Preset || !_isKnown) };
                _isKnown = true;
                return isNew;
            }
        }

        /// <summary>The curve that the user chose takes the place of its own preset, if it has one or that is still to be known.</summary>
        public void LeavePreset()
        {
            lock (_lock)
            {
                if (_track.Preset is not null || !_isKnown) _track = _track with { IsPresetLeft = true };
            }
        }
    }

    private volatile EqualiserChoice? _equaliser; // null while it is off
    private EntryEqualiser? _playingEqualiser; // of what was started or opened last; Now Playing's thread only
    private int _isLibraryChangeWaiting; // 1 while a change of the Library is still to be followed: many come during a Scan

    public TrackEqualiser? PlayingEqualiser => Current is { IsPlayingOrPaused: true, Equaliser: { } equaliser } ? equaliser.Track : null;

    public void SetEqualiser(EqualiserChoice? choice)
    {
        _equaliser = choice;
        _player.UpdateEqualiser();
    }

    public void UseChosenCurve()
    {
        Current.Equaliser?.LeavePreset();
        _player.UpdateEqualiser();
    }

    /// <summary>The equaliser of an Entry about to start, whose <paramref name="fields"/> are read.</summary>
    private EntryEqualiser EqualiserWith(FieldValues fields)
    {
        var equaliser = new EntryEqualiser(this);
        equaliser.Follow(fields);
        return equaliser;
    }

    /// <summary>The equaliser of <paramref name="next"/>, which is to follow the playing Entry.</summary>
    private EntryEqualiser EqualiserOfNext(Entry next)
    {
        var wasAsked = _mayOverlap?.Next == next.Id;
        if (wasAsked && _mayOverlap?.NextFields is { } fields) return EqualiserWith(fields);
        var equaliser = new EntryEqualiser(this);
        ReadCurve(equaliser, next, LongestWaitForCurve, isRetry: wasAsked);
        return equaliser;
    }

    /// <summary>
    /// Asks the Library again what it says about the curve of <paramref name="entry"/>. When it takes longer than <paramref name="patience"/>, or fails,
    /// the Entry keeps the curve it has, until the answer is there.
    /// </summary>
    /// <param name="isRetry">The same was asked just now and failed, which is logged already.</param>
    private void ReadCurve(EntryEqualiser equaliser, Entry entry, TimeSpan patience = default, bool isRetry = false)
    {
        var read = equaliser.Reading = ReadCurveFieldsAsync(entry);
        if (Task.WaitAny([read], patience) == 0) Try(Take);
        else read.ContinueWith(_ => TryEnqueue(Take), TaskScheduler.Default);

        void Take()
        {
            if (isRetry && read.Exception is not null) return;
            if (equaliser.Reading != read || !equaliser.Follow(read.GetAwaiter().GetResult())) return;
            _player.UpdateEqualiser();
            if (equaliser == _playingEqualiser) Publish();
        }
    }

    private async Task<FieldValues> ReadCurveFieldsAsync(Entry entry)
    {
        if (entry.Track is { } track && (await _library.ReadFieldsAsync([track], TrackEqualiser.Fields).ConfigureAwait(false)).TryGetValue(track, out var found)) return found;
        return entry.FileFields ?? await _library.ReadFileFieldsAsync(entry.Path).ConfigureAwait(false);
    }

    /// <summary>What the Fields of the playing and the next Entry say about a crossfade and about their curves may have changed.</summary>
    private void FollowLibrary()
    {
        Volatile.Write(ref _isLibraryChangeWaiting, 0); // a change from here on needs another read
        _mayOverlap = null;
        if (_playingEqualiser is { } playing && _playing?.Entry is { Track: not null } entry) ReadCurve(playing, entry);
        if (_next is { Entry.Track: not null } next) ReadCurve(next.Equaliser, next.Entry);
    }
}
