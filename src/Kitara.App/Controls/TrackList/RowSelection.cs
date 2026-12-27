namespace Kitara.App.Controls.TrackList;

/// <summary>
/// The selected rows of a list, each known by its key (its <b>Track</b> in the track list): a set of
/// keys plus a "select all" flag, so selecting everything is one step at any size. With the flag set,
/// the set holds the keys taken out of the selection. Kept by key, so it survives a re-read or re-sort
/// of the rows. UI-thread-only.
/// </summary>
internal sealed class RowSelection<TKey>
    where TKey : struct
{
    private HashSet<TKey> keys = [];
    private bool all;

    /// <summary>Whether <paramref name="key"/> is selected.</summary>
    public bool Contains(TKey key) => all != keys.Contains(key);

    /// <summary>Whether every row is selected, with none taken out.</summary>
    public bool IsAll => all && keys.Count == 0;

    /// <summary>Whether nothing is selected.</summary>
    public bool IsEmpty => !all && keys.Count == 0;

    /// <summary>A selection of the same rows that later changes to this one do not touch.</summary>
    public RowSelection<TKey> Copy() => new() { all = all, keys = [.. keys] };

    /// <summary>Selects <paramref name="key"/> alone.</summary>
    public void SelectOnly(TKey key)
    {
        all = false;
        keys.Clear();
        keys.Add(key);
    }

    /// <summary>Adds <paramref name="key"/> to the selection or takes it out.</summary>
    public void Toggle(TKey key)
    {
        if (!keys.Add(key)) keys.Remove(key);
    }

    /// <summary>
    /// Selects <paramref name="range"/> (a Shift-click or Shift+key range): in place of the
    /// selection, or, with <paramref name="add"/>, as well as it.
    /// </summary>
    public void SelectRange(IEnumerable<TKey> range, bool add)
    {
        if (!add) Clear();
        foreach (var key in range)
        {
            if (all) keys.Remove(key);
            else keys.Add(key);
        }
    }

    /// <summary>Selects every row, whatever the list holds now or later.</summary>
    public void SelectAll()
    {
        all = true;
        keys.Clear();
    }

    /// <summary>After <see cref="SelectAll"/>: has only those of <paramref name="rows"/> selected that are now, not what the list holds later.</summary>
    public void Settle(IEnumerable<TKey> rows)
    {
        if (!all) return;
        keys = [.. rows.Where(Contains)];
        all = false;
    }

    /// <summary>Selects nothing.</summary>
    public void Clear()
    {
        all = false;
        keys.Clear();
    }
}
