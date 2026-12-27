namespace Kitara.Playback;

// The user's changes of the list, and the undoing of the last.
public sealed partial class NowPlaying
{
    public void Remove(IReadOnlyCollection<EntryId> entries, bool inUpcoming = false) => Edit(entries, ids =>
    {
        var before = _list.Playing;
        var stopped = IsStopped;
        if (!_list.Remove(ids)) return;
        if (_list.Playing?.Id == before?.Id)
        {
            Publish();
        }
        else if (!stopped && _list.Following.Any())
        {
            _broken.Clear();
            StartFirstPlayable(_list.Following);
        }
        else
        {
            if (stopped && inUpcoming && _list.Upcoming.FirstOrDefault() is { } next)
            {
                _list.MoveTo(next);
                _playGoesOn = false;
            }
            else if (!stopped) _list.SetStopAfter(null);
            StopAtPlaying();
            Publish();
        }
    });

    public void Move(IReadOnlyCollection<EntryId> entries, EntryId? after, bool inUpcoming = false) => Edit(entries, ids =>
    {
        if (_list.Move(ids, after, inUpcoming)) Publish();
    });

    public void RemoveFromQueue(IReadOnlyCollection<EntryId> entries) => Edit(entries, ids =>
    {
        if (_list.RemoveFromQueue(ids)) Publish();
    });

    public void ToggleSkip(IReadOnlyCollection<EntryId> entries) => Edit(entries, ids =>
    {
        if (_list.ToggleSkip(ids)) Publish();
    });

    public void Clear() => TryPost(() =>
    {
        if (_list.Clear(playsOn: !IsStopped)) FollowEditedList();
    });

    public void ClearBefore(IReadOnlyCollection<EntryId> entries) => Edit(entries, ids =>
    {
        if (_list.ClearBefore(ids, playsOn: !IsStopped)) FollowEditedList();
    });

    public void Undo() => TryPost(() =>
    {
        if (_list.Undo(playsOn: !IsStopped)) FollowEditedList();
    });

    private void Edit(IReadOnlyCollection<EntryId> entries, Action<HashSet<EntryId>> edit)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var ids = entries.ToHashSet(); // the caller's may change
        TryPost(() => edit(ids));
    }

    /// <summary>The playing Entry plays, but the user took it out of the list.</summary>
    private bool IsPlayingRemoved => _list.Playing is not null && _list.PlayingIndex is null;

    /// <summary>After a change that lets the music go on: the playing Entry may be another of the same file now, or while stopped any other.</summary>
    private void FollowEditedList()
    {
        if (_list.Playing is { } playing && _playing is not null && !IsStopped) _playing = _playing with { Entry = playing };
        else if (_list.Playing?.Id != _playing?.Entry.Id) StopAtPlaying();
        Publish();
    }
}
