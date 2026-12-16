using System.Globalization;
using System.Text.Json.Serialization;
using Kitara.Settings;

namespace Kitara.App.Localisation;

/// <summary>A language Kitara's interface can be shown in.</summary>
/// <param name="Tag">Its stable name, kept in the preferences file: a culture name such as <c>en</c>.</param>
/// <param name="Name">Its name as the picker shows it, written in the language itself, so it is never translated.</param>
public sealed record Language(string Tag, string Name)
{
    public CultureInfo Culture => CultureInfo.GetCultureInfo(Tag);
}

/// <summary>
/// The languages the Preferences dialog offers, and the language <b>Preference</b>: a change takes
/// effect at the next start, because every window reads its strings once. Its <b>Default</b> is the
/// OS's language when Kitara has it, else English.
/// </summary>
public sealed class Languages
{
    private readonly CultureInfo _os;

    /// <summary>The source language: British English, the language of the resource files.</summary>
    public static Language English { get; } = new("en", "English");

    /// <summary>The developers' pseudo-locale (see <see cref="Localisation.PseudoLocale"/>).</summary>
    public static Language PseudoLocale { get; } = new(Localisation.PseudoLocale.Culture.Name, "Pseudo-locale");

    /// <summary>The languages shipped: English only, until the first translations arrive.</summary>
    private static readonly IReadOnlyList<Language> Shipped = [English];

    /// <param name="os">The OS's interface language, which picks the <b>Default</b>.</param>
    /// <param name="choices">The languages offered, English first; a language with no region also covers its regional variants.</param>
    public Languages(CultureInfo os, IReadOnlyList<Language> choices)
    {
        ArgumentNullException.ThrowIfNull(os);
        ArgumentNullException.ThrowIfNull(choices);
        _os = os;
        Choices = choices;
        var @default = choices.FirstOrDefault(l => l.Culture.IsNeutralCulture && Speaks(os, l.Culture)) ?? English;
        Setting = Kitara.Settings.Setting.Preference("general.language", @default.Tag, LanguagesJson.Default.String, PreferencesTab.General, requiresRestart: true);
    }

    /// <summary>The shipped languages for an OS language, with the pseudo-locale added when <paramref name="pseudoLocaleListed"/>.</summary>
    public static Languages For(CultureInfo os, bool pseudoLocaleListed) =>
        new(os, pseudoLocaleListed ? [.. Shipped, PseudoLocale] : Shipped);

    /// <summary>The languages for this run of Kitara: the OS's language now, and the developer switch.</summary>
    public static Languages ForThisProcess() =>
        For(CultureInfo.CurrentUICulture, Localisation.PseudoLocale.FromSwitch(Environment.GetEnvironmentVariable(Localisation.PseudoLocale.SwitchVariableName)) is not null);

    /// <summary>The languages the picker lists, in order.</summary>
    public IReadOnlyList<Language> Choices { get; }

    /// <summary>The language <b>Preference</b>, holding a <see cref="Language.Tag"/>.</summary>
    public Setting<string> Setting { get; }

    /// <summary>The listed language with this tag; one not listed (not shipped, or the pseudo-locale without its switch) reads as the <b>Default</b>.</summary>
    public Language Resolve(string tag) =>
        Choices.FirstOrDefault(l => l.Tag == tag) ?? Choices.FirstOrDefault(l => l.Tag == Setting.Default) ?? English;

    /// <summary>The UI culture of the language stored in <paramref name="settings"/>: what Kitara shows from its start.</summary>
    public CultureInfo UiCultureFor(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return UiCultureOf(Resolve(settings.Get(Setting)));
    }

    /// <summary>
    /// The UI culture that shows <paramref name="language"/>: the OS's own culture when it is a
    /// variant of that language (so en-US keeps its formats and later its own strings), else the
    /// language's culture.
    /// </summary>
    public CultureInfo UiCultureOf(Language language)
    {
        ArgumentNullException.ThrowIfNull(language);
        return language.Culture.IsNeutralCulture && Speaks(_os, language.Culture) ? _os : language.Culture;
    }

    /// <summary>Whether <paramref name="culture"/> is <paramref name="language"/> or one of its variants.</summary>
    private static bool Speaks(CultureInfo culture, CultureInfo language)
    {
        for (var c = culture; !c.Equals(CultureInfo.InvariantCulture); c = c.Parent)
        {
            if (c.Equals(language)) return true;
        }
        return false;
    }
}

/// <summary>The source-generated serialiser of the language setting (no reflection).</summary>
[JsonSerializable(typeof(string))]
internal sealed partial class LanguagesJson : JsonSerializerContext;
