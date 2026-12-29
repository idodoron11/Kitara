using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// The equaliser, for its window and its <b>Commands</b>: on or off, the chosen <b>Equaliser preset</b>, and the
/// sliders, which show the curve of the playing <b>Track</b>, or the chosen one when that has none of its own. Moving one makes
/// the manual curve of it and chooses that. It keeps Now Playing at what the <b>Preferences</b> and the presets say.
/// </summary>
public sealed partial class EqualiserViewModel : NowPlayingViewModel
{
    private const double BandSnapRange = 0.1;
    private const double PreAmpSnapRange = 0.7;
    private const int LongestShownName = 30;

    /// <summary>One line of the preset list: the preset with this name, or without one the manual curve or the choice by genre.</summary>
    public sealed record Choice(string? Name, bool IsByGenre = false)
    {
        public static Choice Manual { get; } = new(Name: null);

        public static Choice ByGenre { get; } = new(Name: null, IsByGenre: true);

        public string Label => Name ?? (IsByGenre ? Strings.EqualiserByGenre : Strings.EqualiserManual);

        /// <summary>What a screen reader reads out as the list's value.</summary>
        public override string ToString() => Label;
    }

    private readonly ISettingsStore _settings;
    private readonly EqualiserPresetStore _presets;
    private readonly SettingsFollower _follower;
    private IReadOnlyList<EqualiserPreset> _listed = [];

    // What the sliders show, and so what the user changes and saves. The presets can already be others: they are read on another thread.
    private EqualiserCurve _shown = EqualiserCurve.Flat;
    private EqualiserChoice _choice = new(EqualiserCurve.Flat, []);
    private TrackEqualiser? _track; // the playing one

    /// <param name="presets">The presets to choose from, read already; the window has them read again.</param>
    public EqualiserViewModel(INowPlaying nowPlaying, ISettingsStore settings, EqualiserPresetStore presets)
        : base(nowPlaying)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(presets);
        _settings = settings;
        _presets = presets;
        PreAmp = new EqualiserSlider(Strings.EqualiserPreAmp, Strings.EqualiserPreAmp, PreAmpSnapRange, gain => SetManual(new EqualiserCurve(gain, [.. _shown.Gains])));
        _presets.Changed += OnPresetsChanged;
        _follower = new SettingsFollower(settings);
        _follower.Follow(EqualiserSettings.All, FollowChoice);
    }

    public bool IsOn
    {
        get => _settings.Get(EqualiserSettings.IsOn);
        set => _settings.Set(EqualiserSettings.IsOn, value);
    }

    /// <summary>The manual curve, the choice by genre and then every preset.</summary>
    public ObservableCollection<Choice> Choices { get; } = [];

    /// <summary>The choice in effect; null while the settings name a preset that does not exist, which is heard as flat.</summary>
    public Choice? Chosen
    {
        get
        {
            var chosen = _settings.Get(EqualiserSettings.ByGenre) ? Choice.ByGenre : new Choice(_settings.Get(EqualiserSettings.Preset));
            return Choices.FirstOrDefault(c => c == chosen);
        }

        set
        {
            // The list also says that nothing is selected, or what is chosen already: that is not the user choosing.
            if (value is not null && value != Chosen) Choose(value);
        }
    }

    /// <summary>What the list shows in place of a choice while the chosen preset does not exist; else null.</summary>
    public string? MissingText => Chosen is null ? Message.Format(Strings.EqualiserPresetMissing, ("name", _settings.Get(EqualiserSettings.Preset))) : null;

    /// <summary>The name of the chosen preset when it is one of the user's own, else null.</summary>
    public string? OwnPreset => Chosen?.Name is { } name && _presets.IsOwn(name) ? name : null;

    /// <summary>Whether there is a preset of the user's to delete.</summary>
    public bool CanDelete => OwnPreset is not null;

    /// <summary>Whether the sliders can be moved, and their curve saved: not while each Track's preset is chosen by its genre.</summary>
    public bool CanShape => !_choice.IsByGenre;

    /// <summary>Says that the playing Track has a preset of its own, and whether that is heard; null when it has none. A long name is cut, so that the rest is seen.</summary>
    public string? TrackPresetText => TextWith(name =>
    {
        var letters = new StringInfo(name);
        return letters.LengthInTextElements > LongestShownName ? letters.SubstringByTextElements(0, LongestShownName).TrimEnd() + "…" : name;
    });

    /// <summary>The same with the whole name.</summary>
    public string? TrackPresetTip => TextWith(name => name);

    private string? TextWith(Func<string, string> show)
    {
        if (_track?.Preset is not { } name) return null;
        var text = !_choice.UsesOwnPreset(_track) ? Strings.EqualiserTrackPresetLeft
            : _choice.Has(name) ? Strings.EqualiserTrackPreset
            : Strings.EqualiserTrackPresetMissing;
        return Message.Format(text, ("name", show(EqualiserPresetName.Tidy(name)))); // a tag can hold anything, also line ends
    }

    /// <summary>The curve that the sliders show.</summary>
    public EqualiserCurve Shown => _shown;

    public EqualiserSlider PreAmp { get; }

    /// <summary>The bands of the curve, from the lowest up.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<EqualiserSlider> Bands { get; private set; } = [];

    /// <summary>Whether the curve has 15 bands and not 10. Another number makes a manual curve with the same shape.</summary>
    public bool HasFifteenBands
    {
        get => _shown.Gains.Count == 15;
        set
        {
            if (value != HasFifteenBands) SetManual(_shown.WithBands(value ? 15 : 10));
        }
    }

    /// <summary>Turns the equaliser on or off.</summary>
    [RelayCommand]
    private void Toggle() => IsOn = !IsOn;

    /// <summary>Makes a flat manual curve, with as many bands as there are.</summary>
    [RelayCommand]
    private void Reset() => SetManual(new EqualiserCurve(0, new double[_shown.Gains.Count]));

    /// <summary>Takes in what was copied into the folder of the user's presets, or deleted there.</summary>
    public Task ReloadPresetsAsync() => Task.Run(_presets.Reload);

    /// <summary>Saves <paramref name="curve"/> as a preset of the user's, without choosing it; see <see cref="EqualiserPresetStore.Save"/>.</summary>
    public Task<(bool IsSaved, string Name)> SavePresetAsync(string name, EqualiserCurve curve, bool replace) => Task.Run(() => _presets.Save(name, curve, replace));

    /// <summary>Chooses the preset with this name.</summary>
    public void ChoosePreset(string name) => Choose(new Choice(name));

    /// <summary>Chooses what is chosen already, to hear it in place of the playing Track's own preset.</summary>
    public void ChooseAgain()
    {
        if (Chosen is { } chosen) Choose(chosen);
    }

    /// <summary>
    /// Deletes a preset of the user's; see <see cref="EqualiserPresetStore.Delete"/>. It stays chosen, so the built-in
    /// one with its name is heard next, or else a flat curve.
    /// </summary>
    public Task DeletePresetAsync(string name) => Task.Run(() => _presets.Delete(name));

    protected override void Dispose(bool disposing)
    {
        _presets.Changed -= OnPresetsChanged;
        _follower.Dispose();
        base.Dispose(disposing);
    }

    private void OnPresetsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!IsDisposed) FollowChoice();
    });

    private void SetManual(EqualiserCurve curve) => Choose(Choice.Manual, curve);

    /// <summary>The user chose: that is heard now, also when the playing Track has a preset of its own.</summary>
    private void Choose(Choice choice, EqualiserCurve? manual = null)
    {
        var edit = _settings.BeginEdit(); // one change, so no other curve is heard in between
        if (manual is not null) edit.Set(EqualiserSettings.Manual, ManualCurve.Of(manual));
        edit.Set(EqualiserSettings.Preset, choice.Name);
        edit.Set(EqualiserSettings.ByGenre, choice.IsByGenre);
        edit.Commit();
        // To choose by genre is to leave it to the Tracks, and their own presets come first then.
        if (!choice.IsByGenre) NowPlaying.UseChosenCurve();
        Show(); // also when the settings were so before
    }

    protected override void Apply(NowPlayingSnapshot snapshot)
    {
        if (NowPlaying.PlayingEqualiser != _track) Show();
    }

    private void FollowChoice()
    {
        _choice = EqualiserSettings.ChosenIn(_settings, _presets);
        NowPlaying.SetEqualiser(IsOn ? _choice : null);
        Show();
    }

    private void Show()
    {
        _track = NowPlaying.PlayingEqualiser;
        _shown = _choice.CurveFor(_track);
        if (!ReferenceEquals(_listed, _presets.All))
        {
            _listed = _presets.All;
            ShowChoices([Choice.Manual, Choice.ByGenre, .. _listed.Select(p => new Choice(p.Name))]);
        }

        // The sliders stay the same ones while they can, as the user may be holding one.
        if (Bands.Count != _shown.Gains.Count) Bands = [.. _shown.Centres.Select(SliderOf)];
        for (var i = 0; i < Bands.Count; i++) Bands[i].Show(_shown.Gains[i]);
        PreAmp.Show(_shown.PreAmp);

        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Chosen));
        OnPropertyChanged(nameof(MissingText));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(HasFifteenBands));
        OnPropertyChanged(nameof(CanShape));
        OnPropertyChanged(nameof(TrackPresetText));
        OnPropertyChanged(nameof(TrackPresetTip));
    }

    /// <summary>Changes only the lines that differ: with a new list, the picker would lose its selection.</summary>
    private void ShowChoices(IReadOnlyList<Choice> choices)
    {
        foreach (var gone in Choices.Except(choices).ToList()) Choices.Remove(gone);
        for (var i = 0; i < choices.Count; i++)
        {
            if (i == Choices.Count || Choices[i] != choices[i]) Choices.Insert(i, choices[i]);
        }

        while (Choices.Count > choices.Count) Choices.RemoveAt(Choices.Count - 1); // lines that changed places
    }

    private EqualiserSlider SliderOf(double centre, int band)
    {
        var isKilo = centre >= 1000;
        var number = isKilo ? centre / 1000 : centre;
        // Short under the slider, where fifteen stand side by side, and exact when read out.
        var brief = isKilo ? Message.Format(Strings.EqualiserKilohertzShort, ("frequency", number.ToString(number < 10 ? "0.#" : "0"))) : number.ToString("0");
        var full = Message.Format(isKilo ? Strings.EqualiserKilohertz : Strings.EqualiserHertz, ("frequency", number.ToString("0.####")));
        return new EqualiserSlider(brief, full, BandSnapRange, gain =>
        {
            var gains = _shown.Gains.ToArray();
            gains[band] = gain;
            SetManual(new EqualiserCurve(_shown.PreAmp, gains));
        });
    }
}
