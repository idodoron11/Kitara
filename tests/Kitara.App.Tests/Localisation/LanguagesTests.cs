using System.Globalization;
using Kitara.App.Localisation;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Localisation;

/// <summary>The languages the picker offers, the language <b>Preference</b>'s <b>Default</b>, and the UI culture each language gives.</summary>
public sealed class LanguagesTests
{
    private static readonly Language Polish = new("pl", "Polski");

    private static CultureInfo Culture(string name) => CultureInfo.GetCultureInfo(name);

    [Fact]
    public void The_picker_lists_english_only_without_the_developer_switch()
    {
        var languages = Languages.For(Culture("en-US"), pseudoLocaleListed: false);

        Assert.Equal(["English"], languages.Choices.Select(l => l.Name));
    }

    [Fact]
    public void The_developer_switch_adds_the_pseudo_locale_to_the_picker()
    {
        var languages = Languages.For(Culture("en-US"), pseudoLocaleListed: true);

        Assert.Equal(["en", "en-XA"], languages.Choices.Select(l => l.Tag));
    }

    [Fact]
    public void The_language_is_a_general_preference_that_needs_a_restart()
    {
        var setting = Languages.For(Culture("en-US"), pseudoLocaleListed: false).Setting;

        Assert.Equal("general.language", setting.Id);
        Assert.Equal(SettingScope.Preferences, setting.Scope);
        Assert.Equal(PreferencesTab.General, setting.Tab);
        Assert.True(setting.RequiresRestart);
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("de-DE", "en")] // German is not shipped yet: English
    [InlineData("pl-PL", "pl")]
    [InlineData("pl", "pl")]
    public void The_default_is_the_os_language_when_kitara_has_it_else_english(string os, string expected)
    {
        var languages = new Languages(Culture(os), [Languages.English, Polish]);

        Assert.Equal(expected, languages.Setting.Default);
    }

    [Fact]
    public void The_pseudo_locale_is_never_the_default()
    {
        Assert.Equal("en", Languages.For(Culture("en-XA"), pseudoLocaleListed: true).Setting.Default);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-XA", "en")] // listed only under the developer switch
    [InlineData("fr", "en")] // not shipped
    [InlineData("", "en")]
    public void A_stored_language_the_picker_does_not_list_reads_as_the_default(string stored, string expected)
    {
        var languages = Languages.For(Culture("en-US"), pseudoLocaleListed: false);

        Assert.Equal(expected, languages.Resolve(stored).Tag);
    }

    [Theory]
    [InlineData("en-US", "en", "en-US")] // the OS's own variant of the language keeps its formats
    [InlineData("de-DE", "en", "en")]
    [InlineData("en-US", "en-XA", "en-XA")]
    [InlineData("pl-PL", "pl", "pl-PL")]
    [InlineData("en-US", "pl", "pl")]
    public void A_language_gives_the_os_culture_when_the_os_speaks_it_else_its_own(string os, string language, string expected)
    {
        var languages = new Languages(Culture(os), [Languages.English, Polish, Languages.PseudoLocale]);

        Assert.Equal(expected, languages.UiCultureOf(languages.Resolve(language)).Name);
    }

    [Fact]
    public void At_start_up_the_stored_language_gives_the_ui_culture()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kitara-languages-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var settings = SettingsStore.Open(folder, NullLogger<SettingsStore>.Instance);
            var listed = Languages.For(Culture("en-US"), pseudoLocaleListed: true);
            Assert.Equal("en-US", listed.UiCultureFor(settings).Name);

            settings.Set(listed.Setting, "en-XA");
            Assert.Equal("en-XA", listed.UiCultureFor(settings).Name);
            // Without the developer switch, the stored pseudo-locale is not used.
            Assert.Equal("en-US", Languages.For(Culture("en-US"), pseudoLocaleListed: false).UiCultureFor(settings).Name);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
