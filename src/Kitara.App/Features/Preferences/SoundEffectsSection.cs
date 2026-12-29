using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Commands;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Volume;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Player: what Kitara does to the sound. A change applies at once.</summary>
/// <param name="commands">Runs the <b>Command</b> that opens the equaliser window.</param>
public sealed class SoundEffectsSection(CommandDispatcher commands) : PreferencesSection(PreferencesTab.Player)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var crossfade = Check(edit, NowPlayingSettings.Crossfade, Strings.Crossfade, "Crossfade");
        var period = Seconds(edit, NowPlayingSettings.CrossfadePeriod, NowPlayingSettings.LeastCrossfadePeriod, NowPlayingSettings.MostCrossfadePeriod, step: 1, Strings.Crossfade, "CrossfadePeriod");
        var fadeIn = Seconds(edit, NowPlayingSettings.CrossfadeFadeIn, 0, NowPlayingSettings.MostCrossfadeFadeIn, step: 0.1m, Strings.CrossfadeFadeIn, "CrossfadeFadeIn");
        var details = new StackPanel
        {
            Spacing = 4,
            Margin = Indent,
            Children =
            {
                Row(Wrapped(Strings.CrossfadeFadeIn), fadeIn),
                Check(edit, NowPlayingSettings.CrossfadeWhenSkipping, Strings.CrossfadeWhenSkipping, "CrossfadeWhenSkipping"),
                Check(edit, NowPlayingSettings.CrossfadeExceptAlbums, Strings.CrossfadeExceptAlbums, "CrossfadeExceptAlbums"),
            },
        };
        void ShowWhatCounts() => period.IsEnabled = details.IsEnabled = crossfade.IsChecked == true;
        crossfade.IsCheckedChanged += (_, _) => ShowWhatCounts();
        ShowWhatCounts();
        var equaliser = new Button { Name = "EqualiserButton", Content = Strings.EqualiserButton };
        equaliser.Click += (_, _) => _ = commands.RunAsync(CommandNames.ViewEqualiser);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.SoundEffectsHeader, FontWeight = FontWeight.SemiBold },
                Check(edit, NowPlayingSettings.SmoothFades, Strings.SmoothFades, "SmoothFades"),
                Row(crossfade, period),
                details,
                Check(edit, VolumeSettings.Logarithmic, Strings.LogarithmicVolume, "LogarithmicVolume"),
                equaliser,
            },
        };
    }

    /// <summary>A box with a number of seconds for <paramref name="setting"/>; the Default when it is emptied.</summary>
    /// <param name="label">What it is read out as.</param>
    private static NumericUpDown Seconds(PreferencesEdit edit, Setting<double> setting, double least, double most, decimal step, string label, string name)
    {
        var number = new NumericUpDown
        {
            Name = name,
            Minimum = (decimal)least,
            Maximum = (decimal)most,
            Value = (decimal)Math.Clamp(edit.Get(setting), least, most),
            Increment = step,
            FormatString = "0.##",
            MinWidth = 110,
        };
        AutomationProperties.SetName(number, label);
        number.ValueChanged += (_, _) => edit.Set(setting, number.Value is { } value ? (double)value : setting.Default);
        return number;
    }

    /// <summary>What a number of seconds is for, the number and its unit, beside each other or wrapped.</summary>
    private static WrapPanel Row(Control label, NumericUpDown seconds)
    {
        label.VerticalAlignment = VerticalAlignment.Center;
        return new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 4,
            Children = { label, seconds, new TextBlock { Text = Strings.CrossfadeUnit, VerticalAlignment = VerticalAlignment.Center } },
        };
    }
}
