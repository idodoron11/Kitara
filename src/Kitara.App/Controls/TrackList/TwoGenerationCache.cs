namespace Kitara.App.Controls.TrackList;

/// <summary>
/// An approximate least-recently-used cache with no per-entry bookkeeping, so a hit costs a table lookup:
/// new entries go into the young table; when it is full the old table is dropped and the young one
/// becomes old; a hit in the old table moves the entry back to the young one. Holds at most twice
/// <c>generationSize</c> entries. Not thread-safe.
/// </summary>
internal sealed class TwoGenerationCache<TKey, TValue>(int generationSize)
    where TKey : notnull
{
    private Dictionary<TKey, TValue> young = [];
    private Dictionary<TKey, TValue> old = [];

    public int Count => young.Count + old.Count;

    public bool TryGet(TKey key, out TValue value)
    {
        if (young.TryGetValue(key, out value!)) return true;
        if (!old.Remove(key, out value!)) return false;
        Add(key, value);
        return true;
    }

    public void Add(TKey key, TValue value)
    {
        if (young.Count >= generationSize)
        {
            (old, young) = (young, old);
            young.Clear();
        }

        young[key] = value;
    }
}
