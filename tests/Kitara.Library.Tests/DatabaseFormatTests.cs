using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// The on-disk format of <c>library.db</c> (ADR 0002, SQLite access layer): a contract with every
/// later schema version and with tools that read the file, so it is checked from outside, through
/// SQLite, without going through Kitara's code.
/// </summary>
public sealed class DatabaseFormatTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void A_new_database_is_schema_version_1_in_wal_mode_with_one_track_column_per_stored_field()
    {
        using (SqliteLibrary.Open(_folder, new TagReader(), NullLogger<SqliteLibrary>.Instance))
        {
        }

        using var connection = new SqliteConnection($"Data Source={Path.Combine(_folder, "library.db")};Pooling=False");
        connection.Open();
        Assert.Equal(1L, Scalar(connection, "PRAGMA user_version"));
        Assert.Equal("wal", Scalar(connection, "PRAGMA journal_mode"));

        var columns = new HashSet<string>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM pragma_table_info('track')";
            using var reader = command.ExecuteReader();
            while (reader.Read()) columns.Add(reader.GetString(0));
        }

        foreach (var field in FieldRegistry.All.Where(f => f.Code != FieldCode.None))
        {
            var stored = field.StorageClass is not StorageClass.Derived;
            Assert.True(stored == columns.Contains("f" + (int)field.Code), $"{field.Name} ({field.StorageClass}) column");
        }

        Assert.Contains("id", columns);
        Assert.Contains("cue_track", columns);
        Assert.Contains("section", columns);
        Assert.Contains("status", columns);
    }

    [Fact]
    public void The_same_path_and_cue_track_number_cannot_be_stored_twice()
    {
        using (SqliteLibrary.Open(_folder, new TagReader(), NullLogger<SqliteLibrary>.Instance))
        {
        }

        using var connection = new SqliteConnection($"Data Source={Path.Combine(_folder, "library.db")};Pooling=False");
        connection.Open();
        Execute(connection, "INSERT INTO track (path_key, cue_track, section, status, f106) VALUES ('x', 0, 1, 0, 'x')");
        Execute(connection, "INSERT INTO track (path_key, cue_track, section, status, f106) VALUES ('x', 1, 1, 0, 'x')");
        Assert.Throws<SqliteException>(() =>
            Execute(connection, "INSERT INTO track (path_key, cue_track, section, status, f106) VALUES ('x', 0, 1, 0, 'x')"));
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
