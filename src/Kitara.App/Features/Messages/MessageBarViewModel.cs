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
/// played (also one that was passed over for another), until the owner dismisses it or the next file starts playing; and it shows how a
/// <b>Scan</b> is going, with Cancel, and what it did. A playback error wins over the scan's text
/// until it is dismissed. UI-thread-only (see <see cref="NowPlayingViewModel"/>).
/// </summary>
public sealed partial class MessageBarViewModel : NowPlayingViewModel, IScanMessages
{
    private PlayerError? _shown;
    private bool _showingError;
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
    /// (no confirmation). Not shown while a playback error is.
    /// </summary>
    public void ShowProgress(string text, Action cancel)
    {
        _cancel = cancel;
        if (_showingError) return;
        Text = text;
        CanCancel = true;
        IsVisible = true;
    }

    /// <summary>Shows a note (a Scan's summary) until it is dismissed or replaced. Not shown while a playback error is.</summary>
    public void ShowNote(string text)
    {
        _cancel = null;
        if (_showingError) return;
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
        _showingError = false;
    }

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
            AudioError.DeviceLost => Strings.OutputDeviceLost,
            _ => Strings.OutputDeviceFailed,
        };
    }

    protected override void Apply(NowPlayingSnapshot snapshot)
    {
        if ((snapshot.LastError ?? snapshot.PassedOver) is { } error)
        {
            if (ReferenceEquals(error, _shown)) return; // already shown (or dismissed)
            _shown = error;
            _showingError = true;
            Text = Describe(error);
            CanCancel = false;
            IsVisible = true;
        }
        else if (snapshot.State == PlayerState.Playing && _showingError)
        {
            Dismiss(); // another file plays: the old message no longer applies
        }
    }
}
