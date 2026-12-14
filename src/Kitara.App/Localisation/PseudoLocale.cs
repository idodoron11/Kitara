using System.Globalization;

namespace Kitara.App.Localisation;

/// <summary>
/// The pseudo-locale: every string accented, at least 40 % longer and in brackets, generated at
/// build from the English strings. A developer shows Kitara in it to check that longer
/// translations fit and that no string is hard-coded. Only the developer switch selects it.
/// </summary>
public static class PseudoLocale
{
    /// <summary>The developer switch: set to 1, Kitara starts in the pseudo-locale.</summary>
    public const string SwitchVariableName = "KITARA_PSEUDO_LOCALE";

    /// <summary>
    /// The pseudo-locale's culture, en-XA: English plural rules, numbers and dates, left to right.
    /// </summary>
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("en-XA");

    /// <summary>The pseudo-locale when the developer switch's value is 1; otherwise null.</summary>
    public static CultureInfo? FromSwitch(string? value) => value == "1" ? Culture : null;
}
