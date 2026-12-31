using System.Buffers.Binary;
using System.Text;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.RandomPlayback;

/// <summary>What happens to a file after the <b>Library</b> has read it.</summary>
internal enum SongFate
{
    /// <summary>It stays as it is.</summary>
    Whole,

    /// <summary>Its end is cut off, so it is much shorter than the Library thinks.</summary>
    CutShort,

    /// <summary>It holds something else, so it can't be opened.</summary>
    Overwritten,

    /// <summary>It is deleted.</summary>
    Missing,

    /// <summary>It is moved away and back while the commands run.</summary>
    Moving,
}

/// <summary>A <b>Track</b> made for the random commands. What it sounds like says which it is, and where in it that is.</summary>
/// <param name="Name">One letter, which is its title.</param>
/// <param name="Seconds">How long it was when the Library read it.</param>
/// <param name="PlaysFor">How long it is.</param>
internal sealed record Song(char Name, int SampleRate, double Seconds, double PlaysFor, SongFate Fate, string Genre)
{
    /// <summary>How long the right channel stays at one pitch.</summary>
    public const double Slot = 0.5;

    public static IReadOnlyList<Song> All { get; } =
    [
        Of('A', 44100, 30), Of('B', 48000, 24), Of('C', 96000, 11, genre: "Rock"), Of('D', 44100, 8), Of('E', 44100, 2.5, genre: "Jazz"), Of('F', 48000, 1.7),
        Of('G', 44100, 9, SongFate.Missing), Of('H', 48000, 9, SongFate.Overwritten), new('I', 44100, 14, 5, SongFate.CutShort, "Rock"),
        Of('J', 88200, 10), Of('K', 44100, 7, SongFate.Moving), Of('L', 48000, 40, genre: "Classical"),
    ];

    public TrackId Track { get; private set; }

    public string Path { get; private set; } = "";

    /// <summary>The pitch of the left channel.</summary>
    public double Pitch => 300 + ((Name - 'A') * 170);

    /// <summary>The pitch of the right channel in one of its slots.</summary>
    public static double PitchOf(int slot) => 400 + (45 * slot);

    private static Song Of(char name, int sampleRate, double seconds, SongFate fate = SongFate.Whole, string genre = "Pop") => new(name, sampleRate, seconds, seconds, fate, genre);

    /// <summary>Writes the files into <paramref name="folder"/> and has <paramref name="library"/> read them.</summary>
    public static async Task<IReadOnlyList<Song>> MakeAsync(string folder, ILibrary library, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        Song[] songs = [.. All.Select(song => song with { Path = System.IO.Path.Combine(folder, song.Name + ".wav") })];
        foreach (var song in songs) song.Write();
        await library.ScanAsync([folder], cancel);
        var list = await library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), cancel);
        for (var row = 0; row < list.Count; row++)
        {
            songs.Single(song => song.Name.ToString() == list.Value(row, FieldCode.Title).Text).Track = list.TrackAt(row);
        }

        foreach (var song in songs)
        {
            if (song.Track == default) throw new InvalidOperationException($"The Library didn't take {song.Path}.");
            song.MeetFate();
        }

        return songs;
    }

    private void MeetFate()
    {
        switch (Fate)
        {
            case SongFate.CutShort:
                using (var file = File.OpenWrite(Path)) file.SetLength(file.Length - ((long)((Seconds - PlaysFor) * SampleRate) * 4));
                break;
            case SongFate.Overwritten: File.WriteAllText(Path, string.Concat(Enumerable.Repeat("This is not audio. ", 200))); break;
            case SongFate.Missing: File.Delete(Path); break;
        }
    }

    /// <summary>Takes the file away, or puts it back.</summary>
    public void Move(bool isAway)
    {
        var elsewhere = Path + ".away";
        for (var tries = 0; ; tries++)
        {
            try
            {
                File.Move(isAway ? Path : elsewhere, isAway ? elsewhere : Path);
                return;
            }
            catch (IOException) when (tries < 500)
            {
                Thread.Sleep(10); // it was played a moment ago, and is still being closed
            }
        }
    }

    // A 16-bit stereo WAV file with its title and genre.
    private void Write()
    {
        var frames = (int)(Seconds * SampleRate);
        var info = Info();
        var bytes = new byte[44 + info.Length + (frames * 4)];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        info.CopyTo(span[36..]);
        span = span[(36 + info.Length)..];
        "data"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], frames * 4);
        for (var i = 0; i < frames; i++)
        {
            var at = (double)i / SampleRate;
            BinaryPrimitives.WriteInt16LittleEndian(span[(8 + (i * 4))..], Sample(Pitch, at));
            BinaryPrimitives.WriteInt16LittleEndian(span[(10 + (i * 4))..], Sample(PitchOf((int)(at / Slot)), at));
        }

        File.WriteAllBytes(Path, bytes);

        static short Sample(double pitch, double at) => (short)(0.35 * short.MaxValue * Math.Sin(2 * Math.PI * pitch * at));
    }

    private byte[] Info()
    {
        var bytes = new List<byte>();
        bytes.AddRange("INFO"u8);
        Add("INAM", Name.ToString());
        Add("IGNR", Genre);
        return [.. "LIST"u8, .. BitConverter.GetBytes(bytes.Count), .. bytes];

        void Add(string key, string text)
        {
            byte[] value = [.. Encoding.ASCII.GetBytes(text), 0];
            bytes.AddRange(Encoding.ASCII.GetBytes(key));
            bytes.AddRange(BitConverter.GetBytes(value.Length));
            bytes.AddRange(value);
            if (value.Length % 2 != 0) bytes.Add(0);
        }
    }
}
