namespace Kitara.Playback;

// How the random order follows the user's changes of the list.
internal sealed partial class ShuffleOrder
{
    /// <summary>The order at one moment, for <see cref="BringBack"/>.</summary>
    /// <param name="Place">The playing Entry's place in it; -1 when none plays.</param>
    public sealed record State(Entry[] Order, int Place);

    public State Now => new(Order, _place);

    /// <summary>The playing Entry, or the last that played when that one is not in the order; null without either.</summary>
    public Entry? Current => _place < 0 ? null : Order[_place];

    /// <summary>
    /// Takes Entries out of what played and what is still to play. When the current one is among them, the last that
    /// played before it is current then, but none of the <paramref name="queued"/>: such a one plays later, so playback is not at it.
    /// </summary>
    public void TakeOut(Func<Entry, bool> isTaken, IReadOnlySet<EntryId> queued)
    {
        Entry[] played = [.. Order.Take(_place + 1).Where(entry => !isTaken(entry))];
        while (played is [.., var last] && queued.Contains(last.Id)) played = played[..^1];
        Order = [.. played, .. Order.Skip(_place + 1).Where(entry => !isTaken(entry))];
        _place = played.Length - 1;
        _nextRound = null;
        KeepToPlayOnce();
    }

    /// <summary>
    /// Has what is still to play hold no Entry twice, nor the current one. An edit can leave that where a
    /// round meets the one before, as each holds all: without the first of a round, the last of the one before is current.
    /// </summary>
    private void KeepToPlayOnce()
    {
        var current = Current?.Id;
        PlayNext([.. ToPlay.Where(entry => entry.Id != current).DistinctBy(entry => entry.Id)]);
    }

    /// <summary>Has exactly <paramref name="entries"/> still to play, in their order.</summary>
    public void PlayNext(Entry[] entries) => Order = [.. Order[..(_place + 1)], .. entries];

    /// <summary>
    /// Takes the Entries of <paramref name="listBefore"/>, which is the list again: those that come back go
    /// where they were in <paramref name="before"/>, played or still to play; the others keep the order they have.
    /// </summary>
    /// <param name="listNow">The list that is replaced.</param>
    /// <param name="queued">The <b>Queued entries</b>, which the order leaves out.</param>
    /// <param name="playing">The playing Entry if it is in the list again.</param>
    public void BringBack(State before, IReadOnlyList<Entry> listNow, IReadOnlyList<Entry> listBefore, IReadOnlyList<Entry> queued, Entry? playing)
    {
        var stays = listBefore.Select(entry => entry.Id).ToHashSet();
        var comesBack = stays.Except(listNow.Select(entry => entry.Id)).ToHashSet();
        var played = Merge(before.Order[..(before.Place + 1)], Order[..(_place + 1)]);
        var toPlay = Merge(before.Order[(before.Place + 1)..], Order[(_place + 1)..]);

        // Those that were queued then are in neither.
        var known = played.Concat(toPlay).Concat(queued).Select(entry => entry.Id).ToHashSet();
        Order = [.. played, .. toPlay, .. listBefore.Where(entry => comesBack.Contains(entry.Id) && !known.Contains(entry.Id))];
        _place = playing is null ? played.Count - 1 : played.FindLastIndex(entry => entry.Id == playing.Id);
        _nextRound = null;
        KeepToPlayOnce();

        // Each that comes back goes behind the one it was behind then, as far as that is still there.
        List<Entry> Merge(Entry[] then, Entry[] now)
        {
            var there = now.Select(entry => entry.Id).Where(stays.Contains).ToHashSet();
            List<Entry> merged = [];
            var behind = new Dictionary<EntryId, List<Entry>>();
            var last = merged;
            foreach (var entry in then)
            {
                if (there.Contains(entry.Id)) last = behind.TryGetValue(entry.Id, out var found) ? found : behind[entry.Id] = [];
                else if (comesBack.Contains(entry.Id)) last.Add(entry);
            }

            foreach (var entry in now)
            {
                if (!stays.Contains(entry.Id)) continue;
                merged.Add(entry);
                if (behind.Remove(entry.Id, out var followers)) merged.AddRange(followers);
            }

            return merged;
        }
    }
}
