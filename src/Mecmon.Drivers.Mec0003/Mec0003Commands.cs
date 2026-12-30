using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

internal static class Mec0003Commands
{
    public const ushort ProductIndex = 0x01;
    public const ushort StatusIndex = 0x03;
    public const ushort SelfTestShortIndex = 0x04;
    public const ushort SelfTestDeepIndex = 0x05;
    public const ushort TimedSelfTestIndex = 0x06;
    public const ushort BuzzerIndex = 0x07;
    public const ushort CancelIndex = 0x0b;
    public const ushort FirmwareIndex = 0x0c;
    public const ushort RatingsIndex = 0x0d;
    public const ushort BannedBlIndex = 0xf3;
    public const ushort DescriptorLength = 0x66;

    private static readonly DelayOption[] DelayOptions =
    [
        new("30s", TimeSpan.FromSeconds(30)),
        new("35s", TimeSpan.FromSeconds(35)),
        new("40s", TimeSpan.FromSeconds(40)),
        new("47s", TimeSpan.FromSeconds(47)),
        new("53s", TimeSpan.FromSeconds(53)),
        new("60s", TimeSpan.FromSeconds(60)),
        new("2m", TimeSpan.FromMinutes(2)),
        new("3m", TimeSpan.FromMinutes(3)),
        new("4m", TimeSpan.FromMinutes(4)),
        new("5m", TimeSpan.FromMinutes(5)),
        new("6m", TimeSpan.FromMinutes(6)),
        new("7m", TimeSpan.FromMinutes(7)),
        new("8m", TimeSpan.FromMinutes(8)),
        new("9m", TimeSpan.FromMinutes(9)),
    ];

    public static IReadOnlyList<DelayOption> OutputOffDelays { get; } = Array.AsReadOnly(DelayOptions);

    public static ushort TimedSelfTestLength(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, 99);
        return (ushort)(0x64 + (minutes % 10) + ((minutes / 10) << 4));
    }

    public static bool TryGetOutputOffIndex(DelayOption delay, out ushort index)
    {
        ArgumentNullException.ThrowIfNull(delay);

        for (var i = 0; i < DelayOptions.Length; i++)
        {
            if (DelayOptions[i] == delay)
            {
                index = (ushort)(((i + 1) << 4) | 0x08);
                return true;
            }
        }

        index = 0;
        return false;
    }
}
