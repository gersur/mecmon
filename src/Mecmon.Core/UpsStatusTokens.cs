using System.Collections.Frozen;

namespace Mecmon.Core;

public static class UpsStatusTokens
{
    public static IReadOnlySet<string> Derive(UpsFlags flags, double? inputVoltage, double? outputVoltage)
    {
        var tokens = new List<string>(6)
        {
            flags.HasFlag(UpsFlags.OnBattery) ? "OB" : "OL",
        };

        if (flags.HasFlag(UpsFlags.BatteryLow))
        {
            tokens.Add("LB");
        }

        if (flags.HasFlag(UpsFlags.AvrActive) && inputVoltage is { } input && outputVoltage is { } output)
        {
            if (output < input)
            {
                tokens.Add("TRIM");
            }
            else if (output > input)
            {
                tokens.Add("BOOST");
            }
        }

        if (flags.HasFlag(UpsFlags.SelfTest))
        {
            tokens.Add("CAL");
        }

        if (flags.HasFlag(UpsFlags.ShutdownActive))
        {
            tokens.Add("FSD");
        }

        if (flags.HasFlag(UpsFlags.Fault))
        {
            tokens.Add("ALARM");
        }

        return tokens.ToFrozenSet(StringComparer.Ordinal);
    }
}
