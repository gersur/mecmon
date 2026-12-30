using Mecmon.Core;
using Mecmon.Drivers.Mec0003;

namespace Mecmon.Driver.Tests;

public sealed class DriverRegistryTests
{
    [Fact]
    public void Default_registers_only_mec0003()
    {
        var factory = Assert.Single(DriverRegistry.Default.Factories);

        Assert.Equal("mec0003", factory.DriverId);
        Assert.IsType<Mec0003DriverFactory>(factory);
    }

    [Fact]
    public void Find_returns_factory_by_config_id()
    {
        var factory = DriverRegistry.Default.Find("mec0003");

        Assert.NotNull(factory);
        Assert.Equal("mec0003", factory.DriverId);
        Assert.Null(DriverRegistry.Default.Find("unknown"));
    }

    [Fact]
    public void Matching_filters_devices_with_factory_matches()
    {
        var matched = DriverRegistry.Default.Matching(TestProtocol.Mec0003Device).ToList();
        var unmatched = DriverRegistry.Default.Matching(TestProtocol.Mec0003Device with { VendorId = 0x0002 }).ToList();

        Assert.Single(matched);
        Assert.Empty(unmatched);
    }

    [Fact]
    public void Constructor_copies_the_factory_list()
    {
        var factories = new List<IUpsDriverFactory> { new Mec0003DriverFactory() };
        var registry = new DriverRegistry(factories);

        factories.Clear();

        Assert.Single(registry.Factories);
    }

    [Fact]
    public void Duplicate_driver_ids_are_rejected()
    {
        var factories = new IUpsDriverFactory[]
        {
            new Mec0003DriverFactory(),
            new Mec0003DriverFactory(),
        };

        Assert.Throws<ArgumentException>(() => new DriverRegistry(factories));
    }

    [Fact]
    public void Null_factories_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DriverRegistry(null!));
        Assert.Throws<ArgumentException>(() => new DriverRegistry([null!]));
    }

    [Fact]
    public void Find_validates_the_driver_id()
    {
        Assert.Throws<ArgumentNullException>(() => DriverRegistry.Default.Find(null!));
        Assert.Throws<ArgumentException>(() => DriverRegistry.Default.Find(" "));
    }
}
