using System.Globalization;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Library.Storage;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.LibraryGen;

/// <summary>
/// Writes a <b>Library</b> of generated <b>Tracks</b>: albums by artists from a realistic vocabulary
/// (solo names, bands, accented Latin, about one artist in eight Hebrew, a few Japanese, some
/// "feat." multi-artist tracks), each album with a year, genre, one or two discs, numbered tracks,
/// titles of one to six words, ratings on about four tracks in ten, and file paths. The files are
/// written only when asked for. The same seed gives the same Library.
/// </summary>
internal static class GeneratedLibrary
{
    private const int BatchSize = 10_000;

    private static readonly FieldCode[] Columns =
    [
        FieldCode.FilePath, FieldCode.FileName, FieldCode.FileSize, FieldCode.FileDuration, FieldCode.FileBitrate,
        FieldCode.FileSampleRate, FieldCode.FileChannels, FieldCode.FileDateModified, FieldCode.FileDateAdded,
        FieldCode.Artist, FieldCode.AlbumArtist, FieldCode.Album, FieldCode.Title, FieldCode.Year, FieldCode.Genre,
        FieldCode.DiscNo, FieldCode.DiscCount, FieldCode.TrackNo, FieldCode.TrackCount, FieldCode.Rating,
    ];

    /// <summary>Creates the Library in <paramref name="folder"/> (no database may exist there) and writes <paramref name="count"/> Tracks.</summary>
    /// <param name="writesFiles">Also writes each Track's file, in <c>Generated Music</c> in the folder: a few milliseconds of silence that can play.</param>
    /// <returns>The number of Tracks written.</returns>
    public static int Create(string folder, int count, int seed, bool writesFiles, Action<int> progress)
    {
        var musicRoot = writesFiles ? Path.Combine(folder, "Generated Music") : Vocabulary.MusicRoot;
        // The Library creates its folder and schema; the Tracks are then written straight to the table.
        SqliteLibrary.Open(folder, new TagReader(), NullLogger<SqliteLibrary>.Instance).Dispose();
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, SqliteLibrary.DatabaseFileName),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        Execute(connection, "PRAGMA synchronous = OFF;");

        var definitions = Columns.Select(FieldRegistry.Get).ToArray();
        using var insert = connection.CreateCommand();
        insert.CommandText =
            $"INSERT INTO track (path_key, cue_track, section, status, {string.Join(", ", Columns.Select(Schema.Column))}) " +
            $"VALUES ($key, 0, {(int)Section.Music}, 0, {string.Join(", ", Columns.Select(c => "$" + Schema.Column(c)))})";
        var key = insert.Parameters.Add("$key", SqliteType.Text);
        var parameters = Columns.Select(c => insert.Parameters.Add(new SqliteParameter("$" + Schema.Column(c), DBNull.Value))).ToArray();

        var written = 0;
        SqliteTransaction? transaction = null;
        foreach (var track in new TrackSource(seed, musicRoot).Take(count))
        {
            if (written % BatchSize == 0)
            {
                transaction?.Commit();
                transaction?.Dispose();
                transaction = connection.BeginTransaction();
                insert.Transaction = transaction;
                progress(written);
            }

            var path = track.GetList(FieldCode.FilePath)[0].Text!;
            if (writesFiles) WriteSilence(path);
            key.Value = PathKey.Of(path);
            for (var c = 0; c < Columns.Length; c++)
            {
                parameters[c].Value = ColumnValues.ToColumn(definitions[c], track.GetList(Columns[c]));
            }

            insert.ExecuteNonQuery();
            written++;
        }

        transaction?.Commit();
        transaction?.Dispose();
        progress(written);
        return written;
    }

    /// <summary>Writes a short WAV file, whatever the extension says: FFmpeg goes by what a file holds.</summary>
    private static void WriteSilence(string path)
    {
        const int sampleRate = 44100, bytesPerFrame = 4, dataBytes = 512 * bytesPerFrame; // stereo, 16-bit
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)2);
        writer.Write(sampleRate);
        writer.Write(sampleRate * bytesPerFrame);
        writer.Write((short)bytesPerFrame);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>An endless, seeded stream of generated Tracks, album by album.</summary>
    private sealed class TrackSource(int seed, string musicRoot)
    {
        private readonly Random random = new(seed);
        private readonly Dictionary<string, int> albumFolders = new(StringComparer.OrdinalIgnoreCase);
        private readonly DateTime firstAdded = new(2012, 1, 1, 9, 0, 0, DateTimeKind.Local);

        public IEnumerable<FieldValues> Take(int count)
        {
            var produced = 0;
            var artists = new List<Artist>();
            while (produced < count)
            {
                // A new artist about every third album, so artists have one to several albums.
                if (artists.Count == 0 || random.Next(3) == 0) artists.Add(NewArtist());
                var artist = artists[random.Next(artists.Count)];
                foreach (var track in Album(artist))
                {
                    if (produced++ == count) yield break;
                    yield return track;
                }
            }
        }

        private Artist NewArtist()
        {
            var roll = random.Next(100);
            if (roll < 12) return new Artist(Pick(Vocabulary.HebrewFirst) + " " + Pick(Vocabulary.HebrewLast), Script.Hebrew);
            if (roll < 14) return new Artist(Pick(Vocabulary.JapaneseArtists), Script.Japanese);
            if (roll < 20) return new Artist(Pick(Vocabulary.AccentedArtists) + Suffix(), Script.Latin);
            if (roll < 50) return new Artist(Band() + Suffix(), Script.Latin);
            return new Artist(Pick(Vocabulary.FirstNames) + " " + Pick(Vocabulary.LastNames), Script.Latin);
        }

        // Many artists share a vocabulary entry; a number keeps them apart at 500k, as distinct real names would.
        private string Suffix() => random.Next(4) == 0 ? "" : " " + random.Next(2, 400).ToString(CultureInfo.InvariantCulture);

        private string Band() => random.Next(4) switch
        {
            0 => "The " + Pick(Vocabulary.Nouns),
            1 => Pick(Vocabulary.Adjectives) + " " + Pick(Vocabulary.Nouns),
            2 => Pick(Vocabulary.Adjectives) + " " + Pick(Vocabulary.Nouns) + " Band",
            _ => Pick(Vocabulary.Nouns) + " & the " + Pick(Vocabulary.Nouns),
        };

        private IEnumerable<FieldValues> Album(Artist artist)
        {
            var title = AlbumTitle(artist);
            // Paths are unique: a second album of the same name by the same artist gets its own folder.
            var folder = Path.Combine(musicRoot, Safe(artist.Name), Safe(title));
            var copies = albumFolders.GetValueOrDefault(folder) + 1;
            albumFolders[folder] = copies;
            if (copies > 1) folder += $" ({copies.ToString(CultureInfo.InvariantCulture)})";
            var year = 1955 + random.Next(72);
            var genre = Pick(Vocabulary.Genres);
            var discs = random.Next(10) == 0 ? 2 : 1;
            var added = firstAdded.AddDays(random.Next(5000)).AddMinutes(random.Next(600));
            for (var disc = 1; disc <= discs; disc++)
            {
                var tracks = 5 + random.Next(12);
                for (var number = 1; number <= tracks; number++)
                {
                    var trackTitle = TrackTitle(artist);
                    var performers = new List<FieldValue> { FieldValue.FromString(artist.Name) };
                    if (random.Next(20) == 0) performers.Add(FieldValue.FromString(Pick(Vocabulary.FirstNames) + " " + Pick(Vocabulary.LastNames)));
                    var fileName = $"{(discs > 1 ? $"{disc}-" : "")}{number:00} {Safe(trackTitle)}.flac";
                    var path = Path.Combine(folder, fileName);
                    var seconds = 60 + random.Next(480);
                    var builder = new FieldValues.Builder()
                        .Set(FieldCode.FilePath, FieldValue.FromString(path))
                        .Set(FieldCode.FileName, FieldValue.FromString(fileName))
                        .Set(FieldCode.FileSize, FieldValue.FromNumber(seconds * 110_000L + random.Next(100_000)))
                        .Set(FieldCode.FileDuration, FieldValue.FromTime(TimeSpan.FromSeconds(seconds + random.NextDouble())))
                        .Set(FieldCode.FileBitrate, FieldValue.FromNumber(700 + random.Next(500)))
                        .Set(FieldCode.FileSampleRate, FieldValue.FromNumber(random.Next(5) == 0 ? 48000 : 44100))
                        .Set(FieldCode.FileChannels, FieldValue.FromNumber(2))
                        .Set(FieldCode.FileDateModified, FieldValue.FromDate(added.AddSeconds(-random.Next(86_400)), DatePrecision.Full))
                        .Set(FieldCode.FileDateAdded, FieldValue.FromDate(added, DatePrecision.Full))
                        .SetList(FieldCode.Artist, performers)
                        .Set(FieldCode.AlbumArtist, FieldValue.FromString(artist.Name))
                        .Set(FieldCode.Album, FieldValue.FromString(title))
                        .Set(FieldCode.Title, FieldValue.FromString(trackTitle))
                        .Set(FieldCode.Year, FieldValue.FromDate(new DateTime(year, 1, 1), DatePrecision.Year))
                        .Set(FieldCode.Genre, FieldValue.FromString(genre))
                        .Set(FieldCode.DiscNo, FieldValue.FromNumber(disc))
                        .Set(FieldCode.DiscCount, FieldValue.FromNumber(discs))
                        .Set(FieldCode.TrackNo, FieldValue.FromNumber(number))
                        .Set(FieldCode.TrackCount, FieldValue.FromNumber(tracks));
                    if (random.Next(10) < 4) builder.Set(FieldCode.Rating, FieldValue.FromRating(random.Next(11) * 10));
                    yield return builder.Build();
                }
            }
        }

        private string AlbumTitle(Artist artist) => artist.Script switch
        {
            Script.Hebrew => Words(Vocabulary.HebrewWords, 1 + random.Next(3)),
            Script.Japanese => Pick(Vocabulary.JapaneseWords) + Pick(Vocabulary.JapaneseWords),
            _ => random.Next(6) switch
            {
                0 => "Greatest Hits" + (random.Next(3) == 0 ? " Vol. " + (1 + random.Next(4)).ToString(CultureInfo.InvariantCulture) : ""),
                1 => Pick(Vocabulary.Adjectives) + " " + Pick(Vocabulary.Nouns),
                2 => "Live at the " + Pick(Vocabulary.Nouns),
                _ => Capitalised(Words(Vocabulary.TitleWords, 1 + random.Next(4))),
            },
        };

        private string TrackTitle(Artist artist)
        {
            if (artist.Script == Script.Hebrew) return Words(Vocabulary.HebrewWords, 1 + random.Next(4));
            if (artist.Script == Script.Japanese && random.Next(2) == 0) return Pick(Vocabulary.JapaneseWords) + Pick(Vocabulary.JapaneseWords);
            var title = Capitalised(Words(Vocabulary.TitleWords, 1 + random.Next(6)));
            return random.Next(25) switch
            {
                0 => title + " (Live)",
                1 => title + " (Remastered " + (1995 + random.Next(30)).ToString(CultureInfo.InvariantCulture) + ")",
                2 => title + ", Pt. " + (2 + random.Next(3)).ToString(CultureInfo.InvariantCulture),
                3 => title + " - Radio Edit",
                _ => title,
            };
        }

        private string Words(string[] pool, int count) =>
            string.Join(' ', Enumerable.Range(0, count).Select(_ => Pick(pool)));

        private static string Capitalised(string text) =>
            string.Join(' ', text.Split(' ').Select(word => word.Length > 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word));

        private static string Safe(string name) =>
            string.Concat(name.Select(c => Array.IndexOf(Vocabulary.UnsafeFileNameCharacters, c) >= 0 ? '_' : c));

        private string Pick(string[] pool) => pool[random.Next(pool.Length)];

        private enum Script
        {
            Latin,
            Hebrew,
            Japanese,
        }

        private sealed record Artist(string Name, Script Script);
    }
}
