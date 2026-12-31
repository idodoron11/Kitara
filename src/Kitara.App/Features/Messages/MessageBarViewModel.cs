using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.Scanning;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Messages;

/// <summary>
/// The window's non-modal message: it names what went wrong when a file cannot be opened or
/// played (also one that was passed over for another), until the owner dismisses it or the next file starts playing; it says at each start that
/// the chosen output device is missing or not had in <b>exclusive mode</b>, and why playback is paused when the device is lost or none works, while that is so; and it shows how a <b>Scan</b> is going, with Cancel, and what it did. What is about playback wins over the scan's text
/// until it is dismissed. UI-thread-only (see <see cref="NowPlayingViewModel"/>).
/// </summary>
public sealed partial class MessageBarViewModel : NowPlayingViewModel, IScanMessages
{
    private PlayerError? _shown;
    private string? _missing; // the device that was missing last
    private SharedFallback? _fallback; // of the last snapshot
    private int _outputChoice; // likewise
    private OutputLoss? _loss; // the one that it was paused for last
    private string? _errorText, _deviceText; // what of the message is about playback
    private Action? _cancel;

    public MessageBarViewModel(INowPlaying nowPlaying) : base(nowPlaying) => Apply(nowPlaying.Current);

    /// <summary>The message; empty when none is shown.</summary>
    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DismissCommand))]
    public partial bool IsVisible { get; private set; }

    /// <summary>Whether the message is a running Scan's progress, which offers Cancel instead of Dismiss.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDismiss))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanCancel { get; private set; }

    /// <summary>Whether the Dismiss button shows: for any message but a running Scan's progress.</summary>
    public bool CanDismiss => !CanCancel;

    /// <summary>
    /// Shows a running Scan's progress with a Cancel button that calls <paramref name="cancel"/>
    /// (no confirmation). Not shown while a message about playback is.
    /// </summary>
    public void ShowProgress(string text, Action cancel)
    {
        _cancel = cancel;
        if (IsAboutPlayback) return;
        Text = text;
        CanCancel = true;
        IsVisible = true;
    }

    /// <summary>Shows a note (a Scan's summary) until it is dismissed or replaced. Not shown while a message about playback is.</summary>
    public void ShowNote(string text)
    {
        _cancel = null;
        if (IsAboutPlayback) return;
        Text = text;
        CanCancel = false;
        IsVisible = true;
    }

    /// <summary>
    /// Tells the owner, as a note, which settings files could not be read at start-up and what Kitara
    /// used instead; shows nothing when <paramref name="recoveries"/> is empty.
    /// </summary>
    public void ShowSettingsRecoveries(IReadOnlyList<SettingsRecovery> recoveries)
    {
        ArgumentNullException.ThrowIfNull(recoveries);
        if (recoveries.Count > 0) ShowNote(string.Join(" ", recoveries.Select(Describe)));
    }

    /// <summary>What the owner reads for a settings file that could not be read.</summary>
    public static string Describe(SettingsRecovery recovery) => (recovery.Scope, recovery.UsedInstead) switch
    {
        (SettingScope.Preferences, SettingsFallback.Backup) => Strings.PreferencesRestoredFromBackup,
        (SettingScope.Preferences, _) => Strings.PreferencesReset,
        (_, SettingsFallback.Backup) => Strings.WindowLayoutRestoredFromBackup,
        _ => Strings.WindowLayoutReset,
    };

    [RelayCommand(CanExecute = nameof(IsVisible))]
    private void Dismiss()
    {
        IsVisible = false;
        Text = "";
        CanCancel = false;
        _errorText = _deviceText = null;
    }

    private bool IsAboutPlayback => _errorText is not null || _deviceText is not null;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        var cancel = _cancel;
        _cancel = null;
        CanCancel = false;
        cancel?.Invoke();
    }

    /// <summary>What the owner reads for <paramref name="error"/>.</summary>
    public static string Describe(PlayerError error)
    {
        var name = Path.GetFileName(error.Path);
        return error.Error switch
        {
            AudioError.UnsupportedFormat => Message.Format(Strings.CannotPlayUnsupportedFormat, ("file", name)),
            AudioError.CorruptFile => Message.Format(Strings.CannotPlayDamaged, ("file", name)),
            AudioError.UnreadableFile => Message.Format(Strings.CannotPlayUnreadable, ("file", name)),
            AudioError.ProtectedFile => Message.Format(Strings.CannotPlayProtected, ("file", name)),
            AudioError.NoOutputDevice => Strings.NoOutputDevice,
            _ => Strings.OutputDeviceFailed,
        };
    }

    private static string Describe(OutputLoss loss) => loss switch
    {
        { IsThere: true } => Strings.NoOutputDevice,
        { Device: { } device } => Message.Format(Strings.OutputDeviceLost, ("device", device)),
        _ => Strings.NoOutputDeviceLeft,
    };

    private static string Describe(SharedFallback fallback) =>
        Message.Format(fallback.Why == ExclusiveDenial.InUse ? Strings.OutputDeviceInUse : Strings.ExclusiveModeRefused, ("device", fallback.Device));

    protected override void Apply(NowPlayingSnapshot snapshot)
    {
        var (error, device) = (_errorText, _deviceText);
        if ((snapshot.LastError ?? snapshot.PassedOver) is { } failure)
        {
            if (!ReferenceEquals(failure, _shown)) error = Describe(failure); // else already shown (or dismissed)
            _shown = failure;
        }
        else if (snapshot.State == PlayerState.Playing)
        {
            error = null; // another file plays: the old message no longer applies
        }

        if (snapshot.OutputChoice != _outputChoice)
        {
            device = null; // that was about another device or mode
            (_missing, _fallback, _loss, _outputChoice) = (null, null, null, snapshot.OutputChoice);
        }

        if (snapshot.OutputLoss is { } loss)
        {
            if (!ReferenceEquals(loss, _loss)) device = Describe(loss); // else likewise
        }
        else if (snapshot.MissingDevice is { } missing && missing != _missing)
        {
            device = Message.Format(Strings.OutputDeviceMissing, ("device", missing));
        }
        else if (snapshot.SharedFallback is { } fallback && fallback != _fallback)
        {
            device = Describe(fallback);
        }
        else if (_loss is not null || (snapshot is { MissingDevice: null, SharedFallback: null, State: PlayerState.Playing }))
        {
            device = null; // it is not paused for that any more, or it plays on the chosen one
        }

        if (snapshot.LastError is { IsOfOutput: true }) device = null; // it doesn't play there any more either
        (_missing, _fallback, _loss) = (snapshot.MissingDevice, snapshot.SharedFallback, snapshot.OutputLoss);
        if ((error, device) == (_errorText, _deviceText)) return;
        if (error is null && device is null)
        {
            Dismiss();
            return;
        }

        (_errorText, _deviceText) = (error, device);
        Text = string.Join(" ", new[] { error, device }.Where(text => text is not null));
        CanCancel = false;
        IsVisible = true;
    }
}
