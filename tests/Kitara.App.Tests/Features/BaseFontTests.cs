using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The base font, headless: the font <b>Preferences</b> in a real settings store, and the main
/// window with the Preferences dialog open over it. The tests draw with the bundled Inter, which
/// is the headless platform's default font, so the <b>Default</b> shows as Inter here. Each test puts
/// the <b>Default</b> font back when it ends, since the font is application-wide.
/// </summary>
public sealed class BaseFontTests : PlaybackTestBase
{
    private readonly SettingsStore _settings;
    private readonly MainWindowViewModel _viewModel;

    public BaseFontTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
    }

    public override void Dispose()
    {
        BaseFont.Show(Application.Current!.Resources, FontSettings.Family.Default, FontSettings.Size.Default);
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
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

    private BaseFont Start() => new(Application.Current!.Resources, _settings);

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

    private static ComboBox FamilyPicker(PreferencesWindow window) => Part<ComboBox>(window, "FontFamilyPicker");

    private static ComboBox SizePicker(PreferencesWindow window) => Part<ComboBox>(window, "FontSizePicker");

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

    /// <summary>What the closed picker shows.</summary>
    private static string? Shown(ComboBox picker) => picker.SelectionBoxItem as string;

    [AvaloniaFact]
    public void A_size_change_applies_at_once_to_every_open_window_and_rows_follow()
    {
        using var font = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        var list = Part<TrackListView>(window, "TrackList");
        var rowAt9 = list.RowHeight;
        var playerBarAt9 = Part<Border>(window, "PlayerBar").Bounds.Height;

        _settings.Set(FontSettings.Size, 18.0);
        Dispatcher.UIThread.RunJobs();

        // 18 pt is 24 px, twice the 12 px of 9 pt.
        Assert.Equal(24, window.FontSize);
        Assert.Equal(24, preferences.FontSize);
        Assert.InRange(list.RowHeight / rowAt9, 1.8, 2.2);
        Assert.InRange(Part<Border>(window, "PlayerBar").Bounds.Height / playerBarAt9, 1.8, 2.2);

        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void A_family_change_applies_at_once_to_every_open_window()
    {
        using var font = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        var family = TestAppBuilder.HebrewFallback;

        _settings.Set(FontSettings.Family, family.ToString());
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(family, window.FontFamily);
        Assert.Equal(family, Part<TrackListView>(window, "TrackList").GetValue(TextElement.FontFamilyProperty));
        Assert.Equal(family, preferences.FontFamily);
        Assert.Equal(family, Part<Button>(preferences, "SaveButton").FontFamily);

        _settings.Set(FontSettings.Family, "");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(FontFamily.Default, window.FontFamily);
        Assert.Equal(FontFamily.Default, preferences.FontFamily);

        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_default_is_the_OS_UI_font_at_9_pt()
    {
        using var font = Start();
        var window = ShowMainWindow();

        Assert.Equal("", _settings.Get(FontSettings.Family));
        Assert.Equal(9, _settings.Get(FontSettings.Size));
        Assert.Equal(FontFamily.Default, window.FontFamily);
        Assert.Equal(12, window.FontSize);
        window.Close();
    }

    [AvaloniaFact]
    public void A_stopped_font_no_longer_follows_the_settings()
    {
        var font = Start();
        font.Dispose();

        _settings.Set(FontSettings.Size, 18.0);

        Assert.Equal(12.0, Application.Current!.Resources[BaseFont.SizeKey]);
    }

    [AvaloniaFact]
    public void Layout_1_shows_the_font_after_the_theme_with_Default_first_then_the_installed_families()
    {
        using var font = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        SelectTab(preferences, "Layout (1)");

        // The list is long and its drop-down shows only some of it, so this reads the items listed.
        var families = FamilyPicker(preferences).Items.Cast<string>().ToList();
        Assert.Equal("Default", families[0]);
        var installed = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.CurrentCultureIgnoreCase);
        Assert.Equal(installed, families.Skip(1));
        Assert.Equal("Default", Shown(FamilyPicker(preferences)));
        Assert.Equal(["7", "8", "9", "10", "11", "12", "13", "14", "16", "18", "20"], ChoiceNames(SizePicker(preferences)));
        Assert.Equal("9", Shown(SizePicker(preferences)));
        // The font section stacks below the theme picker.
        Assert.True(FamilyPicker(preferences).TranslatePoint(default, preferences)!.Value.Y
            > Part<ComboBox>(preferences, "ThemeModePicker").TranslatePoint(default, preferences)!.Value.Y);

        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Choosing_a_font_in_Preferences_applies_on_Apply_and_is_kept()
    {
        using var font = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        SelectTab(preferences, "Layout (1)");
        var family = (string)FamilyPicker(preferences).Items[1]!;

        FamilyPicker(preferences).SelectedIndex = 1;
        SizePicker(preferences).SelectedIndex = 5; // 12 pt
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(12, window.FontSize); // the dialog edits a copy until Apply

        Click(Part<Button>(preferences, "ApplyButton"));

        Assert.Equal(16, window.FontSize);
        Assert.Equal(16, preferences.FontSize);
        Assert.Equal(family, window.FontFamily.Name);
        Assert.Equal(family, preferences.FontFamily.Name);
        preferences.Close();
        window.Close();

        // Kept across a restart: a store opened on the saved file reads it back.
        _settings.Save();
        var copy = Directory.CreateDirectory(Path.Combine(_folder, "settings-copy")).FullName;
        File.Copy(Path.Combine(_folder, "settings", "preferences.json"), Path.Combine(copy, "preferences.json"));
        using var reopened = SettingsStore.Open(copy, NullLogger<SettingsStore>.Instance);
        Assert.Equal(family, reopened.Get(FontSettings.Family));
        Assert.Equal(12, reopened.Get(FontSettings.Size));
    }

    [AvaloniaFact]
    public void Default_in_the_picker_puts_the_OS_UI_font_back()
    {
        _settings.Set(FontSettings.Family, TestAppBuilder.HebrewFallback.ToString());
        using var font = Start();
        var window = ShowMainWindow();
        var preferences = OpenPreferences(window);
        SelectTab(preferences, "Layout (1)");

        FamilyPicker(preferences).SelectedIndex = 0;
        Click(Part<Button>(preferences, "SaveButton"));

        Assert.Equal("", _settings.Get(FontSettings.Family));
        Assert.Equal(FontFamily.Default, window.FontFamily);
        window.Close();
    }

    [AvaloniaFact]
    public void A_size_out_of_range_in_a_hand_edited_file_draws_at_the_default_size()
    {
        _settings.Set(FontSettings.Size, 500.0);
        using var font = Start();
        var window = ShowMainWindow();

        Assert.Equal(12, window.FontSize);
        window.Close();
    }
}
