using System.Diagnostics.CodeAnalysis;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>What <see cref="NowPlaying"/> does with the list saved in the last session, which it reads as it starts.</summary>
public enum StartUpMode
{
    /// <summary>The list comes back, with its playing <b>Entry</b> stopped at its start.</summary>
    DoNothing,

    /// <summary>The playing Entry opens paused where it was.</summary>
    ResumePosition,

    /// <summary>The playing Entry goes on where it was: playing if it played then, else paused.</summary>
    ResumePlayback,

    /// <summary>The list starts empty; the saved one is deleted.</summary>
    ClearList,
}

/// <summary>The identity of an <b>Entry</b> in the <b>Now Playing list</b>: it tells two Entries of the same <b>Track</b> apart, and is never reused while Kitara runs.</summary>
public readonly record struct EntryId(long Value);

/// <summary>One place in the <b>Now Playing list</b>. Immutable, so list snapshots share it.</summary>
/// <param name="Id">Its identity in the list.</param>
/// <param name="Track">The <b>Track</b> it holds; null for a file outside the <b>Library</b>.</param>
/// <param name="Path">The file it plays.</param>
/// <param name="FileFields">
/// The <b>Fields</b> of a file outside the Library, read from its tags when it was added; null for a
/// Track, whose Fields the Library holds, and for a file that came back from the last session.
/// </param>
public sealed record Entry(EntryId Id, TrackId? Track, string Path, FieldValues? FileFields = null);

/// <summary>The <b>Entry</b> that plays, with the <b>Fields</b> to show for it.</summary>
/// <param name="Fields">Its <see cref="NowPlaying.DisplayFields"/>, and maybe more; empty when nothing could be read.</param>
public sealed record PlayingEntry(Entry Entry, FieldValues Fields);

/// <summary>What plays when a <b>Track</b> or the whole <b>Now Playing list</b> ends.</summary>
public enum RepeatMode
{
    /// <summary>The next <b>Entry</b>; playback stops at the end of the list.</summary>
    Off,

    /// <summary>The next Entry; the first one follows the last.</summary>
    All,

    /// <summary>The same Entry again. Next and Previous still move.</summary>
    One,
}

/// <summary>What the user did to the <b>Now Playing list</b>.</summary>
public enum ListChangeKind
{
    /// <summary>Added <b>Entries</b>.</summary>
    Add,

    /// <summary>Moved Entries.</summary>
    Move,

    /// <summary>Removed Entries.</summary>
    Remove,

    /// <summary>Put another list in its place, or cleared what came before an Entry.</summary>
    Replace,

    /// <summary>Removed every Entry.</summary>
    Clear,
}

/// <summary>A change of the <b>Now Playing list</b> that can be undone.</summary>
/// <param name="Count">How many <b>Entries</b> were added, moved or removed, or are in the list that took the place of another.</param>
public sealed record ListChange(ListChangeKind Kind, int Count);

/// <summary>An immutable picture of the <b>Now Playing list</b> and what plays from it at one moment.</summary>
/// <param name="Entries">The list, in order. The same object until the list changes.</param>
/// <param name="Playing">The playing <b>Entry</b> (also while paused, stopped or after it failed); null when there is none.
/// It is not in the list when the user took it out while it plays, until it ends or stops.</param>
/// <param name="Next">
/// The Entry that starts by itself when the playing one ends, or the one Play starts when none plays; null when playback stops there.
/// One the user selected (<see cref="INowPlaying.FollowCursor"/>) may join the list only as it starts.
/// </param>
/// <param name="State">What playback is doing; <see cref="PlayerState.NoFile"/> without a playing Entry.</param>
/// <param name="Duration">The playing Entry's length; zero when unknown.</param>
/// <param name="Position">Where playback is in it.</param>
/// <param name="LastError">Why the playing Entry cannot play, until an Entry plays; else null.</param>
public sealed record NowPlayingSnapshot(
    IReadOnlyList<Entry> Entries,
    PlayingEntry? Playing,
    Entry? Next,
    PlayerState State,
    TimeSpan Duration,
    TimeSpan Position,
    PlayerError? LastError)
{
    /// <summary>The <b>Queued entries</b>, in the order they play. The same object until they change.</summary>
    public IReadOnlyList<Entry> Queued { get; init; } = [];

    /// <summary>The Entries of the list that are on the <b>Skip list</b>. The same object until they change.</summary>
    public IReadOnlySet<EntryId> Skipped { get; init; } = EmptySkipList;

    /// <summary>
    /// The first <see cref="NowPlaying.UpcomingLimit"/> <b>Upcoming entries</b>, in the order they play.
    /// They do not wrap with <see cref="RepeatMode.All"/>. The same object until they change.
    /// </summary>
    public IReadOnlyList<Entry> Upcoming { get; init; } = [];

    private static readonly IReadOnlySet<EntryId> EmptySkipList = new HashSet<EntryId>();

    public static NowPlayingSnapshot Empty { get; } = new([], null, null, PlayerState.NoFile, TimeSpan.Zero, TimeSpan.Zero, null);

    /// <summary>
    /// Why the last <b>Entry</b> passed over on the way here could not play, until the next start;
    /// null when none was.
    /// </summary>
    public PlayerError? PassedOver { get; init; }

    /// <summary>
    /// The name of the chosen output device (<see cref="INowPlaying.SetOutputDevice"/>) when it was not there as playback started, so that the default
    /// one plays. It stays until playback stops, also while paused; null when what is chosen plays.
    /// </summary>
    public string? MissingDevice { get; init; }

    /// <summary>
    /// Set when the chosen output device could not be opened exclusively, so that it plays in shared mode. It stays until playback stops, also while paused; null
    /// when it plays as chosen.
    /// </summary>
    public SharedFallback? SharedFallback { get; init; }

    /// <summary>Why playback is paused without an output, for as long as it stays paused or until another output device is chosen; else null. Each time is another object.</summary>
    public OutputLoss? OutputLoss { get; init; }

    /// <summary>As <see cref="PlayerSnapshot.OutputChoice"/>.</summary>
    public int OutputChoice { get; init; }

    /// <summary>What plays when the playing Entry or the list ends.</summary>
    public RepeatMode Repeat { get; init; }

    /// <summary>
    /// The Entries play in random order; the list keeps its own. Queued entries still play first, in
    /// their order.
    /// </summary>
    public bool IsShuffled { get; init; }

    /// <summary>The Entry at whose end playback stops: the playing one, or a chosen other; null when none is set.</summary>
    public EntryId? StopAfter { get; init; }

    /// <summary>The user's last change of the list, which <see cref="INowPlaying.Undo"/> takes back; null when there is none.</summary>
    public ListChange? LastChange { get; init; }

    /// <summary>The equaliser of what plays or is paused.</summary>
    internal NowPlaying.EntryEqualiser? Equaliser { get; init; }

    /// <summary>There is a playing Entry that plays, is paused, or can start again (not one that failed).</summary>
    [MemberNotNullWhen(true, nameof(Playing))]
    public bool HasPlayableEntry => Playing is not null && LastError is null;

    /// <summary>Whether <see cref="INowPlaying.Play"/> has an Entry to try: the playing one, also after it failed, or one to start with.</summary>
    public bool CanPlay => Playing is not null || Next is not null;

    /// <summary>Playing or paused.</summary>
    public bool IsPlayingOrPaused => State is PlayerState.Playing or PlayerState.Paused;
}

/// <summary>How an <b>Entry</b> that follows by itself overlaps the end of the one before. With <see cref="WhenSkipping"/>, also how one that the user starts overlaps the one that plays.</summary>
/// <param name="Period">How long the old one takes to fall silent, at its end or from the skip on.</param>
/// <param name="FadeIn">How long the new one takes to full level.</param>
/// <param name="ExceptAlbums">Consecutive <b>Tracks</b> of an album join without a gap instead, when one follows the other by itself.</param>
/// <param name="WhenSkipping">An Entry that the user starts overlaps the one that plays; else that one falls silent first.</param>
public sealed record CrossfadeSettings(TimeSpan Period, TimeSpan FadeIn, bool ExceptAlbums, bool WhenSkipping);
