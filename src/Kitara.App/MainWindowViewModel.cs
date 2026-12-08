using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.Messages;
using Kitara.App.Features.PlayerBar;
using Kitara.Playback;

namespace Kitara.App;

/// <summary>
/// The main window's top-level <c>DataContext</c>. The window's view handles the file dialog (and,
/// later, drops) and passes a path to <see cref="OpenCommand"/>; this view model never touches the
/// storage provider. UI-thread-only; disposed by its creator.
/// </summary>
public sealed partial class MainWindowViewModel(IPlayer player) : ObservableObject, IDisposable
{
    public PlayerBarViewModel PlayerBar { get; } = new(player);

    /// <summary>The non-modal message naming why a file could not be opened or played.</summary>
    public MessageBarViewModel Message { get; } = new(player);

    /// <summary>Opens the file at the path (it starts playing). Failures land in Playback's snapshot.</summary>
    [RelayCommand]
    private Task OpenAsync(string path) => player.OpenAsync(path);

    public void Dispose()
    {
        Message.Dispose();
        PlayerBar.Dispose();
    }
}
