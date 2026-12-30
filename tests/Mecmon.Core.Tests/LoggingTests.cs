using Mecmon.Core;
using Microsoft.Extensions.Time.Testing;

namespace Mecmon.Core.Tests;

public sealed class LoggingTests
{
    [Fact]
    public void Logger_filters_levels_and_updates_minimum_at_runtime()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var writer = new StringWriter();
        var logger = new MecmonLogger(writer, LogLevel.Info, time);

        logger.Debug("hidden");
        logger.Info("hello");
        logger.Warning("careful");
        logger.Error("broken");

        var text = writer.ToString();
        Assert.DoesNotContain("hidden", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[DEBUG]", text, StringComparison.Ordinal);
        Assert.Contains("2026-01-02T03:04:05.000Z [INFO] hello", text, StringComparison.Ordinal);
        Assert.Contains("[WARN] careful", text, StringComparison.Ordinal);
        Assert.Contains("[ERROR] broken", text, StringComparison.Ordinal);
        Assert.True(logger.IsEnabled(LogLevel.Error));
        Assert.False(logger.IsEnabled(LogLevel.Debug));

        logger.MinimumLevel = LogLevel.Debug;
        logger.Debug("visible");

        Assert.True(logger.IsEnabled(LogLevel.Debug));
        Assert.Contains("[DEBUG] visible", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Logger_rejects_invalid_levels_and_null_messages()
    {
        using var writer = new StringWriter();
        Assert.Throws<ArgumentOutOfRangeException>(() => new MecmonLogger(writer, (LogLevel)99));
        var logger = new MecmonLogger(writer);
        Assert.Throws<ArgumentOutOfRangeException>(() => logger.MinimumLevel = (LogLevel)99);
        Assert.Throws<ArgumentNullException>(() => logger.Info(null!));
    }
}
