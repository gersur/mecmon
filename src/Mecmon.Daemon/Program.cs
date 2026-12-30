using Mecmon.Api;
using Mecmon.Core;
using Mecmon.Storage;

namespace Mecmon.Daemon;

public static class Program
{
    private static int SpikePort => 18080;

    public static async Task<int> Main(string[] args)
    {
        var dbPath = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-spike-{Environment.ProcessId}.db"));

        try
        {
            await using (var store = await HistoryStore.OpenAsync(dbPath).ConfigureAwait(false))
            {
                var now = TimeProvider.System.GetUtcNow();
                var snapshot = new UpsSnapshot(
                    now,
                    237.0,
                    0.0,
                    237.0,
                    37,
                    50.0,
                    13.4,
                    29.0,
                    null,
                    null,
                    UpsFlags.None,
                    UpsStatusTokens.Derive(UpsFlags.None, 237.0, 237.0));
                await store.InsertBatchAsync(
                    [snapshot],
                    [new HistoryEventEntry(now, "startup", null)],
                    CancellationToken.None).ConfigureAwait(false);
                var stats = await store.GetStatsAsync(CancellationToken.None).ConfigureAwait(false);
                Console.WriteLine(FormattableString.Invariant($"sqlite-samples={stats.SampleCount}"));
            }

            await using var app = SpikeApi.Build(args, SpikePort);
            await app.StartAsync().ConfigureAwait(false);
            try
            {
                using var http = new HttpClient
                {
                    BaseAddress = new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", SpikePort).Uri,
                };
                var body = await http.GetStringAsync(new Uri("/health", UriKind.Relative)).ConfigureAwait(false);
                Console.WriteLine("health={0}", body);
                return body.Contains("\"ok\"", StringComparison.Ordinal) ? 0 : 1;
            }
            finally
            {
                await app.StopAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var file = dbPath + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
