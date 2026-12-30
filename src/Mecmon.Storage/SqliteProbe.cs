using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Mecmon.Storage;

public static class SqliteProbe
{
    public static async Task<long> RunAsync(string dbPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        SQLitePCL.Batteries_V2.Init();
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = false,
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                PRAGMA auto_vacuum=INCREMENTAL;
                CREATE TABLE IF NOT EXISTS samples(
                    ts INTEGER PRIMARY KEY,
                    in_v INTEGER,
                    fault_v INTEGER,
                    out_v INTEGER,
                    load INTEGER,
                    freq INTEGER,
                    batt INTEGER,
                    temp INTEGER,
                    flags INTEGER
                ) WITHOUT ROWID;
                INSERT OR REPLACE INTO samples(ts, in_v, fault_v, out_v, load, freq, batt, temp, flags)
                VALUES (1, 2370, 0, 2370, 37, 500, 134, 290, 8);
                """;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM samples;";
            var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }
    }
}
