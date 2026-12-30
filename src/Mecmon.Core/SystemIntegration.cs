namespace Mecmon.Core;

public interface IPaths
{
    string ConfigDirectory { get; }

    string ConfigFile { get; }

    string DataDirectory { get; }

    string DatabaseFile { get; }

    string? ApiSocketPath { get; }
}

public interface ISystemPower
{
    Task<bool> RequestShutdownAsync(CancellationToken ct = default);
}

public interface ISystemdNotifier
{
    ValueTask NotifyReadyAsync(CancellationToken ct = default);

    ValueTask NotifyStoppingAsync(CancellationToken ct = default);
}
