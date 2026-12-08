namespace Kitara.Audio.Tests;

/// <summary>
/// Writes a valid MPEG-1 Layer I (.mp1) stream during the run. No encoder for Layer I is built
/// into FFmpeg or packaged anywhere common, but the format is simple enough to write directly in
/// the subband domain: every frame carries 12 samples of a slow sine in subband 0 of both
/// channels, so the decoder's synthesis filter turns it into a low tone. 48 kHz, 384 kbit/s,
/// stereo, no CRC: each frame is exactly 384 bytes and 384 frames of audio, so the length is exact.
/// </summary>
public static class Mpeg1Layer1
{
    public const int SampleRate = 48000;
    public const int FramesPerMpegFrame = 384;
    private const int FrameBytes = 384; // 12 * 384000 / 48000 slots of 4 bytes

    /// <summary>Writes <paramref name="mpegFrames"/> Layer I frames (384 audio frames each).</summary>
    public static string Write(string path, int mpegFrames)
    {
        var bytes = new byte[mpegFrames * FrameBytes];
        var n = 0;
        for (var f = 0; f < mpegFrames; f++)
        {
            var bits = new BitWriter(bytes.AsSpan(f * FrameBytes, FrameBytes));
            bits.Write(0xFFF, 12); // sync
            bits.Write(1, 1);      // MPEG-1
            bits.Write(0b11, 2);   // Layer I
            bits.Write(1, 1);      // no CRC
            bits.Write(12, 4);     // 384 kbit/s
            bits.Write(0b01, 2);   // 48 kHz
            bits.Write(0, 1);      // no padding
            bits.Write(0, 1);      // private
            bits.Write(0b00, 2);   // stereo
            bits.Write(0, 2);      // mode extension
            bits.Write(0, 1);      // copyright
            bits.Write(1, 1);      // original
            bits.Write(0, 2);      // no emphasis
            for (var sb = 0; sb < 32; sb++)
                for (var ch = 0; ch < 2; ch++)
                    bits.Write(sb == 0 ? 7 : 0, 4); // subband 0: 8-bit samples; others silent
            bits.Write(6, 6); // scale factors (subband 0, both channels): 2^(1 - 6/3) = 0.5
            bits.Write(6, 6);
            for (var s = 0; s < 12; s++, n++)
            {
                // Subband samples run at 48000 / 32 = 1500 per second: a 50 Hz sine at 0.8.
                var k = (int)Math.Round(100 * Math.Sin(2 * Math.PI * 50 * n / 1500.0));
                bits.Write(128 + k, 8); // Layer I codes are offset binary (the MSB inverted)
                bits.Write(128 - k, 8);
            }
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private ref struct BitWriter(Span<byte> buffer)
    {
        private readonly Span<byte> _buffer = buffer;
        private int _bit;

        public void Write(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--, _bit++)
                if (((value >> i) & 1) != 0) _buffer[_bit >> 3] |= (byte)(0x80 >> (_bit & 7));
        }
    }
}
