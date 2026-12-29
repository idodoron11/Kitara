using Kitara.App.Commands;

namespace Kitara.App.Features.Equaliser;

/// <summary>The <b>Commands</b> of the equaliser.</summary>
public static class EqualiserCommands
{
    /// <summary>Registers the handlers; the toggle acts on the view model <paramref name="viewModel"/> gives when it runs, if any.</summary>
    /// <param name="showWindow">Opens the equaliser window.</param>
    public static void Register(CommandDispatcher commands, Func<EqualiserViewModel?> viewModel, Action showWindow)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(viewModel);
        commands.RegisterToggle(CommandNames.GeneralToggleEqualiser, () => viewModel()?.ToggleCommand.Execute(null), () => viewModel()?.IsOn == true);
        commands.Register(CommandNames.ViewEqualiser, showWindow);
    }
}
