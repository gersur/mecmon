using Mecmon.Core;
using Mecmon.Daemon;
using Mecmon.Platform;
using Mecmon.Storage;

namespace Mecmon.Daemon.Tests;

public sealed class DaemonHostTests
{
    [Fact]
    public async Task Daemon_runs_fake_ups_records_history_and_notifies_systemd()
    {
        using var paths = new TempPaths();
        WriteConfig(paths, LogLevel.Debug);
        var log = new BufferWriter();
        var power = new FakeSystemPower();
        var notifier = new FakeSystemdNotifier();
        var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: power,
            systemdNotifier: notifier);
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);

        await WaitUntilAsync(
            () => log.Text.Contains("sample:", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exitCode);
        Assert.Equal(0, power.Calls);
        Assert.Equal(["ready", "stopping"], notifier.States);
        Assert.Contains("Monitoring UPS fake://mec0003", log.Text, StringComparison.Ordinal);
        Assert.Contains("status=OL", log.Text, StringComparison.Ordinal);

        await using var store = await HistoryStore.OpenAsync(paths.DatabaseFile, CancellationToken.None);
        var stats = await store.GetStatsAsync(CancellationToken.None);
        Assert.True(stats.SampleCount >= 1);
        Assert.NotNull(stats.OldestSample);
        Assert.Equal(0, stats.EventCount);
    }

    [Fact]
    public async Task Daemon_reloads_config_and_applies_log_level_change()
    {
        using var paths = new TempPaths();
        WriteConfig(paths, LogLevel.Info);
        var log = new BufferWriter();
        var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: new FakeSystemPower(),
            systemdNotifier: new FakeSystemdNotifier());
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);

        await WaitUntilAsync(
            () => log.Text.Contains("Monitoring UPS", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        WriteConfig(paths, LogLevel.Debug);

        await WaitUntilAsync(
            () => log.Text.Contains("Configuration reloaded", StringComparison.Ordinal) &&
                log.Text.Contains("[DEBUG] sample:", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exitCode);
        Assert.Contains("Configuration reloaded", log.Text, StringComparison.Ordinal);
        Assert.Contains("[DEBUG] sample:", log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Daemon_keeps_running_when_reloaded_config_is_invalid()
    {
        using var paths = new TempPaths();
        WriteConfig(paths, LogLevel.Info);
        var log = new BufferWriter();
        var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: new FakeSystemPower(),
            systemdNotifier: new FakeSystemdNotifier());
        using var cts = new CancellationTokenSource();
        var running = host.RunAsync(cts.Token);

        await WaitUntilAsync(
            () => log.Text.Contains("Monitoring UPS", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        File.WriteAllText(paths.ConfigFile, "{ broken");

        await WaitUntilAsync(
            () => log.Text.Contains("Configuration reload failed", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        Assert.False(running.IsCompleted);
        await cts.CancelAsync();
        var exitCode = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Invalid_startup_config_fails_with_exit_code_one()
    {
        using var paths = new TempPaths();
        File.WriteAllText(paths.ConfigFile, "{ broken");
        var log = new BufferWriter();
        var notifier = new FakeSystemdNotifier();
        var host = new DaemonHost(
            paths,
            logWriter: log,
            systemPower: new FakeSystemPower(),
            systemdNotifier: notifier);

        var exitCode = await host.RunAsync(CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Contains("Configuration error", log.Text, StringComparison.Ordinal);
        Assert.Empty(notifier.States);
        Assert.False(File.Exists(paths.DatabaseFile));
    }

    [Fact]
    public async Task Systemd_notifier_without_socket_is_a_noop()
    {
        var notifier = new SystemdNotifier(string.Empty);

        await notifier.NotifyReadyAsync();
        await notifier.NotifyStoppingAsync();
    }

    [Fact]
    public void Platform_paths_are_absolute_and_consistent()
    {
        var paths = PlatformPaths.ForCurrentPlatform();

        Assert.True(Path.IsPathRooted(paths.ConfigFile));
        Assert.True(Path.IsPathRooted(paths.DatabaseFile));
        Assert.Equal(Path.Combine(paths.ConfigDirectory, Path.GetFileName(paths.ConfigFile)), paths.ConfigFile);
        Assert.Equal(Path.Combine(paths.DataDirectory, Path.GetFileName(paths.DatabaseFile)), paths.DatabaseFile);
    }

    private static void WriteConfig(TempPaths paths, LogLevel level)
    {
        var config = new MecmonConfig
        {
            Device = new DeviceConfig
            {
                Transport = DeviceTransportMode.Fake,
                SampleIntervalSeconds = 1,
                DiscoveryIntervalSeconds = 1,
            },
            Shutdown = new ShutdownPolicyOptions { DryRun = true },
            History = new HistoryOptions { Enabled = true, BatchCommitSeconds = 30 },
            Log = new LogConfig { Level = level },
        };
        File.WriteAllText(paths.ConfigFile, ConfigJson.Serialize(config));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for the daemon condition.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class BufferWriter : StringWriter
    {
        private readonly object _gate = new();

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return ToString();
                }
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                base.WriteLine(value);
            }
        }
    }

    private sealed class FakeSystemPower : ISystemPower
    {
        public int Calls { get; private set; }

        public Task<bool> RequestShutdownAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeSystemdNotifier : ISystemdNotifier
    {
        public List<string> States { get; } = [];

        public ValueTask NotifyReadyAsync(CancellationToken ct = default)
        {
            States.Add("ready");
            return ValueTask.CompletedTask;
        }

        public ValueTask NotifyStoppingAsync(CancellationToken ct = default)
        {
            States.Add("stopping");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TempPaths : IPaths, IDisposable
    {
        public TempPaths()
        {
            _ = Directory.CreateDirectory(Root);
        }

        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            FormattableString.Invariant($"mecmon-daemon-test-{Guid.NewGuid():N}"));

        public string ConfigDirectory => Root;

        public string ConfigFile => Path.Combine(Root, "mecmon.json");

        public string DataDirectory => Path.Combine(Root, "data");

        public string DatabaseFile => Path.Combine(DataDirectory, "history.db");

        public string? ApiSocketPath => null;

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
