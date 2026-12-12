using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.Scanning;
using Kitara.Audio;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Messages;

/// <summary>
/// The window's non-modal message: it names what went wrong when a file cannot be opened or
/// played, until the owner dismisses it or another file starts playing; and it shows how a
/// <b>Scan</b> is going, with Cancel, and what it did. A playback error wins over the scan's text
/// until it is dismissed. UI-thread-only (see <see cref="PlayerViewModel"/>).
/// </summary>
public sealed partial class MessageBarViewModel : PlayerViewModel, IScanMessages
{
    private PlayerError? _shown;
    private bool _showingError;
    private Action? _cancel;

    public MessageBarViewModel(IPlayer player) : base(player) => Apply(player.Current);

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
        (SettingScope.Preferences, SettingsFallback.Backup) => "Your preferences could not be read, so Kitara restored them from their backup.",
        (SettingScope.Preferences, _) => "Your preferences could not be read, so Kitara is using its default settings.",
        (_, SettingsFallback.Backup) => "Kitara's remembered window layout could not be read, so Kitara restored it from its backup.",
        _ => "Kitara's remembered window layout could not be read, so the windows are back to their defaults.",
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
            AudioError.UnsupportedFormat => $"Can't play \u201c{name}\u201d: its format is not supported.",
            AudioError.CorruptFile => $"Can't play \u201c{name}\u201d: the file is damaged.",
            AudioError.UnreadableFile => $"Can't play \u201c{name}\u201d: the file could not be read.",
            AudioError.ProtectedFile => $"Can't play \u201c{name}\u201d: the file is copy-protected (DRM).",
            AudioError.NoOutputDevice => "No output device could be opened. Check your output device.",
            AudioError.DeviceLost => "The output device was lost. Check your output device.",
            _ => "The output device failed. Check your output device.",
        };
    }

    protected override void Apply(PlayerSnapshot snapshot)
    {
        if (snapshot.LastError is { } error)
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
