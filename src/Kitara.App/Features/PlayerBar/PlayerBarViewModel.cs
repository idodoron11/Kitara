using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Volume;
using Kitara.App.Localisation;
using Kitara.Playback;

namespace Kitara.App.Features.PlayerBar;

/// <summary>
/// The player bar in its basic form: the playing <b>Entry</b>'s name, elapsed and total time, the progress bar
/// and the previous, play/pause, next, stop, seek, repeat and shuffle commands, and the volume. UI-thread-only (see <see cref="NowPlayingViewModel"/>).
/// </summary>
public sealed partial class PlayerBarViewModel : NowPlayingViewModel
{
    private TimeSpan _duration;
    private PlayingEntry? _named; // the Entry DisplayName was made for

    private readonly NowPlayingPreferences _preferences;

    public PlayerBarViewModel(INowPlaying nowPlaying, NowPlayingPreferences preferences, VolumeViewModel volume) : base(nowPlaying)
    {
        _preferences = preferences;
        Volume = volume;
        Apply(nowPlaying.Current);
    }

    /// <summary>What the volume button and its pop-up show and change; its creator disposes it.</summary>
    public VolumeViewModel Volume { get; }

    /// <summary>
    /// What plays, from the Entry's <b>Fields</b>: "Artist - Title", the Title alone without an
    /// Artist, the file's name (no folder) without a Title; empty with no playable Entry.
    /// </summary>
    [ObservableProperty]
    public partial string DisplayName { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand), nameof(SeekCommand))]
    public partial bool HasFile { get; private set; }

    /// <summary>Whether play/pause has something to act on: the playing Entry, or a list to start.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand))]
    public partial bool CanPlay { get; private set; }

    /// <summary>There is a playing <b>Entry</b> to move on from, also one that cannot play.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand), nameof(NextCommand))]
    public partial bool HasEntry { get; private set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; private set; }

    /// <summary>Where playback is, as m:ss (h:mm:ss from one hour); empty with no file.</summary>
    [ObservableProperty]
    public partial string ElapsedText { get; private set; } = "";

    /// <summary>The open file's duration, as m:ss (h:mm:ss from one hour); empty with no file.</summary>
    [ObservableProperty]
    public partial string TotalText { get; private set; } = "";

    /// <summary>The fraction of the track played, 0 to 1.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    /// <summary>What plays when the Track or the list ends.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatTip))]
    public partial RepeatMode Repeat { get; private set; }

    /// <summary>The Repeat button's tooltip: the mode now, then the two that follow.</summary>
    public string RepeatTip => Repeat switch
    {
        RepeatMode.All => Strings.RepeatAllTip,
        RepeatMode.One => Strings.RepeatOneTip,
        _ => Strings.RepeatOffTip,
    };

    /// <summary>The list plays in random order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShuffleTip))]
    public partial bool IsShuffled { get; private set; }

    /// <summary>The Shuffle button's tooltip: the state now, then the one that follows.</summary>
    public string ShuffleTip => IsShuffled ? Strings.ShuffleOnTip : Strings.ShuffleOffTip;

    /// <summary>Playback stops at the end of the playing Entry or of a chosen other.</summary>
    [ObservableProperty]
    public partial bool IsStopAfterSet { get; private set; }

    /// <summary>Goes on to the next Repeat mode: off, all, one, off.</summary>
    [RelayCommand]
    private void CycleRepeat() => _preferences.CycleRepeat();

    /// <summary>Turns shuffle on or off.</summary>
    [RelayCommand]
    private void ToggleShuffle() => _preferences.ToggleShuffle();

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private void PlayPause() => NowPlaying.TogglePlayPause();

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void Stop() => NowPlaying.Stop();

    /// <summary>Starts the Entry again or goes back to an earlier one; does nothing at the first.</summary>
    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void Previous() => NowPlaying.Previous();

    /// <summary>Starts the next Entry; does nothing when there is none.</summary>
    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void Next() => NowPlaying.Next();

    /// <summary>Seeks to a fraction (0 to 1) of the track.</summary>
    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void Seek(double fraction) =>
        NowPlaying.Seek(TimeSpan.FromTicks((long)(Math.Clamp(fraction, 0, 1) * _duration.Ticks)));

    private bool CanSeek(double fraction) => HasFile;

    /// <summary>
    /// Moves the position by <paramref name="by"/> (back when negative), stopping at the start; the
    /// player stops at the end. Does nothing with no file or while stopped.
    /// </summary>
    public void Skip(TimeSpan by)
    {
        if (!HasFile) return;
        var target = NowPlaying.Current.Position + by;
        NowPlaying.Seek(target < TimeSpan.Zero ? TimeSpan.Zero : target);
    }

    /// <summary>Formats a time as the player bar shows it: m:ss, or h:mm:ss from one hour (seconds truncated).</summary>
    public static string FormatTime(TimeSpan time)
    {
        var hours = (int)time.TotalHours;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    protected override void Apply(NowPlayingSnapshot snapshot)
    {
        var hasFile = snapshot.HasPlayableEntry;
        _duration = hasFile ? snapshot.Duration : TimeSpan.Zero;
        var named = snapshot.HasPlayableEntry ? snapshot.Playing : null;
        if (!ReferenceEquals(named, _named)) // most snapshots only move the position
        {
            _named = named;
            DisplayName = named is null ? "" : TrackName.Of(named.Fields, named.Entry.Path);
        }

        HasFile = hasFile;
        CanPlay = snapshot.CanPlay;
        HasEntry = snapshot.Playing is not null;
        IsPlaying = snapshot.State == PlayerState.Playing;
        Repeat = snapshot.Repeat;
        IsShuffled = snapshot.IsShuffled;
        IsStopAfterSet = snapshot.StopAfter is not null;
        ElapsedText = hasFile ? FormatTime(snapshot.Position) : "";
        TotalText = hasFile ? FormatTime(snapshot.Duration) : "";
        Progress = hasFile && _duration > TimeSpan.Zero
            ? Math.Clamp(snapshot.Position.Ticks / (double)_duration.Ticks, 0, 1)
            : 0;
    }
}
