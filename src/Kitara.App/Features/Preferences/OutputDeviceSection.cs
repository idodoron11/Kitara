using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Player: the device that plays. Saving or applying another one moves what plays there.</summary>
/// <param name="listDevices">
/// Reads which devices the system has now. It may take a while, so it runs on a thread of its own: each time the section is built, and whenever its list opens.
/// </param>
public sealed class OutputDeviceSection(Func<IReadOnlyList<AudioDevice>> listDevices) : PreferencesSection(PreferencesTab.Player)
{
    /// <summary>A line of the list. Two devices can have the same name, so it is not told apart by its text.</summary>
    private sealed class Line(AudioDevice? device)
    {
        /// <summary>Null for the default one.</summary>
        public AudioDevice? Device { get; } = device;

        public override string ToString() => Device?.Name ?? Strings.DefaultDevice;
    }

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var picker = new ComboBox { Name = "OutputDevice", MinWidth = 250 };
        AudioDevice[] shown = [];
        var isFilling = false;
        var reads = 0;

        // The chosen device is listed even when the system doesn't have it, so the list shows what is saved.
        void Show(IReadOnlyList<AudioDevice> devices)
        {
            var chosen = NowPlayingSettings.UsableDevice(edit.Get(NowPlayingSettings.OutputDevice));
            var found = chosen?.FindIn(devices) ?? chosen;
            AudioDevice[] listed = found is null || devices.Contains(found) ? [.. devices] : [found, .. devices];
            if (picker.ItemsSource is not null && listed.SequenceEqual(shown)) return; // so a list that is open stays as it is
            shown = listed;
            isFilling = true;
            picker.ItemsSource = new List<Line> { new(null) }.Concat(listed.Select(each => new Line(each))).ToList();
            picker.SelectedIndex = found is null ? 0 : Array.IndexOf(listed, found) + 1;
            isFilling = false;
        }

        void Read()
        {
            var read = ++reads;
            Task.Run(() =>
            {
                var devices = listDevices();
                Dispatcher.UIThread.Post(() =>
                {
                    if (read == reads) Show(devices); // a later one can be sooner
                });
            });
        }

        Show([]);
        picker.SelectionChanged += (_, _) =>
        {
            if (!isFilling && picker.SelectedItem is Line line) edit.Set(NowPlayingSettings.OutputDevice, line.Device);
        };
        picker.DropDownOpened += (_, _) => Read();
        Read();
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.AudioPlayerHeader, FontWeight = FontWeight.SemiBold },
                LabelledRow(Strings.SoundDeviceLabel, picker),
            },
        };
    }
}
