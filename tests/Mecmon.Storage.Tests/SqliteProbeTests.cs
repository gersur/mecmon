using Mecmon.Storage;

namespace Mecmon.Storage.Tests;

public sealed class SqliteProbeTests
{
    [Fact]
    public async Task RunAsync_inserts_and_reads_one_sample()
    {
        using var database = new TempDatabase();

        var count = await SqliteProbe.RunAsync(database.DatabasePath, CancellationToken.None);

        Assert.Equal(1, count);
        Assert.True(File.Exists(database.DatabasePath));
    }

    [Fact]
    public async Task RunAsync_is_idempotent()
    {
        using var database = new TempDatabase();

        _ = await SqliteProbe.RunAsync(database.DatabasePath, CancellationToken.None);
        var count = await SqliteProbe.RunAsync(database.DatabasePath, CancellationToken.None);

        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunAsync_rejects_missing_database_path(string? databasePath)
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => SqliteProbe.RunAsync(databasePath!, CancellationToken.None));
    }

    private sealed class TempDatabase : IDisposable
    {
        public string DatabasePath { get; } = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-storage-test-{Guid.NewGuid():N}.db"));

        public void Dispose()
        {
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var file = DatabasePath + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
