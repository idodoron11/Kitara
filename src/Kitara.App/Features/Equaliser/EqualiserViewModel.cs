using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Localisation;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// The equaliser, for its window and its <b>Commands</b>: on or off, and the chosen <b>Equaliser preset</b>. It
/// keeps Now Playing at what the <b>Preferences</b> say. UI-thread-only; its creator disposes it.
/// </summary>
public sealed partial class EqualiserViewModel : ObservableObject, IDisposable
{
    /// <summary>One line of the preset list: the preset with this name, or for null the manual curve.</summary>
    public sealed record Choice(string? Name)
    {
        public string Label => Name ?? Strings.EqualiserManual;

        /// <summary>What a screen reader reads out as the list's value.</summary>
        public override string ToString() => Label;
    }

    /// <summary>One slider.</summary>
    /// <param name="Label">The short text under it.</param>
    /// <param name="Name">What it is read out as.</param>
    /// <param name="Gain">In dB.</param>
    public sealed record Band(string Label, string Name, double Gain);

    private readonly INowPlaying _nowPlaying;
    private readonly ISettingsStore _settings;
    private readonly SettingsFollower _follower;

    public EqualiserViewModel(INowPlaying nowPlaying, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        ArgumentNullException.ThrowIfNull(settings);
        _nowPlaying = nowPlaying;
        _settings = settings;
        _follower = new SettingsFollower(settings);
        _follower.Follow([EqualiserSettings.IsOn, EqualiserSettings.Preset], Apply);
    }

    public bool IsOn
    {
        get => _settings.Get(EqualiserSettings.IsOn);
        set => _settings.Set(EqualiserSettings.IsOn, value);
    }

    /// <summary>The manual curve and then every preset.</summary>
    public IReadOnlyList<Choice> Choices { get; } = [new Choice(null), .. EqualiserPresets.BuiltIn.Select(p => new Choice(p.Name))];

    /// <summary>The choice in effect; null while the settings name a preset that does not exist, which is heard as flat.</summary>
    public Choice? Chosen
    {
        get => Choices.FirstOrDefault(c => c.Name == _settings.Get(EqualiserSettings.Preset));
        set
        {
            if (value is not null) _settings.Set(EqualiserSettings.Preset, value.Name); // null is only the list saying that nothing is selected
        }
    }

    /// <summary>The pre-amplifier of the chosen curve, in dB.</summary>
    public double PreAmp => EqualiserSettings.ChosenIn(_settings).PreAmp;

    /// <summary>The bands of the chosen curve, from the lowest up.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Band> Bands { get; private set; } = [];

    /// <summary>Turns the equaliser on or off.</summary>
    [RelayCommand]
    private void Toggle() => IsOn = !IsOn;

    public void Dispose() => _follower.Dispose();

    private void Apply()
    {
        _nowPlaying.SetEqualiser(EqualiserSettings.HeardIn(_settings));
        var curve = EqualiserSettings.ChosenIn(_settings);
        Bands = [.. curve.Centres.Zip(curve.Gains, BandOf)];
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Chosen));
        OnPropertyChanged(nameof(PreAmp));
    }

    private static Band BandOf(double centre, double gain)
    {
        var isKilo = centre >= 1000;
        var number = isKilo ? centre / 1000 : centre;
        // Short under the slider, where fifteen stand side by side, and exact when read out.
        var brief = isKilo ? Message.Format(Strings.EqualiserKilohertzShort, ("frequency", number.ToString("0.#"))) : number.ToString("0");
        return new Band(
            brief,
            Message.Format(isKilo ? Strings.EqualiserKilohertz : Strings.EqualiserHertz, ("frequency", number.ToString("0.####"))),
            gain);
    }
}
