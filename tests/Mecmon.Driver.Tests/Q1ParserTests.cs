using Mecmon.Core;
using Mecmon.Drivers.Mec0003;

namespace Mecmon.Driver.Tests;

public sealed class Q1ParserTests
{
    [Fact]
    public void Parses_nominal_capture()
    {
        var parsed = Q1Parser.TryParse(TestProtocol.Q1Nominal, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.Equal(237.0, reading.InputVoltage, 3);
        Assert.Equal(0.0, reading.InputFaultVoltage, 3);
        Assert.Equal(237.0, reading.OutputVoltage, 3);
        Assert.Equal(37, reading.LoadPercent);
        Assert.Equal(50.0, reading.FrequencyHz, 3);
        Assert.Equal(13.4, reading.BatteryVoltage, 3);
        Assert.Equal(29.0, reading.TemperatureC, 3);
        Assert.Equal(UpsFlags.LineInteractive, reading.Flags);
        Assert.False(reading.IsAllZero);
    }

    [Fact]
    public void Parses_self_test_running_capture()
    {
        var parsed = Q1Parser.TryParse(TestProtocol.Q1SelfTestRunning, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.True(reading.Flags.HasFlag(UpsFlags.OnBattery));
        Assert.True(reading.Flags.HasFlag(UpsFlags.SelfTest));
        Assert.True(reading.Flags.HasFlag(UpsFlags.LineInteractive));
        Assert.False(reading.Flags.HasFlag(UpsFlags.AvrActive));
        Assert.False(reading.IsAllZero);
    }

    [Fact]
    public void Parses_self_test_end_capture()
    {
        var parsed = Q1Parser.TryParse(TestProtocol.Q1SelfTestEnded, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.True(reading.Flags.HasFlag(UpsFlags.OnBattery));
        Assert.False(reading.Flags.HasFlag(UpsFlags.SelfTest));
        Assert.True(reading.Flags.HasFlag(UpsFlags.LineInteractive));
    }

    [Fact]
    public void Parses_shutdown_active_capture()
    {
        var parsed = Q1Parser.TryParse(TestProtocol.Q1ShutdownActive, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.True(reading.Flags.HasFlag(UpsFlags.AvrActive));
        Assert.True(reading.Flags.HasFlag(UpsFlags.LineInteractive));
        Assert.True(reading.Flags.HasFlag(UpsFlags.ShutdownActive));
    }

    [Fact]
    public void Flags_all_zero_capture()
    {
        var parsed = Q1Parser.TryParse(TestProtocol.Q1AllZero, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.True(reading.IsAllZero);
        Assert.Equal(UpsFlags.None, reading.Flags);
    }

    [Theory]
    [InlineData("10000000", UpsFlags.OnBattery)]
    [InlineData("01000000", UpsFlags.BatteryLow)]
    [InlineData("00100000", UpsFlags.AvrActive)]
    [InlineData("00010000", UpsFlags.Fault)]
    [InlineData("00001000", UpsFlags.LineInteractive)]
    [InlineData("00000100", UpsFlags.SelfTest)]
    [InlineData("00000010", UpsFlags.ShutdownActive)]
    [InlineData("00000001", UpsFlags.BeeperEnabled)]
    public void Maps_each_status_bit_position(string bits, UpsFlags expected)
    {
        var reply = FormattableString.Invariant($"(237.0 000.0 237.0 037 50.0 13.4 29.0 {bits}");

        var parsed = Q1Parser.TryParse(reply, out var reading);

        Assert.True(parsed);
        Assert.NotNull(reading);
        Assert.Equal(expected, reading.Flags);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("237.0 000.0 237.0 037 50.0 13.4 29.0 00001000")]
    [InlineData("(\u000404.0 000.0 104.0 037 50.0 13.4 29.0 00101000")]
    [InlineData("(237.0 000.0 237.0 037 50.0 13.4 29.0 0000100")]
    [InlineData("(237.0 000.0 237.0 037 50.0 13.4 29.0 0000100X")]
    [InlineData("(237.0 000.0 237.0 -1 50.0 13.4 29.0 00001000")]
    [InlineData("(NaN 000.0 237.0 037 50.0 13.4 29.0 00001000")]
    [InlineData("(Infinity 000.0 237.0 037 50.0 13.4 29.0 00001000")]
    [InlineData("(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000 extra")]
    public void Rejects_malformed_replies(string reply)
    {
        var parsed = Q1Parser.TryParse(reply, out var reading);

        Assert.False(parsed);
        Assert.Null(reading);
    }
}
