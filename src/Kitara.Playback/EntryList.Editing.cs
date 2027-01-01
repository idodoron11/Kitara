using Kitara.Library;

namespace Kitara.Playback;

// What the user changes in the list, and the undoing of the last change.
internal sealed partial class EntryList
{
    /// <summary>The list before the user changed it.</summary>
    /// <param name="Place">The Entry playback was at.</param>
    /// <param name="Outside">The playing Entry, if it was not in the list then either.</param>
    /// <param name="Shuffled">The random order then; null when it was off, or was made anew since.</param>
    /// <param name="Upcoming">For a move that changed what plays next: what would have played, in order.</param>
    private sealed record UndoStep(ListChange Change, Entry[] Entries, Entry? Place, Entry? Outside, Entry[] Queued, ShuffleOrder.State? Shuffled, Entry[]? Upcoming = null);

    private UndoStep? _undo;

    /// <summary>What <see cref="Undo"/> takes back; null when there is nothing.</summary>
    public ListChange? LastChange => _undo?.Change;

    /// <summary>Takes Entries out. The Entry before the playing one is the playing one then, if that was among them.</summary>
    /// <returns>Whether any was in the list.</returns>
    public bool Remove(IReadOnlySet<EntryId> ids)
    {
        var count = _entries.Count(entry => ids.Contains(entry.Id));
        if (count == 0) return false;
        Remember(ListChangeKind.Remove, count);
        TakeOut(entry => ids.Contains(entry.Id));
        return true;
    }

    /// <summary>Takes every Entry out.</summary>
    /// <param name="playsOn">The playing Entry stays the playing one, outside the list, until another plays.</param>
    /// <returns>Whether there was any.</returns>
    public bool Clear(bool playsOn)
    {
        if (_entries.Length == 0) return false;
        Remember(ListChangeKind.Clear, _entries.Length);
        TakeOut(_ => true, playsOn);
        return true;
    }

    /// <summary>Takes out all Entries before the first of <paramref name="ids"/> in the list.</summary>
    /// <param name="playsOn">As for <see cref="Clear"/>.</param>
    /// <returns>Whether there was any.</returns>
    public bool ClearBefore(IReadOnlySet<EntryId> ids, bool playsOn)
    {
        var first = Array.FindIndex(_entries, entry => ids.Contains(entry.Id));
        if (first <= 0) return false;
        Remember(ListChangeKind.Replace, _entries.Length - first);
        var before = _entries[..first].Select(entry => entry.Id).ToHashSet();
        TakeOut(entry => before.Contains(entry.Id), playsOn);
        return true;
    }

    /// <summary>Makes <b>Queued entries</b> ordinary ones, where they are in the list; when shuffled they play after all others.</summary>
    /// <returns>Whether any was queued.</returns>
    public bool RemoveFromQueue(IReadOnlySet<EntryId> ids)
    {
        Entry[] taken = [.. _queued.Where(entry => ids.Contains(entry.Id))];
        if (taken.Length == 0) return false;
        KeepQueued(entry => !ids.Contains(entry.Id));
        _onceQueued.ExceptWith(ids);
        if (IsShuffled) shuffle.Append(taken);
        return true;
    }

    /// <summary>
    /// Moves Entries, together and in the order they have, to after <paramref name="after"/>; null for the
    /// start. They play where they are put: one put among the <b>Queued entries</b> is queued too, and
    /// one taken from them behind an ordinary Entry is not any more. When shuffled the list has no say
    /// in what plays, so only moving <paramref name="inUpcoming"/> changes that.
    /// </summary>
    /// <param name="inUpcoming">Moves them in <see cref="Upcoming"/>, whose start is after the playing Entry; that one itself does not move.</param>
    /// <returns>Whether that changed anything.</returns>
    public bool Move(IReadOnlySet<EntryId> ids, EntryId? after, bool inUpcoming)
    {
        if (inUpcoming) return MoveUpcoming(ids.Where(id => id != Playing?.Id).ToHashSet(), after == Playing?.Id ? null : after);
        if (Moved(_entries, ids, after) is not { } moved) return false;

        // Queued entries elsewhere than right after the playing one do not play in list order anyway.
        var playsInOrder = !IsShuffled && _queued.Length > 0
            && WithoutSkipped(_entries.Skip(_playing + 1)).Take(_queued.Length).Select(entry => entry.Id).SequenceEqual(_queued.Select(entry => entry.Id));
        Remember(ListChangeKind.Move, _entries.Count(entry => ids.Contains(entry.Id)), playsInOrder ? [.. InOrder] : null);
        SetEntries(moved);
        if (playsInOrder) QueueIn([.. WithoutSkipped(_entries.Skip(_playing + 1))], ids);
        return true;
    }

    private bool MoveUpcoming(HashSet<EntryId> ids, EntryId? after)
    {
        Entry[] upcoming = [.. InOrder];
        if (Moved(upcoming, ids, after) is not { } moved) return false;
        Remember(ListChangeKind.Move, upcoming.Count(entry => ids.Contains(entry.Id)), upcoming);
        QueueIn([.. WithoutSkipped(moved)], ids);
        if (IsShuffled) shuffle.PlayNext([.. moved.ExceptBy(_queued.Select(entry => entry.Id), entry => entry.Id)]);
        else SetEntries(Moved(_entries, ids, after ?? Place?.Id) ?? _entries);
        return true;
    }

    /// <summary>
    /// Brings back the list as it was before the last change; a second time does nothing. The playing
    /// Entry stays. When the list does not hold it, the one with the same file is the playing one, else it
    /// plays on outside the list, which goes on from where it was. Entries that come back are not queued.
    /// </summary>
    /// <param name="playsOn">As for <see cref="Clear"/>.</param>
    /// <returns>Whether there was a change to undo.</returns>
    public bool Undo(bool playsOn)
    {
        if (_undo is not { } step) return false;
        _undo = null;

        var before = step.Entries.Select(entry => entry.Id).ToHashSet();
        bool IsBack(Entry? entry) => entry is not null && before.Contains(entry.Id);
        var current = Playing;
        var same = current is null || IsBack(current) ? current
            : current.Id == step.Outside?.Id ? null
            : PathKey.Comparer.Equals(step.Place?.Path, current.Path) ? step.Place
            : Array.FindLast(step.Entries, entry => PathKey.Comparer.Equals(entry.Path, current.Path));
        var stillToPlay = step.Upcoming is null ? [] : InOrder.ToArray();

        _outside = same is null && playsOn ? current : null;
        KeepQueued(entry => IsBack(entry) && entry.Id != same?.Id);
        // One still queued plays later, so playback is not at it.
        var waiting = _queued.Select(entry => entry.Id).ToHashSet();
        var place = same ?? _entries.Take(_playing + 1).Prepend(step.Place).LastOrDefault(entry => IsBack(entry) && !waiting.Contains(entry!.Id));
        if (IsShuffled)
        {
            if (step.Shuffled is { } shuffled) shuffle.BringBack(shuffled, _entries, step.Entries, _queued, IsBack(current) ? current : null);
            else shuffle.Begin(step.Entries, place, _queued);
            if (same is not null && shuffle.Current?.Id != same.Id) shuffle.JumpTo(same, forgetsPlayed: false);
            place = shuffle.Current;
        }

        _entries = step.Entries;
        KeepSkipped(before.Contains);
        _playing = place is null ? -1 : IndexOf(place);
        if (step.Upcoming is not null) PlayAsBefore(step, stillToPlay);
        ForgetStopAfterIfGone();
        return true;
    }

    /// <summary>Puts <paramref name="stillToPlay"/> back in the order, and with the queue, that a move changed.</summary>
    private void PlayAsBefore(UndoStep step, Entry[] stillToPlay)
    {
        var left = stillToPlay.Select(entry => entry.Id).ToHashSet();
        if (!IsShuffled) left.UnionWith(_entries.Skip(_playing + 1).Select(entry => entry.Id)); // the playing one may have been moved past them
        Entry[] queuedBefore = [.. step.Queued.Where(entry => left.Contains(entry.Id) && entry.Id != Playing?.Id && !IsSkipped(entry))];
        if (IsShuffled)
        {
            // What was not to play then was gone back over since, so it comes first.
            Entry[] order = [.. stillToPlay.ExceptBy(step.Upcoming!.Select(entry => entry.Id), entry => entry.Id), .. step.Upcoming!.Where(entry => left.Contains(entry.Id))];
            shuffle.PlayNext([.. order.ExceptBy(queuedBefore.Select(entry => entry.Id), entry => entry.Id)]);
        }

        SetQueue(queuedBefore, _ => false);
    }

    /// <summary>Keeps the list as it is now for <see cref="Undo"/>, in place of what it kept before.</summary>
    /// <param name="count">How many Entries the change is about.</param>
    private void Remember(ListChangeKind kind, int count, Entry[]? upcoming = null) =>
        _undo = new UndoStep(new ListChange(kind, count), _entries, Place, _outside, _queued, IsShuffled ? shuffle.Now : null, upcoming);

    /// <summary>The random order is made anew: undoing cannot bring back the one before.</summary>
    private void ForgetOrderBefore() => _undo = _undo is null ? null : _undo with { Shuffled = null, Upcoming = null };

    private void TakeOut(Func<Entry, bool> isTaken, bool playsOn = false)
    {
        if (playsOn && _outside is null && Place is { } current && isTaken(current)) _outside = current;
        KeepQueued(entry => !isTaken(entry));
        if (IsShuffled)
        {
            shuffle.TakeOut(isTaken, _queued.Select(entry => entry.Id).ToHashSet());
            _entries = [.. _entries.Where(entry => !isTaken(entry))];
            _playing = shuffle.Current is { } last ? IndexOf(last) : -1;
        }
        else
        {
            if (_playing >= 0 && isTaken(_entries[_playing]))
            {
                // One still queued plays later, so playback is not at it.
                var waiting = _queued.Select(entry => entry.Id).ToHashSet();
                while (_playing >= 0 && (isTaken(_entries[_playing]) || waiting.Contains(_entries[_playing].Id))) _playing--;
            }

            _playing -= _entries.Take(_playing).Count(isTaken);
            _entries = [.. _entries.Where(entry => !isTaken(entry))];
        }

        if (_skipped.Count > 0) KeepSkipped(_entries.Select(entry => entry.Id).ToHashSet().Contains);
        ForgetStopAfterIfGone();
    }

    /// <summary><paramref name="sequence"/> with the Entries of <paramref name="ids"/> together after <paramref name="after"/> (null: first); null when that changes nothing or cannot be.</summary>
    private static Entry[]? Moved(Entry[] sequence, IReadOnlySet<EntryId> ids, EntryId? after)
    {
        var at = after is null ? 0 : Array.FindIndex(sequence, entry => entry.Id == after) + 1;
        if (after is not null && at == 0) return null;
        bool Moves(Entry entry) => ids.Contains(entry.Id);
        bool Stays(Entry entry) => !Moves(entry);
        Entry[] moved = [.. sequence.Take(at).Where(Stays), .. sequence.Where(Moves), .. sequence.Skip(at).Where(Stays)];
        return moved.SequenceEqual(sequence, ReferenceEqualityComparer.Instance) ? null : moved;
    }

    /// <summary>Takes the same Entries in another order.</summary>
    private void SetEntries(Entry[] reordered)
    {
        var place = Place;
        _entries = reordered;
        _playing = place is null ? -1 : IndexOf(place);
    }

    /// <summary>
    /// Queues the start of <paramref name="sequence"/>, what plays next after <paramref name="moved"/> were
    /// moved in it: up to the last <b>Queued entry</b> that did not move, and those moved directly behind it.
    /// </summary>
    private void QueueIn(Entry[] sequence, IReadOnlySet<EntryId> moved)
    {
        var wasQueued = _queued.Select(entry => entry.Id).ToHashSet();
        var upToUnmoved = Array.FindLastIndex(sequence, entry => wasQueued.Contains(entry.Id) && !moved.Contains(entry.Id)) + 1;
        SetQueue([.. sequence.Take(upToUnmoved), .. sequence.Skip(upToUnmoved).TakeWhile(entry => wasQueued.Contains(entry.Id))], entry => moved.Contains(entry.Id));
    }

    /// <summary>Takes other <b>Queued entries</b>; those of before that are not among them were never queued.</summary>
    /// <param name="mayBeBetween">Those that count as queued since the playing Entry started when they are among such.</param>
    private void SetQueue(Entry[] now, Func<Entry, bool> mayBeBetween)
    {
        var sinceStart = _queued.Take(_queuedSinceStart).Select(entry => entry.Id).ToHashSet();
        Entry[] first = [.. now.TakeWhile(entry => sinceStart.Contains(entry.Id) || mayBeBetween(entry))];
        _queuedSinceStart = Array.FindLastIndex(first, entry => sinceStart.Contains(entry.Id)) + 1;
        _onceQueued.ExceptWith(_queued.Select(entry => entry.Id));
        _onceQueued.UnionWith(now.Select(entry => entry.Id));
        _queued = now;
    }

    private void KeepQueued(Func<Entry, bool> keeps)
    {
        Entry[] kept = [.. _queued.Where(keeps)];
        if (kept.Length == _queued.Length) return;
        _queuedSinceStart = _queued.Take(_queuedSinceStart).Count(keeps);
        _queued = kept;
    }

    private void ForgetStopAfterIfGone()
    {
        if (StopAfter is { } target && target.Id != Playing?.Id && IndexOf(target) < 0) StopAfter = null;
    }
}
