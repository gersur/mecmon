using Mecmon.Drivers.Mec0003;

namespace Mecmon.Driver.Tests;

public sealed class DriverScaffoldTests
{
    [Fact]
    public void Driver_id_matches_config_name()
    {
        Assert.Equal("mec0003", Mec0003DriverInfo.DriverId);
    }
}
