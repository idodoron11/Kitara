using System.Text;

namespace Kitara.Audio.Tests;

/// <summary>Files that must not play, made during the run from generated media.</summary>
public static class BadMedia
{
    /// <summary>
    /// A FLAC file encoded during the run, cut to half its length and with its STREAMINFO block
    /// overwritten: still recognisably FLAC, but damaged beyond decoding.
    /// </summary>
    public static string TruncatedDamagedFlac(string folder, string name = "damaged.flac")
    {
        var path = EncodedMedia.Write(Path.Combine(folder, name), "flac", "flac", 44100, 44100);
        var bytes = File.ReadAllBytes(path);
        Array.Resize(ref bytes, bytes.Length / 2);
        // "fLaC", the 4-byte block header, then STREAMINFO's 34 bytes.
        bytes.AsSpan(8, 34).Fill(0xFF);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// An .m4p-like protected file: an AAC .m4a encoded during the run whose sample entry is
    /// renamed from 'mp4a' to 'drms', as iTunes' FairPlay files carry (without the keys).
    /// </summary>
    public static string ProtectedM4p(string folder, string name = "protected.m4p")
    {
        var path = Path.Combine(folder, name);
        EncodedMedia.Write(path, "ipod", "aac", 44100, 44100);
        var bytes = File.ReadAllBytes(path);
        var stsd = bytes.AsSpan().IndexOf("stsd"u8);
        var entry = stsd < 0 ? -1 : bytes.AsSpan(stsd).IndexOf("mp4a"u8);
        if (entry < 0) throw new InvalidOperationException("no mp4a sample entry in the generated file");
        "drms"u8.CopyTo(bytes.AsSpan(stsd + entry));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A text file under an audio file's name.</summary>
    public static string TextFile(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("This is not audio. ", 200)), Encoding.UTF8);
        return path;
    }
}
