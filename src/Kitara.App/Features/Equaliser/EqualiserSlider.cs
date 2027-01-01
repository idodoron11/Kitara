using CommunityToolkit.Mvvm.ComponentModel;
using Kitara.App.Localisation;

namespace Kitara.App.Features.Equaliser;

/// <summary>One slider of the equaliser: the pre-amplifier's or a band's. Its gain is in tenths of a dB, unless a preset has a finer one.</summary>
/// <param name="label">The short text under it.</param>
/// <param name="name">What it is read out as.</param>
/// <param name="snapRange">How near 0 dB, in dB, it goes to 0 by itself. The slider's keys must move it further than that.</param>
/// <param name="moved">Takes the gain the user gave it.</param>
public sealed class EqualiserSlider(string label, string name, double snapRange, Action<double> moved) : ObservableObject
{
    private double _gain;

    public string Label { get; } = label;

    public string Name { get; } = name;

    /// <summary>In dB. Setting it is the user moving the slider.</summary>
    public double Gain
    {
        get => _gain;
        set
        {
            if (value == _gain) return;
            var snapped = Math.Abs(value) <= snapRange ? 0 : Math.Round(value, 1);
            if (snapped != _gain) moved(snapped);
        }
    }

    /// <summary>The slider's tooltip.</summary>
    public string GainText => Message.Format(Strings.EqualiserDecibels, ("gain", Gain.ToString("+0.0##;\u22120.0##;0")));

    /// <summary>Shows a gain that the user didn't give it here.</summary>
    internal void Show(double gain)
    {
        if (SetProperty(ref _gain, gain, nameof(Gain))) OnPropertyChanged(nameof(GainText));
    }
}
