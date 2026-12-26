using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The active <b>Theme</b>, headless: the <b>Theme mode</b> in a real settings store, the OS
/// light/dark signal faked, and the main window with the Preferences dialog open over it. Each
/// test puts Kitara Light back when it ends, since the theme is application-wide.
/// </summary>
public sealed class ThemeSwitchingTests : PlaybackTestBase
{
    private readonly SettingsStore _settings;
    private readonly FakeSystemTheme _system = new();
    private readonly MainWindowViewModel _viewModel;

    public ThemeSwitchingTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
    }

    public override void Dispose()
    {
        ActiveTheme.Show(Application.Current!.Resources, BuiltInTheme.KitaraLight);
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    private sealed class FakeSystemTheme : ISystemTheme
    {
        private bool _isDark;

        public bool IsDark
        {
            get => _isDark;
            set
            {
                _isDark = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? Changed;

        public bool HasListeners => Changed is not null;
    }

    private sealed class NoExit : IApplicationExit
    {
        public void Exit()
        {
        }

        public void Restart()
        {
        }
    }

    private ActiveTheme Start() => new(Application.Current!.Resources, _settings, _system);

    private MainWindow ShowMainWindow()
    {
        var languages = Languages.For(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: false);
        var window = new MainWindow
        {
            DataContext = _viewModel,
            Width = 1280,
            Height = 800,
            Preferences = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new LanguageSection(languages), new ThemeModeSection(), new FontSection()]),
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static PreferencesWindow OpenPreferences(MainWindow window)
    {
        _ = window.Commands.RunAsync("EditPreferences");
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static T Part<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static TabControl Tabs(PreferencesWindow window) => Part<TabControl>(window, "Tabs");

    private static void SelectTab(PreferencesWindow window, string name)
    {
        Tabs(window).SelectedItem = Tabs(window).Items.OfType<TabItem>().Single(t => (string?)t.Header == name);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static ComboBox ModePicker(PreferencesWindow window) => Part<ComboBox>(window, "ThemeModePicker");

    private static IReadOnlyList<string?> ChoiceNames(ComboBox picker)
    {
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var names = picker.GetLogicalChildren().OfType<ComboBoxItem>()
            .Select(item => item.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text).ToList();
        picker.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();
        return names;
    }

    private static ThemeVariantScope ContentScope(Window window) =>
        window.GetVisualDescendants().OfType<ThemeVariantScope>().First();

    private static Color Token(IReadOnlyList<ThemeToken> tokens, string key) => tokens.Single(t => t.Key == key).Color;

    [AvaloniaFact]
    public void Kitara_Light_is_the_default()
    {
        using var theme = Start();
        var window = ShowMainWindow();

        Assert.Equal(ThemeMode.KitaraLight, _settings.Get(ThemeSettings.Mode));
        Assert.Equal(BuiltInTheme.KitaraLight, theme.Current);
        Assert.Equal(ThemeVariant.Light, ContentScope(window).ActualThemeVariant);
        window.Close();
    }

    [AvaloniaFact]
    public void A_theme_change_updates_the_main_window_and_an_open_dialog_in_the_same_frame()
    {
        using var theme = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);

        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraDark);

        // Before any queued work runs: both windows are already Dark, so the next frame draws both.
        Assert.Equal(ThemeVariant.Dark, ContentScope(window).ActualThemeVariant);
        Assert.Equal(ThemeVariant.Dark, ContentScope(preferences).ActualThemeVariant);
        // Still Dark at the window level: the caption buttons stay light.
        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        Assert.Equal(ThemeVariant.Dark, preferences.ActualThemeVariant);

        var main = RenderedFrame.Capture(window);
        var dialog = RenderedFrame.Capture(preferences);
        Assert.True(RenderedFrame.Near(Token(KitaraDark.Tokens, "K.ContentBg"), main[20, main.Height - 80]), $"main window content is {main[20, main.Height - 80]}");
        Assert.True(RenderedFrame.Near(Token(KitaraDark.Tokens, "K.PlayerBg"), main[main.Width - 4, main.Height - 4]), $"player bar is {main[main.Width - 4, main.Height - 4]}");
        Assert.True(RenderedFrame.Near(Token(KitaraDark.Tokens, "K.PreferencesBg"), dialog[4, dialog.Height - 4]), $"dialog is {dialog[4, dialog.Height - 4]}");

        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraLight);
        Assert.Equal(ThemeVariant.Light, ContentScope(window).ActualThemeVariant);
        Assert.Equal(ThemeVariant.Light, ContentScope(preferences).ActualThemeVariant);
        main = RenderedFrame.Capture(window);
        Assert.True(RenderedFrame.Near(Token(KitaraLight.Tokens, "K.PlayerBg"), main[main.Width - 4, main.Height - 4]), $"player bar is {main[main.Width - 4, main.Height - 4]}");

        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Layout_1_shows_the_theme_mode_with_its_three_choices()
    {
        using var theme = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);

        Assert.Equal(["General", "Layout (1)"], Tabs(preferences).Items.OfType<TabItem>().Select(t => t.Header as string));
        SelectTab(preferences, "Layout (1)");
        var picker = ModePicker(preferences);
        Assert.Equal(["Kitara Light", "Kitara Dark", "Follow system"], ChoiceNames(picker));
        Assert.Equal(0, picker.SelectedIndex);

        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Choosing_Kitara_Dark_in_Preferences_switches_on_Apply_and_is_kept()
    {
        using var theme = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        SelectTab(preferences, "Layout (1)");

        ModePicker(preferences).SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BuiltInTheme.KitaraLight, theme.Current); // the dialog edits a copy until Apply

        Click(Part<Button>(preferences, "ApplyButton"));

        Assert.Equal(BuiltInTheme.KitaraDark, theme.Current);
        Assert.Equal(ThemeVariant.Dark, ContentScope(window).ActualThemeVariant);
        Assert.Equal(ThemeVariant.Dark, ContentScope(preferences).ActualThemeVariant);
        Assert.Equal(ThemeMode.KitaraDark, _settings.Get(ThemeSettings.Mode));
        preferences.Close();
        window.Close();

        // Kept across a restart: a store opened on the saved file reads it back.
        _settings.Save();
        var copy = Directory.CreateDirectory(Path.Combine(_folder, "settings-copy")).FullName;
        File.Copy(Path.Combine(_folder, "settings", "preferences.json"), Path.Combine(copy, "preferences.json"));
        using var reopened = SettingsStore.Open(copy, NullLogger<SettingsStore>.Instance);
        Assert.Equal(ThemeMode.KitaraDark, reopened.Get(ThemeSettings.Mode));
    }

    [AvaloniaFact]
    public void Follow_system_takes_the_OS_theme_at_start_up()
    {
        _settings.Set(ThemeSettings.Mode, ThemeMode.FollowSystem);
        _system.IsDark = true;

        using var theme = Start();
        var window = ShowMainWindow();

        Assert.Equal(BuiltInTheme.KitaraDark, theme.Current);
        Assert.Equal(ThemeVariant.Dark, ContentScope(window).ActualThemeVariant);
        window.Close();
    }

    [AvaloniaFact]
    public void Follow_system_switches_at_once_when_the_OS_does()
    {
        _settings.Set(ThemeSettings.Mode, ThemeMode.FollowSystem);
        using var theme = Start();
        var window = ShowMainWindow();
        Assert.Equal(ThemeVariant.Light, ContentScope(window).ActualThemeVariant);

        _system.IsDark = true;
        Assert.Equal(BuiltInTheme.KitaraDark, theme.Current);
        Assert.Equal(ThemeVariant.Dark, ContentScope(window).ActualThemeVariant);

        _system.IsDark = false;
        Assert.Equal(BuiltInTheme.KitaraLight, theme.Current);
        Assert.Equal(ThemeVariant.Light, ContentScope(window).ActualThemeVariant);
        window.Close();
    }

    [AvaloniaFact]
    public void Choosing_follow_system_takes_the_OS_theme_at_once()
    {
        _system.IsDark = true;
        using var theme = Start();
        Assert.Equal(BuiltInTheme.KitaraLight, theme.Current);

        _settings.Set(ThemeSettings.Mode, ThemeMode.FollowSystem);

        Assert.Equal(BuiltInTheme.KitaraDark, theme.Current);
    }

    [AvaloniaFact]
    public void A_fixed_theme_ignores_the_OS()
    {
        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraLight);
        using var theme = Start();

        _system.IsDark = true;
        Assert.Equal(BuiltInTheme.KitaraLight, theme.Current);

        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraDark);
        _system.IsDark = false;
        Assert.Equal(BuiltInTheme.KitaraDark, theme.Current);
    }

    [AvaloniaFact]
    public void A_stopped_theme_no_longer_listens()
    {
        var theme = Start();
        Assert.True(_system.HasListeners);

        theme.Dispose();

        Assert.False(_system.HasListeners);
    }
}
