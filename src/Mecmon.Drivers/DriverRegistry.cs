using System.Collections.ObjectModel;
using Mecmon.Drivers.Mec0003;

namespace Mecmon.Core;

public sealed class DriverRegistry
{
    private readonly ReadOnlyCollection<IUpsDriverFactory> _factories;

    public DriverRegistry(IEnumerable<IUpsDriverFactory> factories)
    {
        ArgumentNullException.ThrowIfNull(factories);

        var list = factories.ToList();
        if (list.Any(static factory => factory is null))
        {
            throw new ArgumentException("Driver factories must not contain null.", nameof(factories));
        }

        var duplicate = list
            .GroupBy(static factory => factory.DriverId, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Duplicate driver id '{duplicate.Key}'.", nameof(factories));
        }

        _factories = new ReadOnlyCollection<IUpsDriverFactory>(list);
    }

    public static DriverRegistry Default { get; } = new([new Mec0003DriverFactory()]);

    public IReadOnlyList<IUpsDriverFactory> Factories => _factories;

    public IUpsDriverFactory? Find(string driverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverId);
        return _factories.FirstOrDefault(factory => string.Equals(factory.DriverId, driverId, StringComparison.Ordinal));
    }

    public IEnumerable<IUpsDriverFactory> Matching(DeviceDescriptor device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _factories.Where(factory => factory.Matches(device));
    }
}
