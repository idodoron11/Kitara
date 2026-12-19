using System.Collections;
using System.Globalization;
using System.Resources;
using Kitara.App.Localisation;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// The pseudo-locale, generated at build from the English strings: every string is longer by at
/// least 40 %, has accented letters instead of plain ones, and keeps its ICU arguments, so a
/// window shown in it proves that longer translations fit and that no string is hard-coded.
/// </summary>
public sealed class PseudoLocaleTests
{
    public static TheoryData<string> Resources { get; } = new(["Strings", "CommandLabels", "MenuLabels"]);

    private static ResourceManager ManagerOf(string resource) => resource switch
    {
        "Strings" => Strings.ResourceManager,
        "CommandLabels" => CommandLabels.ResourceManager,
        _ => MenuLabels.ResourceManager,
    };

    private static IEnumerable<(string Key, string English, string Pseudo)> Pairs(string resource)
    {
        var manager = ManagerOf(resource);
        var english = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        // Only the pseudo-locale's own strings, never the English fallback.
        var pseudo = manager.GetResourceSet(PseudoLocale.Culture, createIfNotExists: true, tryParents: false);
        Assert.NotNull(pseudo);
        foreach (DictionaryEntry entry in english)
        {
            var key = (string)entry.Key;
            yield return (key, (string)entry.Value!, pseudo.GetString(key) ?? throw new Xunit.Sdk.XunitException($"{resource}: {key} has no pseudo-locale string"));
        }
    }

    // Every argument a number: the formatted text then holds no letter that came from an argument.
    private static string Formatted(CultureInfo culture, string message, IEnumerable<string> arguments) =>
        Message.Format(culture, message, [.. arguments.Distinct().Select(name => (name, (object?)3))]);

    [Theory]
    [MemberData(nameof(Resources))]
    public void Every_string_is_accented_and_at_least_40_percent_longer(string resource)
    {
        var english = CultureInfo.GetCultureInfo("en-GB");
        Assert.All(Pairs(resource), pair =>
        {
            var arguments = ResourceFilesTests.Arguments(pair.English).ToList();
            var plain = Formatted(english, pair.English, arguments);
            var pseudo = Formatted(PseudoLocale.Culture, pair.Pseudo, arguments);

            Assert.True(pseudo.Length >= plain.Length * 1.4, $"{pair.Key}: \"{pseudo}\" is not 40 % longer than \"{plain}\"");
            Assert.DoesNotMatch("[A-Za-z]", pseudo);
        });
    }

    [Theory]
    [MemberData(nameof(Resources))]
    public void Every_string_keeps_its_ICU_arguments(string resource)
    {
        Assert.All(Pairs(resource), pair =>
            Assert.Equal(
                ResourceFilesTests.Arguments(pair.English).Order(StringComparer.Ordinal),
                ResourceFilesTests.Arguments(pair.Pseudo).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_count_keeps_its_English_plural_forms()
    {
        var one = Message.Format(PseudoLocale.Culture, PseudoString("ScanSummary"), ("added", 1));
        var three = Message.Format(PseudoLocale.Culture, PseudoString("ScanSummary"), ("added", 3));

        Assert.StartsWith("[1 ", one, StringComparison.Ordinal);
        Assert.StartsWith("[3 ", three, StringComparison.Ordinal);
        Assert.NotEqual(one[3..], three[3..]); // track, tracks
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_developer_switch_selects_the_pseudo_locale(string? value, bool selected) =>
        Assert.Equal(selected ? PseudoLocale.Culture : null, PseudoLocale.FromSwitch(value));

    private static string PseudoString(string key) => Strings.ResourceManager.GetString(key, PseudoLocale.Culture)!;
}
