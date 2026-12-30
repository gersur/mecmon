using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Mecmon.Core;

namespace Mecmon.Drivers.Mec0003;

public static class Q1Parser
{
    private const int FieldCount = 8;
    private const int FlagLength = 8;

    public static bool TryParse(string reply, [NotNullWhen(true)] out Q1Reading? reading)
    {
        reading = null;

        if (string.IsNullOrWhiteSpace(reply))
        {
            return false;
        }

        var trimmed = reply.AsSpan().Trim();
        if (trimmed.Length < 2 || trimmed[0] != '(')
        {
            return false;
        }

        var fields = trimmed[1..].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != FieldCount)
        {
            return false;
        }

        if (!TryParseNumber(fields[0], out var inputVoltage) ||
            !TryParseNumber(fields[1], out var inputFaultVoltage) ||
            !TryParseNumber(fields[2], out var outputVoltage) ||
            !int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var loadPercent) ||
            loadPercent < 0 ||
            !TryParseNumber(fields[4], out var frequencyHz) ||
            !TryParseNumber(fields[5], out var batteryVoltage) ||
            !TryParseNumber(fields[6], out var temperatureC) ||
            !TryParseFlags(fields[7], out var flags))
        {
            return false;
        }

        var isAllZero = inputVoltage == 0 &&
                        inputFaultVoltage == 0 &&
                        outputVoltage == 0 &&
                        loadPercent == 0 &&
                        frequencyHz == 0 &&
                        batteryVoltage == 0 &&
                        temperatureC == 0 &&
                        flags == UpsFlags.None;

        reading = new Q1Reading(
            inputVoltage,
            inputFaultVoltage,
            outputVoltage,
            loadPercent,
            frequencyHz,
            batteryVoltage,
            temperatureC,
            flags,
            isAllZero);
        return true;
    }

    private static bool TryParseNumber(string token, out double value)
    {
        return double.TryParse(
                   token,
                   NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                   CultureInfo.InvariantCulture,
                   out value) &&
               double.IsFinite(value);
    }

    private static bool TryParseFlags(string bits, out UpsFlags flags)
    {
        flags = UpsFlags.None;
        if (bits.Length != FlagLength)
        {
            return false;
        }

        foreach (var bit in bits)
        {
            if (bit is not ('0' or '1'))
            {
                return false;
            }
        }

        if (bits[0] == '1')
        {
            flags |= UpsFlags.OnBattery;
        }

        if (bits[1] == '1')
        {
            flags |= UpsFlags.BatteryLow;
        }

        if (bits[2] == '1')
        {
            flags |= UpsFlags.AvrActive;
        }

        if (bits[3] == '1')
        {
            flags |= UpsFlags.Fault;
        }

        if (bits[4] == '1')
        {
            flags |= UpsFlags.LineInteractive;
        }

        if (bits[5] == '1')
        {
            flags |= UpsFlags.SelfTest;
        }

        if (bits[6] == '1')
        {
            flags |= UpsFlags.ShutdownActive;
        }

        if (bits[7] == '1')
        {
            flags |= UpsFlags.BeeperEnabled;
        }

        return true;
    }
}
