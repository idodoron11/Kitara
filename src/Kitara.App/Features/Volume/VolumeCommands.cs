using Kitara.App.Commands;

namespace Kitara.App.Features.Volume;

/// <summary>The <b>Commands</b> that change the volume.</summary>
public static class VolumeCommands
{
    /// <summary>Registers the handlers; each acts on the view model <paramref name="viewModel"/> gives when it runs, if any.</summary>
    /// <param name="showPopup">Opens the volume pop-up.</param>
    public static void Register(CommandDispatcher commands, Func<VolumeViewModel?> viewModel, Action showPopup)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(viewModel);
        commands.Register("PlaybackVolumeMute", () => viewModel()?.ToggleMuteCommand.Execute(null));
        commands.Register("PlaybackVolumeUp", () => viewModel()?.Up());
        commands.Register("PlaybackVolumeDown", () => viewModel()?.Down());
        commands.RegisterWithValue("PlaybackVolumeGoto", level => viewModel()?.Set(level));
        commands.Register("GeneralSelectVolume", showPopup);
    }
}
