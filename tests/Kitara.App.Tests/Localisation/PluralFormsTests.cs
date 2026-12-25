using System.Globalization;
using Kitara.App.Localisation;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// Count messages formatted in a language with more plural forms than English: a test-only Polish
/// translation of a few strings (one, few, many and other).
/// </summary>
public sealed class PluralFormsTests
{
    [Theory]
    [InlineData(1, "1 plik")]
    [InlineData(2, "2 pliki")]
    [InlineData(5, "5 plików")]
    [InlineData(22, "22 pliki")]
    [InlineData(25, "25 plików")]
    public void Polish_files_take_the_form_for_their_count(int count, string expected)
    {
        using var _ = UiCulture.Use("pl-PL");

        Assert.Equal(expected, Message.Format(PluralSamples.Files, ("count", count)));
    }

    [Theory]
    [InlineData(1, "1 file")]
    [InlineData(2, "2 files")]
    [InlineData(22, "22 files")]
    public void English_files_take_one_or_other(int count, string expected)
    {
        using var _ = UiCulture.Use("en-GB");

        Assert.Equal(expected, Message.Format(PluralSamples.Files, ("count", count)));
    }

    [Theory]
    [InlineData(1, "1 file")]
    [InlineData(2, "2 files")]
    public void An_invariant_UI_culture_takes_the_English_forms(int count, string expected)
    {
        using var _ = UiCulture.Use(""); // Linux with LANG=C.UTF-8

        Assert.Equal(expected, Message.Format(PluralSamples.Files, ("count", count)));
    }

    [Fact]
    public void A_language_without_a_translation_falls_back_to_English_with_its_own_plural_rules()
    {
        using var _ = UiCulture.Use("de-DE");

        Assert.Equal("5 files could not be read", Message.Format(PluralSamples.FilesCouldNotBeRead, ("count", 5)));
    }
}
