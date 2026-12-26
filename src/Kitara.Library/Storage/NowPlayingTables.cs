using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// The <b>Now Playing list</b> in <c>library.db</c> (ADR 0004): <c>now_playing_entry</c>, one row per
/// <b>Entry</b> keyed by its place from 0, and <c>now_playing_playback</c>, one row at most.
/// </summary>
internal static class NowPlayingTables
{
    public static SavedNowPlaying Read(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction(deferred: true); // one moment for both tables
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        var entries = new List<SavedEntry>();
        command.CommandText = "SELECT track, path, cue_track FROM now_playing_entry ORDER BY position";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(new SavedEntry(
                    reader.IsDBNull(0) ? null : new TrackId(reader.GetInt64(0)),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetInt32(2)));
            }
        }

        command.CommandText = "SELECT playing, playing_path, elapsed, state FROM now_playing_playback";
        using (var reader = command.ExecuteReader())
        {
            var playback = reader.Read()
                ? new SavedPlayback(
                    reader.IsDBNull(0) ? null : reader.GetInt32(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    TimeSpan.FromTicks(reader.GetInt64(2)),
                    (SavedPlaybackState)reader.GetInt32(3))
                : SavedPlayback.None;
            return new SavedNowPlaying(entries, playback);
        }
    }

    /// <summary>Replaces the saved list; returns how many <b>Entries</b> it has.</summary>
    public static int Write(SqliteConnection connection, SavedNowPlaying nowPlaying)
    {
        using var transaction = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM now_playing_entry";
            clear.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            // The Track may have left the Library since the list took it: then there is no id to find.
            insert.CommandText =
                "INSERT INTO now_playing_entry (position, track, path, cue_track) " +
                "VALUES ($position, (SELECT id FROM track WHERE id = $track), $path, $cueTrack)";
            var position = insert.Parameters.Add("$position", SqliteType.Integer);
            var track = insert.Parameters.Add("$track", SqliteType.Integer);
            var path = insert.Parameters.Add("$path", SqliteType.Text);
            var cueTrack = insert.Parameters.Add("$cueTrack", SqliteType.Integer);
            insert.Prepare();
            for (var i = 0; i < nowPlaying.Entries.Count; i++)
            {
                var entry = nowPlaying.Entries[i];
                position.Value = i;
                track.Value = OrNull(entry.Track?.Value);
                path.Value = entry.Path;
                cueTrack.Value = OrNull(entry.CueTrack);
                insert.ExecuteNonQuery();
            }
        }

        WritePlayback(connection, nowPlaying.Playback, transaction);
        transaction.Commit();
        return nowPlaying.Entries.Count;
    }

    /// <summary>Writes only the playback row; returns how many rows it wrote.</summary>
    public static int WritePlayback(SqliteConnection connection, SavedPlayback playback, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT OR REPLACE INTO now_playing_playback (id, playing, playing_path, elapsed, state) " +
            "VALUES (1, $playing, $playingPath, $elapsed, $state)";
        command.Parameters.AddWithValue("$playing", OrNull(playback.PlayingIndex));
        command.Parameters.AddWithValue("$playingPath", OrNull(playback.PlayingPath));
        command.Parameters.AddWithValue("$elapsed", playback.Position.Ticks);
        command.Parameters.AddWithValue("$state", (int)playback.State);
        return command.ExecuteNonQuery();
    }

    private static object OrNull(object? value) => value ?? DBNull.Value;
}
