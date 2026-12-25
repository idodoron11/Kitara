using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Toolbar;
using Kitara.App.Frame;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The header bar's button editor ("Configure Toolbar…"), headless: opened from the header bar's
/// context menu in the main window over a real settings store, and on its own over a dispatcher
/// whose catalogue has a test-only toggle <b>Command</b>.
/// </summary>
public sealed class ToolbarEditorTests : IDisposable
{
    private static readonly CommandInfo TestToggle =
        new("TestToggle", CommandGroup.Player, IsAssignable: true, MayBeGlobal: false, IsToggle: true);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-toolbar-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly List<Window> _windows = [];

    public ToolbarEditorTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
    }

    public void Dispose()
    {
        foreach (var window in _windows) window.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private MainWindow ShowMainWindow(HostOs? os = null)
    {
        // Not macOS by default: there the header bar, whose menu most tests use, is hidden while empty.
        var window = new MainWindow { HostOs = os ?? HostOs.Windows, Width = 1280, Height = 800, Settings = _settings };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        _windows.Add(window);
        return window;
    }

    /// <summary>Right-clicks the header bar and clicks "Configure Toolbar…"; returns the editor it opens.</summary>
    private static ToolbarEditorWindow OpenFromHeaderBar(MainWindow window)
    {
        var bar = window.GetVisualDescendants().OfType<HeaderBar>().Single();
        // Right of the menu button, on the bar's empty part.
        var point = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        return ClickConfigure(window, bar.ContextMenu!);
    }

    /// <summary>Right-clicks the middle of the content and clicks "Configure Toolbar…"; returns the editor it opens.</summary>
    private static ToolbarEditorWindow OpenFromWindowMenu(MainWindow window)
    {
        var point = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        return ClickConfigure(window, window.ContextMenu!);
    }

    private static ToolbarEditorWindow ClickConfigure(MainWindow window, ContextMenu menu)
    {
        Assert.True(menu.IsOpen);
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Name == "ConfigureToolbarItem");
        Assert.Equal("Configure Toolbar…", item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<ToolbarEditorWindow>().Single();
    }

    private ToolbarEditorWindow ShowEditor(CommandDispatcher commands, IReadOnlyList<HeaderButton> buttons)
    {
        var editor = new ToolbarEditorWindow(commands, buttons);
        editor.Show();
        Dispatcher.UIThread.RunJobs();
        _windows.Add(editor);
        return editor;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Press(Window window, string button)
    {
        Part<Button>(window, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pick(Window window, string label)
    {
        var picker = Part<ListBox>(window, "CommandPicker");
        picker.SelectedItem = picker.Items.OfType<ToolbarEditorWindow.Choice>().Single(c => c.Label == label);
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Rows(Window window) =>
        [.. Part<ListBox>(window, "ButtonList").Items.OfType<ToolbarEditorWindow.Row>().Select(r => r.Text)];

    private static void Select(Window window, int row)
    {
        Part<ListBox>(window, "ButtonList").SelectedIndex = row;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string box, string text)
    {
        Part<TextBox>(window, box).Text = text;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    [InlineData(HostOs.Linux)]
    public void The_windows_context_menu_opens_the_editor(HostOs os)
    {
        var window = ShowMainWindow(os);

        Assert.Empty(Rows(OpenFromWindowMenu(window)));
    }

    [AvaloniaFact]
    public void On_macOS_saving_the_first_button_shows_the_header_bar_and_removing_the_last_one_hides_it()
    {
        var window = ShowMainWindow(HostOs.MacOS);
        var bar = window.GetVisualDescendants().OfType<HeaderBar>().Single();
        Assert.False(bar.IsVisible);

        var editor = OpenFromWindowMenu(window);
        Pick(editor, "Playback: Stop");
        Press(editor, "AddButton");
        Press(editor, "SaveButton");
        Assert.True(bar.IsEffectivelyVisible);
        Assert.True(bar.Bounds.Height > 0);

        editor = OpenFromWindowMenu(window);
        Select(editor, 0);
        Press(editor, "RemoveButton");
        Press(editor, "SaveButton");
        Assert.False(bar.IsVisible);
        Assert.True(_settings.Get(HeaderBarSettings.Visible));
    }

    [AvaloniaFact]
    public void The_header_bars_context_menu_opens_the_editor_which_offers_a_separator_and_the_visible_assignable_commands()
    {
        var window = ShowMainWindow();

        var editor = OpenFromHeaderBar(window);

        Assert.Equal("Configure Toolbar", editor.Title);
        var choices = Part<ListBox>(editor, "CommandPicker").Items.OfType<ToolbarEditorWindow.Choice>().ToList();
        Assert.Equal(HeaderButton.Separator, choices[0].Command);
        Assert.Equal("Separator", choices[0].Label);
        Assert.Contains(choices, c => c.Command == "PlaybackStop" && c.Label == "Playback: Stop");
        Assert.Contains(choices, c => c.Command == "ViewToggleShowHeaderBar");
        Assert.DoesNotContain(choices, c => c.Command == "ToolsRipCd"); // no handler yet
        Assert.Equal(1, choices.Count(c => c.Command == HeaderButton.Separator)); // internal, offered once as the separator
        Assert.Empty(Rows(editor));
    }

    [AvaloniaFact]
    public void Commands_and_separators_are_added_captioned_reordered_and_removed_then_saved_to_the_header_bar()
    {
        var window = ShowMainWindow();
        var editor = OpenFromHeaderBar(window);

        Pick(editor, "Playback: Stop");
        Press(editor, "AddButton");
        Assert.Equal("Stop", Part<TextBox>(editor, "CaptionBox").Text); // the action, as a start
        Type(editor, "CaptionBox", "Halt");
        Pick(editor, "Separator");
        Press(editor, "AddButton");
        Pick(editor, "Playback: Play/Pause");
        Press(editor, "AddButton");
        Assert.Equal(["Halt", "Separator", "Play/Pause"], Rows(editor));

        Press(editor, "MoveUpButton");
        Press(editor, "MoveUpButton");
        Assert.Equal(["Play/Pause", "Halt", "Separator"], Rows(editor));
        Press(editor, "MoveDownButton");
        Assert.Equal(["Halt", "Play/Pause", "Separator"], Rows(editor));
        Select(editor, 2);
        Press(editor, "RemoveButton");
        Assert.Equal(["Halt", "Play/Pause"], Rows(editor));
        Assert.False(Part<TextBox>(editor, "OnCaptionBox").IsEnabled); // neither is a toggle

        Press(editor, "SaveButton");

        Assert.False(editor.IsVisible);
        Assert.Equal([new HeaderButton("PlaybackStop", "Halt"), new HeaderButton("PlaybackPlayPause", "Play/Pause")], _settings.Get(HeaderBarSettings.Buttons));
        var shown = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("headerButton")).Select(b => b.Content);
        Assert.Equal(["Halt", "Play/Pause"], shown);
    }

    [AvaloniaFact]
    public void Cancel_changes_nothing()
    {
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("PlaybackStop", "Stop")]);
        var window = ShowMainWindow();
        var editor = OpenFromHeaderBar(window);

        Select(editor, 0);
        Press(editor, "RemoveButton");
        Press(editor, "CancelButton");

        Assert.False(editor.IsVisible);
        Assert.Equal([new HeaderButton("PlaybackStop", "Stop")], _settings.Get(HeaderBarSettings.Buttons));
    }

    [AvaloniaFact]
    public void A_toggle_gets_an_on_caption_too()
    {
        var commands = new CommandDispatcher([.. CommandCatalogue.All, TestToggle]);
        commands.RegisterToggle("TestToggle", () => { }, () => false);
        commands.Register(HeaderButton.Separator, () => { });
        var editor = ShowEditor(commands, []);

        Pick(editor, "TestToggle");
        Press(editor, "AddButton");
        Assert.True(Part<TextBox>(editor, "OnCaptionBox").IsEnabled);
        Type(editor, "CaptionBox", "Shuffle off");
        Type(editor, "OnCaptionBox", "Shuffle on");
        Press(editor, "SaveButton");

        Assert.Equal([new HeaderButton("TestToggle", "Shuffle off", "Shuffle on")], editor.Result);
    }

    [AvaloniaFact]
    public void A_button_for_a_hidden_command_is_not_listed_and_is_kept_in_its_place()
    {
        var commands = new CommandDispatcher();
        commands.Register("PlaybackStop", () => { });
        commands.Register("PlaybackPlayPause", () => { });
        commands.Register(HeaderButton.Separator, () => { });
        var editor = ShowEditor(commands,
            [new HeaderButton("PlaybackStop", "Stop"), new HeaderButton("ToolsRipCd", "Rip"), new HeaderButton("PlaybackPlayPause", "Play")]);

        Assert.Equal(["Stop", "Play"], Rows(editor));
        Select(editor, 1);
        Type(editor, "CaptionBox", "Go");
        Press(editor, "SaveButton");

        Assert.Equal(
            [new HeaderButton("PlaybackStop", "Stop"), new HeaderButton("ToolsRipCd", "Rip"), new HeaderButton("PlaybackPlayPause", "Go")],
            editor.Result);
    }
}
