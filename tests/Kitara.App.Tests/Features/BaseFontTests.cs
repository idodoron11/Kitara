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
        _viewModel = new MainWindowViewModel(_player, _library);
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
            Preferences = new PreferencesDialog(_settings, () => [new LanguageSection(languages), new ThemeModeSection()], new NoExit()),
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
}
