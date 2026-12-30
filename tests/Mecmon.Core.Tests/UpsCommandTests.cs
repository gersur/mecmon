using Mecmon.Core;

namespace Mecmon.Core.Tests;

public sealed class UpsCommandTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100)]
    public void TimedBatteryTest_rejects_out_of_range_minutes(int minutes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => UpsCommand.TimedBatteryTest(minutes));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(99)]
    public void TimedBatteryTest_sets_minutes(int minutes)
    {
        var command = UpsCommand.TimedBatteryTest(minutes);

        Assert.Equal(UpsCommandKind.BatteryTestTimed, command.Kind);
        Assert.Equal(minutes, command.Minutes);
        Assert.Null(command.Delay);
    }

    [Fact]
    public void OutputOffAfter_requires_and_sets_a_delay()
    {
        var delay = new DelayOption("3m", TimeSpan.FromMinutes(3));

        var command = UpsCommand.OutputOffAfter(delay);

        Assert.Equal(UpsCommandKind.OutputOff, command.Kind);
        Assert.Same(delay, command.Delay);
        Assert.Throws<ArgumentNullException>(() => UpsCommand.OutputOffAfter(null!));
    }

    [Fact]
    public void CommandResult_factories_set_status_and_reason()
    {
        var failed = CommandResult.Failed("invalid");

        Assert.Equal(CommandResultStatus.Ok, CommandResult.Ok.Status);
        Assert.Equal(CommandResultStatus.NotSupported, CommandResult.NotSupported.Status);
        Assert.Equal(CommandResultStatus.Failed, failed.Status);
        Assert.Equal("invalid", failed.Reason);
        Assert.Throws<ArgumentException>(() => CommandResult.Failed(" "));
    }
}
