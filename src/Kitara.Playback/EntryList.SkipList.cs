namespace Kitara.Playback;

// The Skip list: Entries that stay in the list, but do not play unless the user starts them there.
internal sealed partial class EntryList
{
    private HashSet<EntryId> _skipped = []; // replaced, never changed in place: snapshots hold it

    /// <summary>The Entries on the <b>Skip list</b>: all are in the list, none is queued. A new object after every change.</summary>
    public IReadOnlySet<EntryId> Skipped => _skipped;

    /// <summary>
    /// Puts each of <paramref name="ids"/> that is in the list on the <b>Skip list</b>, or takes it off.
    /// One that was queued is an ordinary Entry from then on.
    /// </summary>
    /// <returns>Whether any is in the list.</returns>
    public bool ToggleSkip(IReadOnlySet<EntryId> ids)
    {
        var toggled = _entries.Select(entry => entry.Id).Where(ids.Contains).ToHashSet();
        if (toggled.Count == 0) return false;
        RemoveFromQueue(toggled); // one that is skipped is not queued, so this is about the others
        _onceQueued.ExceptWith(toggled); // going back over it does not queue it again
        var now = _skipped.ToHashSet();
        now.SymmetricExceptWith(toggled);
        SetSkipped(now);
        return true;
    }

    /// <summary>Takes off the <b>Skip list</b> those that <paramref name="keeps"/> does not hold for.</summary>
    private void KeepSkipped(Func<EntryId, bool> keeps)
    {
        if (!_skipped.All(keeps)) SetSkipped([.. _skipped.Where(keeps)]);
    }

    private void SetSkipped(HashSet<EntryId> now)
    {
        _skipped = now;
        shuffle.Skipped = now;
    }

    private bool IsSkipped(Entry entry) => _skipped.Contains(entry.Id);

    /// <summary><paramref name="sequence"/> without the skipped Entries of now, but with <paramref name="started"/>, which the user starts, also if it is one.</summary>
    private IEnumerable<Entry> WithoutSkipped(IEnumerable<Entry> sequence, Entry? started = null)
    {
        var now = _skipped;
        return now.Count == 0 ? sequence : sequence.Where(entry => !now.Contains(entry.Id) || entry.Id == started?.Id);
    }
}
