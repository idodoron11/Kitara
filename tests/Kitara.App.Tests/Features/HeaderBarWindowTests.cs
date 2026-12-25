using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Frame;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The header bar in the main window, headless, over a real settings store in a temporary folder:
/// its default state, hiding it and getting it back, and what is kept across a restart. The window
/// has no view model, so its <b>Commands</b> run without effect; the tests watch which ones run.
/// </summary>
public sealed class HeaderBarWindowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-header-bar-" + Guid.NewGuid().ToString("N"));
    private SettingsStore _settings;
    private readonly List<string> _ran = [];
    private readonly List<MainWindow> _windows = [];

    public HeaderBarWindowTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
    }

    public void Dispose()
    {
        foreach (var window in _windows) window.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private MainWindow ShowWindow(HostOs? os = null)
    {
        var window = new MainWindow { HostOs = os ?? Host.Os, Width = 1280, Height = 800, Settings = _settings };
        window.Commands.Ran += (_, name) => _ran.Add(name);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        _windows.Add(window);
        return window;
    }

    private static HeaderBar Bar(Window window) => window.GetVisualDescendants().OfType<HeaderBar>().Single();

    private static List<Button> Buttons(Window window) =>
        [.. Bar(window).GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("headerButton"))];

    private static void Press(Window window, Key key, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Right-clicks the middle of the content; returns "Show Header Bar" in the window's context menu.</summary>
    private static MenuItem OpenWindowMenu(Window window)
    {
        var point = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        var menu = window.ContextMenu!;
        Assert.True(menu.IsOpen);
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Name == "ShowHeaderBarItem");
        Assert.Equal("Show Header Bar", item.Header);
        return item;
    }

    private static void ClickShowHeaderBar(Window window)
    {
        var item = OpenWindowMenu(window);
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        window.ContextMenu!.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void On_a_fresh_install_the_header_bar_shows_with_no_command_buttons(HostOs os)
    {
        var window = ShowWindow(os);

        Assert.True(Bar(window).IsEffectivelyVisible);
        Assert.Empty(Buttons(window));
        Assert.Equal(os == HostOs.Windows, window.ExtendClientAreaToDecorationsHint);
        Assert.Empty(_settings.Get(HeaderBarSettings.Buttons));
        Assert.True(_settings.Get(HeaderBarSettings.Visible));
    }

    [AvaloniaTheory]
    [InlineData()]
    [InlineData(HeaderButton.Separator)]
    [InlineData(HeaderButton.Separator, "ToolsRipCd")] // ripping has no handler yet
    public void On_macOS_the_header_bar_is_hidden_while_it_has_no_button_to_show(params string[] commands)
    {
        _settings.Set(HeaderBarSettings.Buttons, [.. commands.Select(c => new HeaderButton(c, ""))]);
        var window = ShowWindow(HostOs.MacOS);

        Assert.False(Bar(window).IsVisible);
        Assert.False(window.IsHeaderBarShown);
        Assert.True(_settings.Get(HeaderBarSettings.Visible));
        var show = OpenWindowMenu(window);
        Assert.False(show.IsEnabled);
        Assert.False(show.IsChecked);
        window.ContextMenu!.Close();
    }

    [AvaloniaFact]
    public void On_macOS_a_button_added_while_the_user_hides_the_header_bar_leaves_it_hidden_until_shown_again()
    {
        _settings.Set(HeaderBarSettings.Visible, false);
        var window = ShowWindow(HostOs.MacOS);

        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackStop", "Stop")]);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Bar(window).IsVisible);

        ClickShowHeaderBar(window);
        Assert.True(Bar(window).IsEffectivelyVisible);
        Assert.True(_settings.Get(HeaderBarSettings.Visible));
    }

    [AvaloniaFact]
    public void On_macOS_the_first_button_starts_where_the_menu_buttons_bars_do_elsewhere()
    {
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackStop", "Stop")]);
        var mac = ShowWindow(HostOs.MacOS);
        var windows = ShowWindow(HostOs.Windows);
        var glyph = windows.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MenuButton")
            .GetVisualDescendants().OfType<Kitara.App.Controls.Icon>().Single();
        double glyphLeft = glyph.TranslatePoint(default, Bar(windows))!.Value.X
            + glyph.Data!.Bounds.Left * glyph.Bounds.Width / Kitara.App.Controls.Icon.DesignSize;

        Assert.Equal(glyphLeft, Buttons(mac).Single().TranslatePoint(default, Bar(mac))!.Value.X);
    }

    [AvaloniaFact]
    public void The_stored_buttons_show_and_clicking_one_runs_its_command()
    {
        _settings.Set(HeaderBarSettings.Buttons,
            [new HeaderButton("PlaybackStop", "Stop"), new HeaderButton("ToolsRipCd", "Rip"), new HeaderButton("PlaybackPlayPause", "")]);
        var window = ShowWindow();

        // Ripping has no handler yet: its button is kept but not shown. A blank caption shows the action.
        Assert.Equal(["Stop", "Play/Pause"], Buttons(window).Select(b => b.Content));
        Click(window, Buttons(window)[0]);
        Assert.Equal(["PlaybackStop"], _ran);

        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackPlayPause", "Play")]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Play"], Buttons(window).Select(b => b.Content));
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    [InlineData(HostOs.Linux)]
    public void Its_hotkey_hides_the_header_bar_and_brings_it_back(HostOs os)
    {
        var commandKey = os == HostOs.MacOS ? "Cmd" : "Ctrl";
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("ViewToggleShowHeaderBar", commandKey + "+Alt+H", false)]);
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackStop", "Stop")]); // macOS hides an empty bar
        var window = ShowWindow(os);
        var modifiers = (os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Alt;

        Press(window, Key.H, modifiers);
        Assert.False(Bar(window).IsVisible);
        Assert.False(window.ExtendClientAreaToDecorationsHint); // Windows: the OS title bar instead
        Assert.False(_settings.Get(HeaderBarSettings.Visible));

        Press(window, Key.H, modifiers);
        Assert.True(Bar(window).IsEffectivelyVisible);
        Assert.Equal(os == HostOs.Windows, window.ExtendClientAreaToDecorationsHint);
        Assert.True(_settings.Get(HeaderBarSettings.Visible));
    }

    [AvaloniaFact]
    public void The_windows_context_menu_hides_the_header_bar_and_brings_it_back()
    {
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackStop", "Stop")]); // macOS hides an empty bar
        var window = ShowWindow();

        ClickShowHeaderBar(window);
        Assert.False(Bar(window).IsVisible);

        ClickShowHeaderBar(window);
        Assert.True(Bar(window).IsEffectivelyVisible);
        Assert.Equal(["ViewToggleShowHeaderBar", "ViewToggleShowHeaderBar"], _ran);
    }

    [AvaloniaFact]
    public void The_buttons_and_a_hidden_header_bar_survive_a_restart()
    {
        IReadOnlyList<HeaderButton> buttons = [new HeaderButton("PlaybackStop", "Stop"), new HeaderButton(HeaderButton.Separator, ""), new HeaderButton("ToolsRipCd", "Rip")];
        _settings.Set(HeaderBarSettings.Buttons, buttons);
        var window = ShowWindow();
        _ = window.Commands.RunAsync("ViewToggleShowHeaderBar");
        Dispatcher.UIThread.RunJobs();
        window.Close();
        _windows.Clear();
        _settings.Dispose();

        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
        var again = ShowWindow();

        Assert.False(Bar(again).IsVisible);
        Assert.Equal(buttons, _settings.Get(HeaderBarSettings.Buttons));
        Assert.Equal(["Stop"], Buttons(again).Select(b => b.Content));
    }
}
