using System.Numerics;
using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class UpsFlagsTests
{
    [Fact]
    public void None_is_zero()
    {
        Assert.Equal(0, (int)UpsFlags.None);
    }

    [Fact]
    public void Every_flag_is_a_single_distinct_bit()
    {
        var values = Enum.GetValues<UpsFlags>()
            .Where(static value => value != UpsFlags.None)
            .Select(static value => (uint)value)
            .ToArray();

        Assert.NotEmpty(values);
        Assert.All(values, static value => Assert.Equal(1, BitOperations.PopCount(value)));
        Assert.Equal(values.Length, values.Distinct().Count());
    }

    [Fact]
    public void SelfTest_and_OnBattery_are_independent_flags()
    {
        var flags = UpsFlags.OnBattery | UpsFlags.SelfTest;

        Assert.True(flags.HasFlag(UpsFlags.OnBattery));
        Assert.True(flags.HasFlag(UpsFlags.SelfTest));
        Assert.False(flags.HasFlag(UpsFlags.BatteryLow));
    }
}
