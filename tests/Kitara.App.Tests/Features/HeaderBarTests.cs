using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Frame;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The header bar's command buttons on their own, headless, over a dispatcher whose catalogue has a
/// test-only toggle <b>Command</b>.
/// </summary>
public sealed class HeaderBarTests
{
    private static readonly CommandInfo TestToggle =
        new("TestToggle", CommandGroup.Player, IsAssignable: true, MayBeGlobal: false, IsToggle: true);

    private readonly CommandDispatcher _commands = new([.. CommandCatalogue.All, TestToggle]);
    private bool _on;
    private readonly List<string> _ran = [];

    public HeaderBarTests()
    {
        _commands.RegisterToggle("TestToggle", () => _on = !_on, () => _on);
        _commands.Register("PlaybackStop", () => _ran.Add("PlaybackStop"));
        _commands.Register(HeaderButton.Separator, () => { });
    }

    private Window Show(HeaderBar bar)
    {
        var window = new Window { Width = 800, Height = 200, Content = new DockPanel { LastChildFill = false, Children = { bar } } };
        DockPanel.SetDock(bar, Dock.Top);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static List<Control> Shown(HeaderBar bar) =>
        [.. bar.GetVisualDescendants().OfType<Control>().Where(c => c.Classes.Contains("headerButton") || c.Classes.Contains("headerSeparator"))];

    private static string Describe(Control control) =>
        control is Button button ? (string)button.Content! : "|";

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void The_buttons_show_in_order_with_their_captions_and_separators_and_a_hidden_commands_button_is_left_out()
    {
        var bar = new HeaderBar(_commands)
        {
            Buttons =
            [
                new HeaderButton("PlaybackStop", "Stop"),
                new HeaderButton(HeaderButton.Separator, ""),
                new HeaderButton("PlaybackNextTrack", "Next"), // no handler yet
                new HeaderButton("TestToggle", "Shuffle off", "Shuffle on"),
            ],
        };
        var window = Show(bar);

        Assert.Equal(["Stop", "|", "Shuffle off"], Shown(bar).Select(Describe));
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_a_button_runs_its_command()
    {
        var bar = new HeaderBar(_commands) { Buttons = [new HeaderButton("PlaybackStop", "Stop")] };
        var window = Show(bar);

        Click(window, Shown(bar).Single());

        Assert.Equal(["PlaybackStop"], _ran);
        window.Close();
    }

    [AvaloniaFact]
    public void A_toggle_button_shows_its_on_caption_while_the_toggle_is_on()
    {
        var bar = new HeaderBar(_commands) { Buttons = [new HeaderButton("TestToggle", "Shuffle off", "Shuffle on")] };
        var window = Show(bar);

        Click(window, Shown(bar).Single());
        Assert.True(_on);
        Assert.Equal("Shuffle on", Describe(Shown(bar).Single()));

        _on = false; // turned off another way
        _commands.NotifyStateChanged("TestToggle");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Shuffle off", Describe(Shown(bar).Single()));
        window.Close();
    }
}
