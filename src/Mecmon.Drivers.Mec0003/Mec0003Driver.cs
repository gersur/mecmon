using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

internal sealed class Mec0003Driver : IUpsDriver
{
    private const int MaxStatusAttempts = 2;

    private readonly IHidTransport _transport;
    private UpsIdentity? _identity;
    private bool _disposed;

    public Mec0003Driver(IHidTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public UpsIdentity Identity => _identity ?? UpsIdentity.Unknown;

    public UpsCapabilities Capabilities => Mec0003Capabilities.Instance;

    public async ValueTask<UpsSnapshot> ReadStatusAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        await EnsureIdentityAsync(ct).ConfigureAwait(false);

        for (var attempt = 0; attempt < MaxStatusAttempts; attempt++)
        {
            var descriptor = await _transport.GetStringDescriptorAsync(
                Mec0003Commands.StatusIndex,
                Mec0003Commands.DescriptorLength,
                ct).ConfigureAwait(false);

            if (!UsbStringDescriptor.TryDecode(descriptor, out var reply) ||
                !Q1Parser.TryParse(reply, out var reading) ||
                reading.IsAllZero)
            {
                continue;
            }

            return CreateSnapshot(reading);
        }

        throw new UpsProtocolException("MEC0003 Q1 status reply was invalid or all-zero after retries.");
    }

    public async ValueTask<CommandResult> ExecuteAsync(UpsCommand command, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(command);
        ct.ThrowIfCancellationRequested();

        ushort index;
        ushort length;

        switch (command.Kind)
        {
            case UpsCommandKind.BatteryTestQuick:
                index = Mec0003Commands.SelfTestShortIndex;
                length = Mec0003Commands.DescriptorLength;
                break;

            case UpsCommandKind.BatteryTestTimed:
                if (command.Minutes is not { } minutes || minutes is < 1 or > 99)
                {
                    return CommandResult.Failed("Battery test duration must be between 1 and 99 minutes.");
                }

                index = Mec0003Commands.TimedSelfTestIndex;
                length = Mec0003Commands.TimedSelfTestLength(minutes);
                break;

            case UpsCommandKind.BatteryTestDeep:
                index = Mec0003Commands.SelfTestDeepIndex;
                length = Mec0003Commands.DescriptorLength;
                break;

            case UpsCommandKind.CancelTest:
            case UpsCommandKind.CancelOutputOff:
                index = Mec0003Commands.CancelIndex;
                length = Mec0003Commands.DescriptorLength;
                break;

            case UpsCommandKind.ToggleBeeper:
                index = Mec0003Commands.BuzzerIndex;
                length = Mec0003Commands.DescriptorLength;
                break;

            case UpsCommandKind.OutputOff:
                if (command.Delay is not { } delay)
                {
                    return CommandResult.Failed("Output-off requires a delay option.");
                }

                if (!Mec0003Commands.TryGetOutputOffIndex(delay, out index))
                {
                    return CommandResult.Failed($"Unsupported output-off delay option '{delay.Id}'.");
                }

                length = Mec0003Commands.DescriptorLength;
                break;

            default:
                return CommandResult.NotSupported;
        }

        await _transport.GetStringDescriptorAsync(index, length, ct).ConfigureAwait(false);
        return CommandResult.Ok;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        return _transport.DisposeAsync();
    }

    private async ValueTask EnsureIdentityAsync(CancellationToken ct)
    {
        if (_identity is not null)
        {
            return;
        }

        var descriptor = await _transport.GetStringDescriptorAsync(
            Mec0003Commands.FirmwareIndex,
            Mec0003Commands.DescriptorLength,
            ct).ConfigureAwait(false);

        if (!UsbStringDescriptor.TryDecode(descriptor, out var reply))
        {
            _identity = UpsIdentity.Unknown;
            return;
        }

        _identity = new UpsIdentity(
            Model: null,
            Firmware: NormalizeIdentity(reply),
            Serial: null,
            Manufacturer: null);
    }

    private static UpsSnapshot CreateSnapshot(Q1Reading reading)
    {
        return new UpsSnapshot(
            Timestamp: TimeProvider.System.GetUtcNow(),
            InputVoltage: reading.InputVoltage,
            InputFaultVoltage: reading.InputFaultVoltage,
            OutputVoltage: reading.OutputVoltage,
            LoadPercent: reading.LoadPercent,
            FrequencyHz: reading.FrequencyHz,
            BatteryVoltage: reading.BatteryVoltage,
            TemperatureC: reading.TemperatureC,
            BatteryChargePercent: null,
            RuntimeRemaining: null,
            Flags: reading.Flags,
            StatusTokens: UpsStatusTokens.Derive(reading.Flags, reading.InputVoltage, reading.OutputVoltage));
    }

    private static string? NormalizeIdentity(string reply)
    {
        var trimmed = reply.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..].Trim();
        }

        return trimmed.Length == 0 ? null : trimmed;
    }
}
