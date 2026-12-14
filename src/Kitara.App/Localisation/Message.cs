using System.Collections.Concurrent;
using System.Globalization;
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

    /// <summary>Formats <paramref name="pattern"/> with named arguments in the current UI culture.</summary>
    public static string Format(string pattern, params ReadOnlySpan<(string Name, object? Value)> arguments) =>
        Format(CultureInfo.CurrentUICulture, pattern, arguments);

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
