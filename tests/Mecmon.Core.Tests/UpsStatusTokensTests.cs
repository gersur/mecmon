using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class UpsStatusTokensTests
{
    [Fact]
    public void Online_unit_reports_ol()
    {
        var tokens = UpsStatusTokens.Derive(UpsFlags.LineInteractive, 237.0, 237.0);

        Assert.Equal(new[] { "OL" }, tokens);
    }

    [Fact]
    public void Battery_low_fault_self_test_and_shutdown_tokens_are_derived()
    {
        var flags = UpsFlags.OnBattery | UpsFlags.BatteryLow | UpsFlags.Fault | UpsFlags.SelfTest | UpsFlags.ShutdownActive;

        var tokens = UpsStatusTokens.Derive(flags, 237.0, 237.0);

        Assert.Contains("OB", tokens);
        Assert.Contains("LB", tokens);
        Assert.Contains("ALARM", tokens);
        Assert.Contains("CAL", tokens);
        Assert.Contains("FSD", tokens);
        Assert.DoesNotContain("OL", tokens);
    }

    [Theory]
    [InlineData(240.0, 220.0, "TRIM")]
    [InlineData(220.0, 240.0, "BOOST")]
    public void Avr_direction_depends_on_voltages(double inputVoltage, double outputVoltage, string expectedToken)
    {
        var tokens = UpsStatusTokens.Derive(UpsFlags.AvrActive, inputVoltage, outputVoltage);

        Assert.Contains(expectedToken, tokens);
    }

    [Theory]
    [InlineData(237.0, 237.0)]
    [InlineData(null, 237.0)]
    [InlineData(237.0, null)]
    public void Avr_without_a_direction_adds_no_trim_or_boost_token(double? inputVoltage, double? outputVoltage)
    {
        var tokens = UpsStatusTokens.Derive(UpsFlags.AvrActive, inputVoltage, outputVoltage);

        Assert.DoesNotContain("TRIM", tokens);
        Assert.DoesNotContain("BOOST", tokens);
        Assert.Equal(new[] { "OL" }, tokens);
    }
}
