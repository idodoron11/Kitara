using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The Preferences dialog, headless, over a real settings store in a temporary folder, with
/// test-only settings on tabs that have none yet. Restarting goes to a fake.
/// </summary>
public sealed class PreferencesDialogTests : IDisposable
{
    private static readonly string[] AllTabNames =
    [
        "General", "Layout (1)", "Layout (2)", "Hotkeys", "Player", "Now Playing", "Library", "Tags (1)",
        "Tags (2)", "Sorting/Grouping", "Internet", "CD Ripping", "Tools", "File Converters", "Devices", "Plugins",
    ];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-preferences-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly FakeApplicationExit _exit = new();
    private readonly Languages _languages = Languages.For(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: true);
    private readonly Window _owner = new() { Width = 1280, Height = 800 };
    private readonly List<TestSection> _built = [];

    public PreferencesDialogTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
        _owner.Show();
    }

    public void Dispose()
    {
        _owner.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class FakeApplicationExit : IApplicationExit
    {
        public List<string> Calls { get; } = [];

        public void Exit() => Calls.Add("exit");

        public void Restart() => Calls.Add("restart");
    }

    /// <summary>A test-only setting on a tab, shown as a text box; its value is valid unless it is "bad".</summary>
    private sealed class TestSection(PreferencesTab tab, Setting<string> setting, List<TestSection> built, bool visible = true) : PreferencesSection(tab)
    {
        public TextBox? Box { get; private set; }

        public override bool IsVisible => visible;

        public override Control Build(PreferencesEdit edit)
        {
            built.Add(this);
            Box = new TextBox { Name = $"Test{Tab}", Text = edit.Get(setting) };
            Box.TextChanged += (_, _) => edit.Set(setting, Box.Text ?? "");
            return Box;
        }

        public override bool Validate() => Box?.Text != "bad";
    }

    private static Setting<string> TestSetting(PreferencesTab tab) =>
        Setting.Preference($"test.{tab}", "good", TestJson.Default.String, tab);

    private static readonly Setting<string> PlayerSetting = TestSetting(PreferencesTab.Player);
    private static readonly Setting<string> PluginsSetting = TestSetting(PreferencesTab.Plugins);

    private PreferencesDialog Dialog(params PreferencesTab[] testTabs) => Dialog(testTabs, hidden: []);

    private PreferencesDialog Dialog(PreferencesTab[] testTabs, PreferencesTab[] hidden) =>
        new(new PreferencesContext(_settings, _exit), () =>
        [
            new LanguageSection(_languages),
            .. testTabs.Select(tab => new TestSection(tab, TestSetting(tab), _built)),
            .. hidden.Select(tab => new TestSection(tab, TestSetting(tab), _built, visible: false)),
        ]);

    private PreferencesWindow Show(PreferencesDialog dialog, PreferencesTab? onlyTab = null)
    {
        _ = dialog.ShowAsync(_owner, onlyTab);
        Dispatcher.UIThread.RunJobs();
        return _owner.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static TabControl Tabs(PreferencesWindow window) => Part<TabControl>(window, "Tabs");

    private static IReadOnlyList<string?> TabNames(PreferencesWindow window) =>
        [.. Tabs(window).Items.OfType<TabItem>().Select(t => t.Header as string)];

    private static string? SelectedTab(PreferencesWindow window) => (Tabs(window).SelectedItem as TabItem)?.Header as string;

    private static void Select(PreferencesWindow window, string name)
    {
        Tabs(window).SelectedItem = Tabs(window).Items.OfType<TabItem>().Single(t => (string?)t.Header == name);
        Dispatcher.UIThread.RunJobs();
    }

    private static T Part<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, PhysicalKey.None, null); // a key that closed it has no key-up
        Dispatcher.UIThread.RunJobs();
    }

    private MessageDialog? Prompt(Window window) => window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault();

    private void Answer(PreferencesWindow window, string button)
    {
        var prompt = Prompt(window) ?? throw new InvalidOperationException("No prompt is open.");
        Click(Part<Button>(prompt, button));
    }

    private void SetTestValue(PreferencesWindow window, PreferencesTab tab, string value)
    {
        Part<TextBox>(window, $"Test{tab}").Text = value;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Only_tabs_with_a_visible_setting_show_and_general_comes_first()
    {
        var window = Show(Dialog([PreferencesTab.Plugins, PreferencesTab.Player], hidden: [PreferencesTab.Layout2]));

        Assert.Equal(["General", "Player", "Plugins"], TabNames(window));
        Assert.Equal("General", SelectedTab(window));
        Assert.Equal(Strings.PreferencesTitle, window.Title);
        window.Close();
    }

    [AvaloniaFact]
    public void All_sixteen_tabs_keep_their_names_and_order()
    {
        var window = Show(Dialog([.. Enum.GetValues<PreferencesTab>().Where(t => t is not PreferencesTab.None and not PreferencesTab.General).Reverse()]));

        Assert.Equal(AllTabNames, TabNames(window));
        window.Close();
    }

    [AvaloniaFact]
    public void A_tab_page_is_built_on_its_first_visit_only()
    {
        var window = Show(Dialog(PreferencesTab.Player, PreferencesTab.Plugins));
        Assert.Empty(_built);

        Select(window, "Plugins");
        Select(window, "General");
        Select(window, "Plugins");

        Assert.Equal([PreferencesTab.Plugins], _built.Select(s => s.Tab));
        window.Close();
    }

    [AvaloniaFact]
    public void A_request_can_open_the_dialog_showing_a_single_tab()
    {
        var window = Show(Dialog(PreferencesTab.Player, PreferencesTab.Plugins), PreferencesTab.Plugins);

        Assert.Equal(["Plugins"], TabNames(window));
        Assert.Equal("Plugins", SelectedTab(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_buttons_are_apply_save_as_the_default_and_close_as_the_cancel()
    {
        var window = Show(Dialog());

        Assert.Equal("Apply", Part<Button>(window, "ApplyButton").Content);
        var save = Part<Button>(window, "SaveButton");
        Assert.Equal("Save", save.Content);
        Assert.True(save.IsDefault);
        var close = Part<Button>(window, "CloseButton");
        Assert.Equal("Close", close.Content);
        Assert.True(close.IsCancel);
        window.Close();
    }

    [AvaloniaFact]
    public void Enter_saves_and_closes()
    {
        var window = Show(Dialog(PreferencesTab.Player));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        Press(window, Key.Enter);

        Assert.False(window.IsVisible);
        Assert.Equal("changed", _settings.Get(PlayerSetting));
    }

    [AvaloniaFact]
    public void Escape_closes_without_a_question_when_nothing_changed()
    {
        var window = Show(Dialog());

        Press(window, Key.Escape);

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public void Closing_with_changes_asks_whether_to_save_and_cancel_keeps_the_dialog_open()
    {
        var window = Show(Dialog(PreferencesTab.Player));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        Click(Part<Button>(window, "CloseButton"));

        var prompt = Prompt(window);
        Assert.NotNull(prompt);
        Assert.Equal("One or more values have been amended - do you want to save the changes?", prompt.Text);
        Assert.Equal(["Yes", "No", "Cancel"], prompt.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string));
        Answer(window, "CancelButton");
        Assert.True(window.IsVisible);
        Assert.Null(Prompt(window));
        Assert.Equal("good", _settings.Get(PlayerSetting));
        window.Close();
        Answer(window, "NoButton");
    }

    [AvaloniaFact]
    public void No_discards_the_changes_and_closes()
    {
        var window = Show(Dialog(PreferencesTab.Player));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        Press(window, Key.Escape);
        Answer(window, "NoButton");

        Assert.False(window.IsVisible);
        Assert.Equal("good", _settings.Get(PlayerSetting));
    }

    [AvaloniaFact]
    public void Yes_saves_the_changes_and_closes()
    {
        var window = Show(Dialog(PreferencesTab.Player));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        window.Close();
        Answer(window, "YesButton");

        Assert.False(window.IsVisible);
        Assert.Equal("changed", _settings.Get(PlayerSetting));
    }

    [AvaloniaFact]
    public void Apply_keeps_the_dialog_open_and_puts_the_changes_in_place()
    {
        var window = Show(Dialog(PreferencesTab.Player));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        Click(Part<Button>(window, "ApplyButton"));

        Assert.True(window.IsVisible);
        Assert.Equal("changed", _settings.Get(PlayerSetting));
        Press(window, Key.Escape); // nothing is left unsaved, so no question
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public void Save_with_an_invalid_value_on_a_visited_tab_selects_the_first_such_tab_and_saves_nothing()
    {
        var window = Show(Dialog(PreferencesTab.Player, PreferencesTab.Plugins));
        Select(window, "Plugins");
        SetTestValue(window, PreferencesTab.Plugins, "bad");
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "bad");
        Select(window, "General");

        Click(Part<Button>(window, "SaveButton"));

        Assert.True(window.IsVisible);
        Assert.Equal("Player", SelectedTab(window));
        Assert.Equal("good", _settings.Get(PlayerSetting));
        Assert.Equal("good", _settings.Get(PluginsSetting));

        Click(Part<Button>(window, "ApplyButton"));
        Assert.Equal("good", _settings.Get(PlayerSetting));
        window.Close();
        Answer(window, "NoButton");
    }

    [AvaloniaFact]
    public void An_invalid_value_on_an_unvisited_tab_never_blocks_save()
    {
        _settings.Set(PluginsSetting, "bad");
        var window = Show(Dialog(PreferencesTab.Player, PreferencesTab.Plugins));
        Select(window, "Player");
        SetTestValue(window, PreferencesTab.Player, "changed");

        Click(Part<Button>(window, "SaveButton"));

        Assert.False(window.IsVisible);
        Assert.Equal("changed", _settings.Get(PlayerSetting));
    }

    [AvaloniaFact]
    public void Ctrl_tab_and_ctrl_shift_tab_cycle_the_visible_tabs_with_wrap_around()
    {
        var window = Show(Dialog([PreferencesTab.Player, PreferencesTab.Plugins], hidden: [PreferencesTab.Layout1]));

        Press(window, Key.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("Plugins", SelectedTab(window));
        Press(window, Key.Tab, RawInputModifiers.Control);
        Assert.Equal("General", SelectedTab(window));
        Press(window, Key.Tab, RawInputModifiers.Control);
        Assert.Equal("Player", SelectedTab(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_dialog_opens_on_the_tab_last_used_in_this_session()
    {
        var dialog = Dialog(PreferencesTab.Player, PreferencesTab.Plugins);
        var window = Show(dialog);
        Select(window, "Plugins");
        window.Close();

        var again = Show(dialog);

        Assert.Equal("Plugins", SelectedTab(again));
        again.Close();
        Assert.Equal("General", SelectedTab(Show(Dialog(PreferencesTab.Player, PreferencesTab.Plugins))));
    }

    [AvaloniaFact]
    public void The_dialog_reopens_where_it_was_left_kept_as_ui_state()
    {
        var window = Show(Dialog());
        window.Position = new PixelPoint(210, 130);
        window.Close();

        Assert.Equal(new WindowPosition(210, 130), _settings.Get(UiStateSettings.PreferencesWindowPosition));
        var again = Show(Dialog());
        Assert.Equal(new PixelPoint(210, 130), again.Position);
        again.Close();
    }

    [AvaloniaFact]
    public void The_general_tab_picks_the_language_from_the_listed_ones()
    {
        var window = Show(Dialog());

        var picker = Part<ComboBox>(window, "LanguagePicker");

        Assert.Equal(["English", "Pseudo-locale"], picker.Items.OfType<Language>().Select(l => l.Name));
        Assert.Equal("en", Assert.IsType<Language>(picker.SelectedItem).Tag);
        window.Close();
    }

    [AvaloniaFact]
    public void A_language_change_turns_apply_into_a_bold_restart_and_back_when_undone()
    {
        var window = Show(Dialog());
        var apply = Part<Button>(window, "ApplyButton");
        var picker = Part<ComboBox>(window, "LanguagePicker");

        picker.SelectedItem = Languages.PseudoLocale;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Restart", apply.Content);
        Assert.Equal(FontWeight.Bold, apply.FontWeight);

        picker.SelectedItem = Languages.English;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Apply", apply.Content);
        Assert.Equal(FontWeight.Normal, apply.FontWeight);
        window.Close();
    }

    [AvaloniaFact]
    public void Restart_saves_and_restarts_kitara()
    {
        var window = Show(Dialog());
        Part<ComboBox>(window, "LanguagePicker").SelectedItem = Languages.PseudoLocale;
        Dispatcher.UIThread.RunJobs();

        Click(Part<Button>(window, "ApplyButton"));

        Assert.Equal(["restart"], _exit.Calls);
        Assert.Equal("en-XA", _settings.Get(_languages.Setting));
        Assert.Contains("en-XA", File.ReadAllText(Path.Combine(_folder, SettingsStore.PreferencesFileName)));
        window.Close();
    }
}

[JsonSerializable(typeof(string))]
internal sealed partial class TestJson : JsonSerializerContext;
