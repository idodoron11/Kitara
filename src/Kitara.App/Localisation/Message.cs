using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Resources;
using Jeffijoe.MessageFormat;

namespace Kitara.App.Localisation;

/// <summary>
/// Formats ICU MessageFormat strings: the resource strings that hold a count or a choice
/// (<c>{count, plural, one {# file} other {# files}}</c>, <c>{kind, select, ...}</c>). Plural
/// forms and numbers follow the current UI culture, the language the message is written in, so a
/// translation picks the forms its own language needs.
/// </summary>
public static class Message
{
    // One formatter per culture: the culture fixes its plural rules, and it caches parsed patterns.
    private static readonly ConcurrentDictionary<CultureInfo, MessageFormatter> Formatters = new();

    // The language the resource files are written in (en-GB).
    private static readonly CultureInfo Neutral = CultureInfo.GetCultureInfo(
        typeof(Message).Assembly.GetCustomAttribute<NeutralResourcesLanguageAttribute>()!.CultureName);

    /// <summary>
    /// Formats <paramref name="pattern"/> with named arguments in the current UI culture. An invariant
    /// UI culture (Linux with <c>LANG=C</c> or <c>C.UTF-8</c>) reads the English resources, so it
    /// formats with English rules; the invariant culture's own plural rules know only "other" and
    /// would give "1 tracks".
    /// </summary>
    public static string Format(string pattern, params ReadOnlySpan<(string Name, object? Value)> arguments)
    {
        var culture = CultureInfo.CurrentUICulture;
        return Format(culture.Equals(CultureInfo.InvariantCulture) ? Neutral : culture, pattern, arguments);
    }

    /// <summary>Formats <paramref name="pattern"/> with named arguments in <paramref name="culture"/>.</summary>
    public static string Format(CultureInfo culture, string pattern, params ReadOnlySpan<(string Name, object? Value)> arguments)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(pattern);
        var values = new Dictionary<string, object?>(arguments.Length, StringComparer.Ordinal);
        foreach (var (name, value) in arguments) values[name] = value;
        return Formatters.GetOrAdd(culture, static c => new MessageFormatter(useCache: true, culture: c)).FormatMessage(pattern, values);
    }
}
