using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Player: the device that plays, whether other programs can use it meanwhile, the sample rate it gets then, and how far ahead of it <b>Tracks</b> are read. Saving or applying another choice counts for what plays.</summary>
/// <param name="listDevices">
/// Reads which devices the system has now. It may take a while, so it runs on a thread of its own: each time the section is built, and whenever its list opens.
/// </param>
/// <param name="offersExclusive">Whether the user can choose <b>exclusive mode</b> on this system.</param>
public sealed class OutputDeviceSection(Func<AudioDeviceList> listDevices, bool offersExclusive) : PreferencesSection(PreferencesTab.Player)
{
    /// <summary>A line of the list. Two devices can have the same name, so it is not told apart by its text.</summary>
    private sealed class Line(AudioDevice? device)
    {
        /// <summary>Null for the default one.</summary>
        public AudioDevice? Device { get; } = device;

        public override string ToString() => Device?.Name ?? Strings.DefaultDevice;
    }

    private Func<bool> _isUsable = () => true;

    /// <summary>Exclusive mode without a device is no choice: it would play in shared mode, on whatever the default device is.</summary>
    public override bool Validate() => _isUsable();

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var picker = new ComboBox { Name = "OutputDevice", MinWidth = 250 };
        var warning = Wrapped(Strings.ExclusiveWarning);
        warning.Name = "ExclusiveWarning";
        AudioDevice?[] shown = [];
        var known = AudioDeviceList.Empty;
        var isFilling = false;
        var chosenIn = offersExclusive && edit.Get(NowPlayingSettings.OutputMode) == OutputMode.Exclusive; // the mode that the device was chosen in
        (AudioDevice? Device, bool IsThere) before = default; // what was chosen in the other mode, until the user picks a device
        var isRead = false;
        var reads = 0;

        bool IsExclusive() => offersExclusive && edit.Get(NowPlayingSettings.OutputMode) == OutputMode.Exclusive;
        AudioDevice? Chosen() => NowPlayingSettings.UsableDevice(edit.Get(NowPlayingSettings.OutputDevice));
        _isUsable = () => !IsExclusive() || Chosen() is not null;

        // The chosen device is listed even when the system doesn't have it, so the list shows what is saved.
        void Show()
        {
            var isExclusive = IsExclusive();
            warning.IsVisible = isExclusive;
            var devices = known.In(isExclusive);
            var chosen = Chosen();
            if (isRead && (isExclusive != chosenIn || (isExclusive && chosen is null)))
            {
                var instead = before.IsThere ? before.Device : known.Counterpart(chosen, isExclusive);
                if (instead is not null || !isExclusive)
                {
                    before = (chosen, true);
                    chosenIn = isExclusive;
                    if (instead != chosen) edit.Set(NowPlayingSettings.OutputDevice, instead);
                    chosen = instead;
                }
            }

            warning.Text = chosen is null ? Strings.ExclusiveNeedsDevice : Strings.ExclusiveWarning;
            var found = chosen?.FindIn(devices) ?? chosen;
            AudioDevice?[] listed = [.. isExclusive ? Array.Empty<AudioDevice?>() : [null], .. found is null || devices.Contains(found) ? Array.Empty<AudioDevice?>() : [found], .. devices];
            if (picker.ItemsSource is not null && listed.SequenceEqual(shown)) return; // so a list that is open stays as it is
            shown = listed;
            isFilling = true;
            picker.ItemsSource = listed.Select(each => new Line(each)).ToList();
            picker.SelectedIndex = Array.IndexOf(listed, found); // none before the devices of exclusive mode are known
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
                    if (read != reads) return; // a later one can be sooner
                    known = devices;
                    isRead = true;
                    Show();
                });
            });
        }

        Show();
        picker.SelectionChanged += (_, _) =>
        {
            if (isFilling || picker.SelectedItem is not Line line) return;
            before = default;
            chosenIn = IsExclusive();
            edit.Set(NowPlayingSettings.OutputDevice, line.Device);
        };
        picker.DropDownOpened += (_, _) => Read();
        Read();
        var section = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = Strings.AudioPlayerHeader, FontWeight = FontWeight.SemiBold } } };
        ComboBox? mode = null;
        if (offersExclusive)
        {
            mode = Picker(edit, NowPlayingSettings.OutputMode, [OutputMode.Shared, OutputMode.Exclusive],
                each => each == OutputMode.Exclusive ? Strings.OutputModeExclusive : Strings.OutputModeShared, edit.Get(NowPlayingSettings.OutputMode), "OutputMode", 250);
            mode.SelectionChanged += (_, _) => Show(); // after the edit has it
            section.Children.Add(LabelledRow(Strings.OutputModeLabel, mode));
        }

        section.Children.Add(LabelledRow(Strings.SoundDeviceLabel, picker));
        section.Children.Add(warning);
        if (offersExclusive) section.Children.Add(Resampling(edit, mode!));
        section.Children.Add(Buffer(edit));
        return section;
    }

    private static WrapPanel Buffer(PreferencesEdit edit)
    {
        var isLarger = Check(edit, NowPlayingSettings.LargerBuffer, Strings.LargerBuffer, "LargerBuffer");
        var length = Seconds(edit, NowPlayingSettings.LargerBufferLength, NowPlayingSettings.LeastLargerBuffer, NowPlayingSettings.MostLargerBuffer, step: 1, Strings.LargerBuffer, "LargerBufferLength");
        length.IsEnabled = isLarger.IsChecked == true;
        isLarger.IsCheckedChanged += (_, _) => length.IsEnabled = isLarger.IsChecked == true;
        return SecondsRow(isLarger, length);
    }

    /// <summary>The rate that every Track is sent at. It can be chosen in exclusive mode only, and else says why.</summary>
    private static StackPanel Resampling(PreferencesEdit edit, ComboBox mode)
    {
        var rate = Picker(edit, NowPlayingSettings.ResampleTo, [0, .. NowPlayingSettings.ResampleRates],
            each => each == 0 ? Strings.ResampleOff : Message.Format(Strings.ResampleRate, ("rate", (each / 1000.0).ToString("0.#"))), edit.Get(NowPlayingSettings.ResampleTo), "ResampleTo", 110);
        var onlyHigher = Check(edit, NowPlayingSettings.ResampleOnlyHigher, Strings.ResampleOnlyHigher, "ResampleOnlyHigher");
        var note = Wrapped(Strings.ResampleNeedsExclusive);
        note.Name = "ResampleNote";
        void ShowWhatCounts()
        {
            var isExclusive = edit.Get(NowPlayingSettings.OutputMode) == OutputMode.Exclusive;
            note.IsVisible = !isExclusive;
            rate.IsEnabled = isExclusive;
            onlyHigher.IsEnabled = isExclusive && rate.SelectedIndex > 0;
        }

        rate.SelectionChanged += (_, _) => ShowWhatCounts();
        mode.SelectionChanged += (_, _) => ShowWhatCounts(); // after the edit has it
        ShowWhatCounts();
        return new StackPanel { Spacing = 8, Children = { LabelledRow(Strings.ResampleLabel, rate, onlyHigher), note } };
    }
}
