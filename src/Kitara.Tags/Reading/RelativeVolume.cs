using TagLib.Id3v2;

namespace Kitara.Tags.Reading;

/// <summary>
/// The ID3 relative volume frames (<c>RVA2</c> in v2.4, <c>RVAD</c> in v2.3) read as one gain in dB
/// for the RelativeVolumeAdjustment field (LT-26).
/// </summary>
internal static class RelativeVolume
{
    /// <summary>The master volume's adjustment, else the mean of the channels the frame holds; null when it holds none.</summary>
    public static double? FromRva2(RelativeVolumeFrame frame)
    {
        var channels = frame.Channels;
        if (channels.Length == 0) return null;
        if (channels.Contains(ChannelType.MasterVolume)) return Math.Round(frame.GetVolumeAdjustment(ChannelType.MasterVolume), 2);
        return Math.Round(channels.Average(channel => frame.GetVolumeAdjustment(channel)), 2);
    }

    /// <summary>
    /// An RVAD frame body (ID3v2.3 §4.12): a byte of increment flags (bit 0 right, bit 1 left), the
    /// bits per value, then the right and left relative volume changes. Each change is read as the
    /// factor 1 ± change / 2^bits; the result is the mean of the right and left gains in dB, or null
    /// when the frame is too short or a factor is not positive.
    /// </summary>
    public static double? FromRvad(TagLib.ByteVector data)
    {
        if (data.Count < 2) return null;
        int flags = data[0], bits = data[1];
        if (bits is 0 or > 32) return null;
        var size = (bits + 7) / 8;
        if (data.Count < 2 + 2 * size) return null;
        double Gain(int offset, bool increment)
        {
            ulong value = 0;
            for (var i = 0; i < size; i++) value = (value << 8) | data[offset + i];
            var factor = 1 + (increment ? 1 : -1) * (value / Math.Pow(2, bits));
            return factor > 0 ? 20 * Math.Log10(factor) : double.NaN;
        }

        var right = Gain(2, (flags & 1) != 0);
        var left = Gain(2 + size, (flags & 2) != 0);
        var mean = (right + left) / 2;
        return double.IsFinite(mean) ? Math.Round(mean, 2) : null;
    }
}
