using Kitara.Audio;
using Kitara.Fields;

namespace Kitara.Playback;

// The Entry that starts by itself when the playing one ends: the player has it ready before that.
public sealed partial class NowPlaying
{
    /// <summary>An Entry that the player was asked to have follow the playing one.</summary>
    private sealed class NextEntry(Follower follows, EntryEqualiser equaliser)
    {
        /// <summary>The Entry, after a change of the list maybe another one of the same file, and how it follows.</summary>
        public Follower Follows { get; set; } = follows;

        public Entry Entry => Follows.Entry;

        public EntryEqualiser Equaliser { get; } = equaliser;

        /// <summary>Kept from starting, until it is known to be still the one that follows.</summary>
        public bool IsHeld { get; set; }
    }

    /// <summary>The Entry that is to follow the playing one by itself.</summary>
    /// <param name="Crossfade">How it overlaps the playing one; null for not at all.</param>
    private sealed record Follower(Entry Entry, Crossfade? Crossfade)
    {
        /// <summary>For the player there is nothing between them.</summary>
        public bool IsSameAs(Follower? other) => other is not null && other.Entry.Path == Entry.Path && other.Crossfade == Crossfade;
    }

    // Used on Now Playing's thread only.
    private NextEntry? _next;
    private (EntryId Playing, EntryId Next, bool IsAllowed, FieldValues? NextFields)? _mayOverlap; // what the Fields of the two say, so they are read once (no NextFields when that failed); null once they or the settings may have changed
    private readonly Dictionary<EntryId, PlayerError> _cannotFollow = []; // those found out about since the playing Entry last came near its end or was resumed
    private bool _isNearEnd; // as near as the next Entry is prepared with the normal buffer
    private PlayingEntry? _endedAtJoin; // what played before the last Entry that started by itself in the player

    /// <summary>
    /// Has the player prepare the Entry that follows once the playing one is near its end, and makes sure,
    /// after whatever happened, that it is still the right one. Entries that cannot play are passed over.
    /// </summary>
    private void PrepareNext()
    {
        try
        {
            var follows = FindNext();
            if (_next is { IsHeld: false } && !_next.Follows.IsSameAs(follows))
            {
                HoldNext();
                follows = FindNext(); // it may have started before that
            }

            if (follows is null)
            {
                DiscardNext();
            }
            else if (_next is not { } next || next.Entry.Path != follows.Entry.Path)
            {
                // It takes the other's place in the player, which goes on with it also when the playing one has ended by now.
                _ = AskPlayerAsync(_next = new NextEntry(follows, EqualiserOfNext(follows.Entry)));
            }
            else
            {
                if (next.Entry.Track != follows.Entry.Track) ReadCurve(next.Equaliser, follows.Entry, LongestWaitForCurve); // only one of the two is known to the Library
                next.Follows = follows;
                if (!next.IsHeld || _queue.Count > 0) return; // what is asked already counts too: it comes to this again
                next.IsHeld = false;
                _player.LetNextStart(follows.Crossfade);
            }
        }
        catch (Exception ex)
        {
            LogCommandFailed(_logger, ex);
            Try(DiscardNext); // rather a gap than one that stays held, or is not the right one
        }
    }

    private async Task AskPlayerAsync(NextEntry next)
    {
        if (await _player.PrepareNextAsync(next.Entry.Path, next.Follows.Crossfade, next.Equaliser).ConfigureAwait(false) is not { } error) return;
        TryEnqueue(() =>
        {
            if (next != _next) return;
            _next = null;
            _cannotFollow[next.Entry.Id] = error;
        });
    }

    /// <summary>The Entry that is to follow the playing one by itself, as far as it is time to know it; null when none is.</summary>
    private Follower? FindNext()
    {
        if (_stopRequested || _isResumedPaused || !_playerState.IsPlayingOrPaused) return null;
        // Without a length the end can come at any time.
        var left = _playerState.Duration > TimeSpan.Zero ? _playerState.Duration - _playerState.Position : TimeSpan.Zero;
        var crossfade = _crossfade is { } on && CrossfadeRules.IsLongEnough(_playerState.Duration, on) ? on : null;
        // A disk that stalls for as long as the buffer lasts can do so before the next file was opened, unless that is as early.
        var lead = JoinLead + _readAhead;
        var overlap = crossfade?.Period ?? TimeSpan.Zero;
        var wasNearEnd = _isNearEnd;
        _isNearEnd = left <= JoinLead + overlap;
        if (_isNearEnd && !wasNearEnd) _cannotFollow.Clear(); // what could not be read so much sooner may be there by now: once more, then
        if (left > lead + overlap)
        {
            _cannotFollow.Clear(); // they may be there by the time it is
            return null;
        }

        // Sooner than that nobody asks here whether a file is there, as a share that is away can take long to say so. The player finds out, on a thread of its own.
        var files = new FileCheck(_disks);
        foreach (var entry in _list.AfterEnd)
        {
            if (_cannotFollow.ContainsKey(entry.Id)) continue;
            if (entry.Path == _next?.Entry.Path || (_mayOverlap is { } known && known.Next == entry.Id) || !_isNearEnd || files.FindError(entry.Path) is not { } error)
            {
                var overlaps = crossfade is not null && MayOverlap(entry, crossfade);
                if (left > lead && !overlaps) return null; // it is too early
                return new Follower(entry, overlaps ? new Crossfade(crossfade!.Period, crossfade.FadeIn) : null);
            }

            _cannotFollow[entry.Id] = error;
        }

        return null; // when the playing one ends they are all tried again
    }

    /// <summary>Whether <paramref name="next"/> may overlap the playing Entry when it follows that by itself; not when their Fields cannot be read.</summary>
    private bool MayOverlap(Entry next, CrossfadeSettings settings)
    {
        if (_playing?.Entry is not { } playing) return false;
        if (_mayOverlap is not { } known || known.Playing != playing.Id || known.Next != next.Id)
        {
            // Its curve is read with that, once for all.
            var read = Read(() => FieldsOf([playing, next], [.. CrossfadeRules.Fields, .. TrackEqualiser.Fields]), null);
            _mayOverlap = known = (playing.Id, next.Id, read is [var from, var to] && CrossfadeRules.Allow(settings, from, to), read?[1]);
        }

        return known.IsAllowed;
    }

    /// <summary>How <paramref name="next"/>, which the user starts, overlaps the playing Entry; null for not at all. What already plays is no other Track: it starts again as without a crossfade.</summary>
    private Crossfade? OverlapOfSkip(Entry next)
    {
        if (_crossfade is not { WhenSkipping: true } on || !IsPlaying || _playing?.Entry is not { } playing || playing.Path == next.Path) return null;
        var isAllowed = Read(() => FieldsOf([playing, next], CrossfadeRules.Fields) is [var from, var to] && CrossfadeRules.AllowSkip(on, from, to), false);
        return isAllowed ? new Crossfade(on.Period, on.FadeIn) : null;
    }

    /// <summary>Keeps the next Entry from starting until <see cref="PrepareNext"/> finds that nothing else waits in the queue. If it has started already, it is the playing one after this.</summary>
    private void HoldNext()
    {
        if (_next is not { } next) return;
        next.IsHeld = true;
        var player = Wait(_player.HoldNextAsync());
        if (player.JoinCount <= _playerState.JoinCount) return;
        // What else happened to it is still to come, as the player raised it.
        FollowJoin(next, player.IsPlayingOrPaused ? player with { } : player with { State = PlayerState.Playing, HasEnded = false, LastError = null });
    }

    /// <summary>Whether what a caller saw play has made way for the next Entry by itself, before the caller's command ran.</summary>
    private bool HasEndedAtJoin(PlayingEntry? asked) => asked is not null && ReferenceEquals(asked, _endedAtJoin);

    private void DiscardNext()
    {
        if (_next is { IsHeld: false }) HoldNext();
        if (_next is null) return;
        _next = null;
        _player.DiscardNext();
    }

    /// <summary>The player went on to the <paramref name="next"/> Entry by itself.</summary>
    private void FollowJoin(NextEntry next, PlayerSnapshot started)
    {
        _next = null;
        _endedAtJoin = _playing;
        _broken.Clear();
        _followFrom = started.OpenId;
        _playerState = started;
        _playingEqualiser = next.Equaliser;
        PlayerError? passedOver = null;
        var passed = 0;
        foreach (var entry in _list.AfterEnd)
        {
            if (!_cannotFollow.TryGetValue(entry.Id, out var error)) break;
            passed++;
            passedOver = error;
        }

        // What was asked about its curve before may have failed, or still be on its way; nothing is known when this fails too.
        var fields = ReadFieldsOf(next.Entry);
        if (fields is not null)
        {
            next.Equaliser.Reading = null;
            if (next.Equaliser.Follow(fields)) _player.UpdateEqualiser();
        }

        FollowStarted(next.Entry, fields ?? FieldValues.Empty, passed, passedOver);
    }
}
