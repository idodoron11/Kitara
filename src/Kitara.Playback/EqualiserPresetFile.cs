using System.Globalization;
using System.Text;
using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>
/// The text of an <c>.sde</c> file, Winamp's format for one equaliser curve: the line <c>[Equalizer]</c>, the
/// pre-amplifier (<c>LeftPreamp=</c>) and each band's gain in dB (<c>Left1=</c> from the lowest up). The same gains
/// for the right channel and <c>Bands=</c> are written too, and not read: the highest band tells how many there are.
/// </summary>
internal static class EqualiserPresetFile
{
    public const string Extension = ".sde";

    private const string Header = "[Equalizer]";

    /// <summary>Far more than a preset has, so that another kind of file isn't read into memory.</summary>
    private const int LongestFile = 64 * 1024;

    /// <summary>
    /// Reads the curve in the file at <paramref name="path"/>. A missing gain, or one that is not a number, is 0 dB,
    /// and one beyond the equaliser's range is at its end.
    /// </summary>
    /// <exception cref="InvalidDataException">The file holds no curve of 10 or 15 bands.</exception>
    public static EqualiserCurve Read(string path)
    {
        // Shared fully: another program may write, rename or delete it meanwhile.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > LongestFile) throw new InvalidDataException("It is too long for an equaliser preset.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        if (reader.ReadLine() is not { } first || !first.Trim().Equals(Header, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"It doesn't begin with {Header}.");

        var preAmp = 0.0;
        var gains = new Dictionary<int, double>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Split('=', 2) is not [var name, var value]) continue;
            name = name.Trim();
            if (name.Equals("LeftPreamp", StringComparison.OrdinalIgnoreCase)) preAmp = GainIn(value);
            else if (name.StartsWith("Left", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var band) && band > 0) gains[band] = GainIn(value);
        }

        var count = gains.Keys.DefaultIfEmpty().Max();
        if (!EqualiserCurve.IsBandCount(count)) throw new InvalidDataException($"An equaliser has 10 or 15 bands, not {count}.");
        return new EqualiserCurve(preAmp, [.. Enumerable.Range(1, count).Select(band => gains.GetValueOrDefault(band))]);
    }

    /// <summary>The text for <paramref name="curve"/>, with a decimal point in every culture.</summary>
    public static string Write(EqualiserCurve curve)
    {
        var text = new StringBuilder();
        void Line(string name, double gain) => text.Append(CultureInfo.InvariantCulture, $"{name}={gain:0.0##########}\r\n");

        text.Append(Header).Append("\r\n");
        Line("LeftPreamp", curve.PreAmp);
        Line("RightPreamp", curve.PreAmp);
        for (var i = 0; i < curve.Gains.Count; i++)
        {
            Line($"Left{i + 1}", curve.Gains[i]);
            Line($"Right{i + 1}", curve.Gains[i]);
        }

        return text.Append(CultureInfo.InvariantCulture, $"Bands={curve.Gains.Count}\r\n").ToString();
    }

    /// <summary>The gain in <paramref name="text"/>, which may have been written with a decimal comma or another minus sign.</summary>
    private static double GainIn(string text)
    {
        var plain = text.Replace(" ", "").Replace("\t", "").Replace(',', '.').Replace('\u2212', '-');
        return double.TryParse(plain, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var gain) && double.IsFinite(gain)
            ? Math.Clamp(gain, -EqualiserCurve.HighestGain, EqualiserCurve.HighestGain)
            : 0;
    }
}
