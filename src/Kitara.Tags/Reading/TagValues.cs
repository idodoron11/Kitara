using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kitara.Fields;

namespace Kitara.Tags.Reading;

/// <summary>Cleaning of tag text on read (storage model: control characters stripped).</summary>
internal static class TagText
{
    /// <summary>
    /// The text without control characters (line breaks and tabs kept in multi-line fields) and
    /// without surrounding white space; null when nothing is left.
    /// </summary>
    public static string? Clean(string? text, bool multiline)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var clean = text;
        if (text.Any(char.IsControl))
        {
            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (!char.IsControl(c) || (multiline && c is '\n' or '\r' or '\t')) builder.Append(c);
            }

            clean = builder.ToString();
        }

        clean = clean.Trim();
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>The fields whose text may hold line breaks.</summary>
    public static bool IsMultiline(FieldCode code) =>
        code is FieldCode.Comment or FieldCode.Lyrics or FieldCode.SynchronisedLyrics or FieldCode.MusicianCredits;
}

/// <summary>Parsing of the text forms numbers, dates and flags take in tags.</summary>
internal static partial class TagValues
{
    public static bool TryParseNumber(string text, out double number)
    {
        var trimmed = text.Trim();
        if (trimmed.EndsWith("dB", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^2].TrimEnd();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    /// <summary>"7", "7/12" or "/12": the number and the total, either possibly absent.</summary>
    public static bool TryParsePair(string text, out double? number, out double? total)
    {
        number = total = null;
        var match = PairPattern().Match(text);
        if (!match.Success || (!match.Groups[1].Success && !match.Groups[2].Success)) return false;
        if (match.Groups[1].Success) number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (match.Groups[2].Success) total = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>"1966", "1966-05", "1966-05-12" and "1966-05-12T10:30[:00][Z]", with the precision they carry.</summary>
    public static bool TryParseDate(string text, out FieldValue value)
    {
        value = FieldValue.Empty;
        var match = DatePattern().Match(text.Trim());
        if (!match.Success) return false;
        int Part(int group, int fallback) =>
            match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : fallback;
        var year = Part(1, 0);
        int month = Part(2, 1), day = Part(3, 1), hour = Part(4, 0), minute = Part(5, 0), second = Part(6, 0);
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        var precision = match.Groups[4].Success ? DatePrecision.Full
            : match.Groups[3].Success ? DatePrecision.Day
            : match.Groups[2].Success ? DatePrecision.Month
            : DatePrecision.Year;
        value = FieldValue.FromDate(new DateTime(year, month, day, hour, minute, second), precision);
        return true;
    }

    public static bool TryParseBoolean(string text, out bool flag)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "1" or "true" or "yes":
                flag = true;
                return true;
            case "0" or "false" or "no":
                flag = false;
                return true;
            default:
                flag = false;
                return false;
        }
    }

    /// <summary>
    /// An Opus R128 gain (RFC 7845: Q7.8 fixed point dB, relative to -23 LUFS) as a ReplayGain
    /// value (relative to -18 LUFS, i.e. 5 dB louder).
    /// </summary>
    public static bool TryParseR128(string text, out double gain)
    {
        gain = 0;
        if (!int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var q78)) return false;
        gain = q78 / 256.0 + 5;
        return true;
    }

    /// <summary>A genre: an ID3v1 genre number ("17" or "(17)") becomes its name; other text is kept.</summary>
    public static string Genre(string text)
    {
        var number = text.Trim();
        if (number.Length > 2 && number[0] == '(' && number[^1] == ')') number = number[1..^1];
        if (number.Length is > 0 and <= 3 && number.All(char.IsAsciiDigit) && TagLib.Genres.IndexToAudio(number) is { } name)
        {
            return name;
        }

        return text;
    }

    [GeneratedRegex(@"^\s*(\d+)?\s*(?:/\s*(\d+)\s*)?$")]
    private static partial Regex PairPattern();

    [GeneratedRegex(@"^(\d{4})(?:-(\d{1,2})(?:-(\d{1,2})(?:[T ](\d{1,2}):(\d{2})(?::(\d{2}))?\S*)?)?)?$")]
    private static partial Regex DatePattern();
}

/// <summary>The four rating scales a file can carry, read into the Rating field's 0-100 (steps of 10).</summary>
internal static class Ratings
{
    /// <summary>The POPM byte for each half star, from no rating (0) to five stars (255).</summary>
    private static readonly Dictionary<byte, int> PopmBytes = new()
    {
        [0] = 0, [13] = 10, [1] = 20, [54] = 30, [64] = 40, [118] = 50,
        [128] = 60, [186] = 70, [196] = 80, [242] = 90, [255] = 100,
    };

    /// <summary>
    /// A POPM rating byte: the half-star bytes map exactly; any other byte falls in the whole-star
    /// band other players use (1-31 one star, 32-95 two, 96-159 three, 160-223 four, 224-255 five).
    /// </summary>
    public static int FromPopm(byte value) =>
        PopmBytes.TryGetValue(value, out var rating) ? rating
        : value switch
        {
            <= 31 => 20,
            <= 95 => 40,
            <= 159 => 60,
            <= 223 => 80,
            _ => 100,
        };

    /// <summary>A 0-100 rating (stars × 20), rounded to the nearest half star; null outside 0-100.</summary>
    public static int? FromHundred(string text) =>
        TagValues.TryParseNumber(text, out var value) && value is >= 0 and <= 100
            ? (int)Math.Round(value / 10, MidpointRounding.AwayFromZero) * 10
            : null;

    /// <summary>
    /// A Windows Media rating: 1→20, 25→40, 50→60, 75→80, 99→100 (LT-26); values between go to the
    /// nearest of those; 0 and values over 99 are no rating.
    /// </summary>
    public static int? FromWmp(double value) => value switch
    {
        < 1 or > 99 => null,
        < 13 => 20,
        < 38 => 40,
        < 63 => 60,
        < 87 => 80,
        _ => 100,
    };
}

/// <summary>
/// The splitting of <b>Multi-value field</b> text into values (storage model, decision 3): Keywords
/// on <c>,</c> and <c>;</c>, every other Multi-value field on <c>;</c>; parts trimmed and empty parts
/// dropped. <c>/</c> never splits ("AC/DC" is one artist).
/// </summary>
internal static class ValueLists
{
    private static readonly char[] Semicolon = [';'];
    private static readonly char[] CommaOrSemicolon = [',', ';'];

    /// <summary>The values split for <paramref name="code"/>; the values unchanged when it is not a Multi-value field.</summary>
    public static IReadOnlyList<string?> Split(FieldCode code, IReadOnlyList<string?> values)
    {
        if (!FieldRegistry.Get(code).IsMultiValue) return values;
        var separators = code == FieldCode.Keywords ? CommaOrSemicolon : Semicolon;
        var parts = new List<string?>(values.Count);
        foreach (var value in values)
        {
            if (value is null) continue;
            parts.AddRange(value.Split(separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }

        return parts;
    }
}
