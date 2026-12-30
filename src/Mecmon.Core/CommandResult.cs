namespace Mecmon.Core;

public enum CommandResultStatus
{
    Ok,
    NotSupported,
    Failed,
}

public sealed record CommandResult
{
    private CommandResult(CommandResultStatus status, string? reason)
    {
        Status = status;
        Reason = reason;
    }

    public CommandResultStatus Status { get; }

    public string? Reason { get; }

    public static CommandResult Ok { get; } = new(CommandResultStatus.Ok, null);

    public static CommandResult NotSupported { get; } = new(CommandResultStatus.NotSupported, null);

    public static CommandResult Failed(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new CommandResult(CommandResultStatus.Failed, reason);
    }
}
