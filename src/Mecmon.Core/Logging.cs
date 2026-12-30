using System.Globalization;

namespace Mecmon.Core;

public sealed class MecmonLogger
{
    private readonly TextWriter _writer;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private int _minimumLevel;

    public MecmonLogger(TextWriter? writer = null, LogLevel minimumLevel = LogLevel.Info, TimeProvider? timeProvider = null)
    {
        if (!Enum.IsDefined(minimumLevel))
        {
            throw new ArgumentOutOfRangeException(nameof(minimumLevel), minimumLevel, "Unknown log level.");
        }

        _writer = writer ?? Console.Out;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _minimumLevel = (int)minimumLevel;
    }

    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown log level.");
            }

            Volatile.Write(ref _minimumLevel, (int)value);
        }
    }

    public bool IsEnabled(LogLevel level)
    {
        return level >= MinimumLevel;
    }

    public void Debug(string message)
    {
        Log(LogLevel.Debug, message);
    }

    public void Info(string message)
    {
        Log(LogLevel.Info, message);
    }

    public void Warning(string message)
    {
        Log(LogLevel.Warning, message);
    }

    public void Error(string message)
    {
        Log(LogLevel.Error, message);
    }

    public void Log(LogLevel level, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!IsEnabled(level))
        {
            return;
        }

        var timestamp = _timeProvider.GetUtcNow().ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            CultureInfo.InvariantCulture);
        var line = FormattableString.Invariant($"{timestamp} [{LevelName(level)}] {message}");
        lock (_gate)
        {
            _writer.WriteLine(line);
            _writer.Flush();
        }
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown log level."),
    };
}
