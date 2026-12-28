using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Localisation;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Volume;

/// <summary>
/// The volume and mute, for whatever changes them: the player bar's button and pop-up, the mouse wheel and the
/// <b>Commands</b>. It keeps Now Playing at what the <b>Preferences</b> say. Mute is not one of them,
/// so Kitara never starts muted. UI-thread-only; its creator disposes it.
/// </summary>
public sealed partial class VolumeViewModel : ObservableObject, IDisposable
{
    /// <summary>How far one step up or down goes, in per cent; also for the slider's arrow keys.</summary>
    public const double StepPercent = 2;

    private const double Step = StepPercent / 100;

    private readonly INowPlaying _nowPlaying;
    private readonly ISettingsStore _settings;
    private readonly SettingsFollower _follower;

    public VolumeViewModel(INowPlaying nowPlaying, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        ArgumentNullException.ThrowIfNull(settings);
        _nowPlaying = nowPlaying;
        _settings = settings;
        _follower = new SettingsFollower(settings);
        _follower.Follow([VolumeSettings.Level, VolumeSettings.Logarithmic], Apply);
    }

    /// <summary>Silent, with the level kept for when mute is taken off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteTip))]
    public partial bool IsMuted { get; private set; }

    /// <summary>
    /// The volume heard, in whole per cent: 0 while muted, so the slider moves on from there as the
    /// steps do. Setting another value sets the volume and takes mute off. Setting the same one does
    /// nothing, as the slider repeats what it was given; so while muted, moving the slider to 0 keeps mute on.
    /// </summary>
    public int Percent
    {
        get => IsMuted ? 0 : (int)Math.Round(VolumeSettings.LevelIn(_settings) * 100);
        set
        {
            if (value != Percent) Set(value / 100.0); // not when the slider only repeats what it was given
        }
    }

    public string PercentText => Message.Format(Strings.VolumePercent, ("percent", Percent));

    /// <summary>The volume button's tooltip.</summary>
    public string Tip => IsMuted ? Strings.VolumeMutedTip : Message.Format(Strings.VolumeTip, ("percent", Percent));

    /// <summary>The tooltip of the pop-up's mute button.</summary>
    public string MuteTip => IsMuted ? Strings.UnmuteTip : Strings.MuteTip;

    /// <summary>Sets the volume (0 to 1) and takes mute off.</summary>
    public void Set(double level)
    {
        // While still muted, so the level from before is not heard in between.
        _settings.Set(VolumeSettings.Level, Math.Clamp(level, 0, 1));
        IsMuted = false;
    }

    /// <summary>One step louder; while muted, takes mute off at the first step.</summary>
    public void Up() => Set(IsMuted ? Step : Stepped(Step));

    /// <summary>One step quieter; does nothing while muted.</summary>
    public void Down()
    {
        if (!IsMuted) Set(Stepped(-Step));
    }

    /// <summary>Mutes, or brings back the volume from before.</summary>
    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    public void Dispose() => _follower.Dispose();

    // Rounded, so that many steps still end on whole per cents.
    private double Stepped(double by) => Math.Round(VolumeSettings.LevelIn(_settings) + by, 2);

    partial void OnIsMutedChanged(bool value) => Apply();

    private void Apply()
    {
        _nowPlaying.SetVolume(IsMuted ? 0 : VolumeSettings.GainIn(_settings));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Tip));
    }
}
