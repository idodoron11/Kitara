using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// The <b>Now Playing list</b> in <c>library.db</c> (ADR 0004): <c>now_playing_entry</c>, one row per
/// <b>Entry</b> keyed by an ascending position, from 0 but with gaps where Entries were removed;
/// <c>now_playing_queued</c>, the places of the <b>Queued entries</b> among those rows in the order they
/// play; <c>now_playing_skipped</c>, the places of those on the <b>Skip list</b>; and
/// <c>now_playing_playback</c>, one row at most.
/// </summary>
internal static class NowPlayingTables
{
    public static SavedNowPlaying Read(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction(deferred: true); // one moment for every table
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

        var queued = new List<int>();
        command.CommandText = "SELECT entry FROM now_playing_queued ORDER BY position";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) queued.Add(reader.GetInt32(0));
        }

        var skipped = new List<int>();
        command.CommandText = "SELECT entry FROM now_playing_skipped ORDER BY entry";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) skipped.Add(reader.GetInt32(0));
        }

        command.CommandText = "SELECT playing, playing_path, elapsed, state, queued_since_start, play_goes_on FROM now_playing_playback";
        using (var reader = command.ExecuteReader())
        {
            var playback = reader.Read()
                ? new SavedPlayback(
                    reader.IsDBNull(0) ? null : reader.GetInt32(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    TimeSpan.FromTicks(reader.GetInt64(2)),
                    (SavedPlaybackState)reader.GetInt32(3)) { QueuedSinceStart = reader.GetInt32(4), PlayGoesOn = reader.GetBoolean(5) }
                : SavedPlayback.None;
            return new SavedNowPlaying(entries, playback) { Queued = queued, Skipped = skipped };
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

        ReplaceQueued(connection, nowPlaying.Queued, transaction);
        ReplaceSkipped(connection, nowPlaying.Skipped, transaction);
        WritePlayback(connection, nowPlaying.Playback, transaction);
        transaction.Commit();
        return nowPlaying.Entries.Count;
    }

    /// <summary>Replaces the saved <b>Queued entries</b> and the playback row; returns how many are queued.</summary>
    public static int WriteQueued(SqliteConnection connection, IReadOnlyList<int> queued, SavedPlayback playback)
    {
        using var transaction = connection.BeginTransaction();
        ReplaceQueued(connection, queued, transaction);
        WritePlayback(connection, playback, transaction);
        transaction.Commit();
        return queued.Count;
    }

    /// <summary>Removes the <b>Entries</b> at the places <paramref name="removed"/>, ascending, and replaces the saved <b>Queued entries</b>, the <b>Skip list</b> and the playback row; returns how many it removed.</summary>
    public static int Remove(SqliteConnection connection, IReadOnlyList<int> removed, IReadOnlyList<int> queued, IReadOnlyList<int> skipped, SavedPlayback playback)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var positions = new List<long>(removed.Count);
        command.CommandText = "SELECT position FROM now_playing_entry ORDER BY position";
        using (var reader = command.ExecuteReader())
        {
            for (var place = 0; positions.Count < removed.Count && reader.Read(); place++)
            {
                if (place == removed[positions.Count]) positions.Add(reader.GetInt64(0));
            }
        }

        command.CommandText = "DELETE FROM now_playing_entry WHERE position = $position";
        var position = command.Parameters.Add("$position", SqliteType.Integer);
        foreach (var value in positions)
        {
            position.Value = value;
            command.ExecuteNonQuery();
        }

        ReplaceQueued(connection, queued, transaction);
        ReplaceSkipped(connection, skipped, transaction);
        WritePlayback(connection, playback, transaction);
        transaction.Commit();
        return positions.Count;
    }

    private static void ReplaceQueued(SqliteConnection connection, IReadOnlyList<int> queued, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM now_playing_queued";
        command.ExecuteNonQuery();

        command.CommandText = "INSERT INTO now_playing_queued (position, entry) VALUES ($position, $entry)";
        var position = command.Parameters.Add("$position", SqliteType.Integer);
        var entry = command.Parameters.Add("$entry", SqliteType.Integer);
        for (var i = 0; i < queued.Count; i++)
        {
            position.Value = i;
            entry.Value = queued[i];
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Replaces the saved <b>Skip list</b> and the playback row; returns how many are on it.</summary>
    public static int WriteSkipped(SqliteConnection connection, IReadOnlyList<int> skipped, SavedPlayback playback)
    {
        using var transaction = connection.BeginTransaction();
        ReplaceSkipped(connection, skipped, transaction);
        WritePlayback(connection, playback, transaction);
        transaction.Commit();
        return skipped.Count;
    }

    private static void ReplaceSkipped(SqliteConnection connection, IReadOnlyList<int> skipped, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM now_playing_skipped";
        command.ExecuteNonQuery();

        command.CommandText = "INSERT INTO now_playing_skipped (entry) VALUES ($entry)";
        var entry = command.Parameters.Add("$entry", SqliteType.Integer);
        foreach (var place in skipped)
        {
            entry.Value = place;
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Writes only the playback row; returns how many rows it wrote.</summary>
    public static int WritePlayback(SqliteConnection connection, SavedPlayback playback, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT OR REPLACE INTO now_playing_playback (id, playing, playing_path, elapsed, state, queued_since_start, play_goes_on) " +
            "VALUES (1, $playing, $playingPath, $elapsed, $state, $queuedSinceStart, $playGoesOn)";
        command.Parameters.AddWithValue("$playing", OrNull(playback.PlayingIndex));
        command.Parameters.AddWithValue("$playingPath", OrNull(playback.PlayingPath));
        command.Parameters.AddWithValue("$elapsed", playback.Position.Ticks);
        command.Parameters.AddWithValue("$state", (int)playback.State);
        command.Parameters.AddWithValue("$queuedSinceStart", playback.QueuedSinceStart);
        command.Parameters.AddWithValue("$playGoesOn", playback.PlayGoesOn);
        return command.ExecuteNonQuery();
    }

    private static object OrNull(object? value) => value ?? DBNull.Value;
}
