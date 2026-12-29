namespace Kitara.Audio;

/// <summary>
/// A setting of the equaliser, in dB from −15 to 15: a pre-amplifier, which is a gain on everything, and then the
/// gain of each of 10 or 15 bands. A band is a peaking filter (Audio EQ Cookbook) around its centre, so
/// neighbours add up: a level at a centre is not the gain of that band alone.
/// </summary>
public sealed class EqualiserCurve : IEquatable<EqualiserCurve>
{
    /// <summary>The highest gain, and with a minus sign the lowest.</summary>
    public const double HighestGain = 15;

    // The filters have the same centres in native/src/ka_equaliser.c.
    private static readonly double[] TenCentres = [31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    private static readonly double[] FifteenCentres =
        [31.25, 49.2, 77.5, 122, 192.3, 302.9, 477, 751.3, 1183.3, 1863.7, 2935.3, 4623.1, 7281.4, 11468.3, 18062.5];

    private readonly double[] _gains;

    /// <param name="preAmp">The gain on everything.</param>
    /// <param name="gains">The gain of each band, from the lowest up: 10 or 15 of them.</param>
    public EqualiserCurve(double preAmp, params ReadOnlySpan<double> gains)
    {
        ThrowUnlessBandCount(gains.Length, nameof(gains));
        ThrowUnlessGain(preAmp, nameof(preAmp));
        foreach (var gain in gains) ThrowUnlessGain(gain, nameof(gains));
        PreAmp = preAmp;
        _gains = gains.ToArray();
        Gains = _gains.AsReadOnly();
    }

    /// <summary>Ten bands that change nothing.</summary>
    public static EqualiserCurve Flat { get; } = new(0, new double[TenCentres.Length]);

    public double PreAmp { get; }

    public IReadOnlyList<double> Gains { get; }

    /// <summary>The centre of each band, in Hz.</summary>
    public IReadOnlyList<double> Centres => CentresOf(_gains.Length).AsReadOnly();

    internal ReadOnlySpan<double> GainSpan => _gains;

    /// <summary>Whether an equaliser can have this many bands.</summary>
    public static bool IsBandCount(int count) => count == TenCentres.Length || count == FifteenCentres.Length;

    /// <summary>
    /// This curve's shape with 10 or 15 bands, in tenths of a dB. Each new gain lies on the straight line, over the
    /// octaves, between the two old centres around it; beyond the outermost one its gain goes on. The curve
    /// itself when it has that many bands already.
    /// </summary>
    public EqualiserCurve WithBands(int count)
    {
        ThrowUnlessBandCount(count, nameof(count));
        // Adding 0 makes 0 of a -0 from rounding.
        return count == _gains.Length ? this : new EqualiserCurve(PreAmp, [.. CentresOf(count).Select(centre => Math.Round(GainAt(centre), 1) + 0.0)]);
    }

    public bool Equals(EqualiserCurve? other) => other is not null && PreAmp == other.PreAmp && _gains.AsSpan().SequenceEqual(other._gains);

    public override bool Equals(object? obj) => Equals(obj as EqualiserCurve);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(PreAmp);
        foreach (var gain in _gains) hash.Add(gain);
        return hash.ToHashCode();
    }

    private double GainAt(double frequency)
    {
        var centres = CentresOf(_gains.Length);
        var above = Array.FindIndex(centres, centre => centre >= frequency);
        if (above < 0) return _gains[^1];
        if (above == 0) return _gains[0];
        var part = Math.Log2(frequency / centres[above - 1]) / Math.Log2(centres[above] / centres[above - 1]);
        return _gains[above - 1] + (part * (_gains[above] - _gains[above - 1]));
    }

    private static double[] CentresOf(int count) => count == TenCentres.Length ? TenCentres : FifteenCentres;

    private static void ThrowUnlessBandCount(int count, string name)
    {
        if (!IsBandCount(count)) throw new ArgumentException($"An equaliser has 10 or 15 bands, not {count}.", name);
    }

    private static void ThrowUnlessGain(double value, string name)
    {
        if (!(Math.Abs(value) <= HighestGain)) throw new ArgumentOutOfRangeException(name, value, "A gain is from -15 to 15 dB."); // also not a number
    }
}
