using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.Audio;
using Kitara.Playback;

namespace Kitara.App.Features.Messages;

/// <summary>
/// The window's non-modal message: it names what went wrong when a file cannot be opened or
/// played, until the owner dismisses it or another file starts playing. UI-thread-only: Playback's
/// snapshots arrive on Playback's thread and are applied through <see cref="Dispatcher.UIThread"/>.
/// Its creator disposes it, which ends the subscription.
/// </summary>
public sealed partial class MessageBarViewModel : ObservableObject, IDisposable
{
    private readonly IPlayer _player;
    private PlayerError? _shown;
    private bool _disposed;

    public MessageBarViewModel(IPlayer player)
    {
        _player = player;
        _player.Changed += OnPlayerChanged;
        Apply(_player.Current);
    }

    /// <summary>The message; empty when none is shown.</summary>
    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DismissCommand))]
    public partial bool IsVisible { get; private set; }

    [RelayCommand(CanExecute = nameof(IsVisible))]
    private void Dismiss()
    {
        IsVisible = false;
        Text = "";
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

    public void Dispose()
    {
        _disposed = true;
        _player.Changed -= OnPlayerChanged;
    }

    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) Apply(snapshot);
        });

    private void Apply(PlayerSnapshot snapshot)
    {
        if (snapshot.LastError is { } error)
        {
            if (ReferenceEquals(error, _shown)) return; // already shown (or dismissed)
            _shown = error;
            Text = Describe(error);
            IsVisible = true;
        }
        else if (snapshot.State == PlayerState.Playing && IsVisible)
        {
            Dismiss(); // another file plays: the old message no longer applies
        }
    }
}
