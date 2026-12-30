using Mecmon.Core;
using Mecmon.Transport;

namespace Mecmon.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 &&
            string.Equals(args[0], "device", StringComparison.Ordinal) &&
            string.Equals(args[1], "probe", StringComparison.Ordinal))
        {
            return await ProbeAsync().ConfigureAwait(false);
        }

        Console.WriteLine("Usage: mecmonctl device probe");
        return 1;
    }

    private static async Task<int> ProbeAsync()
    {
        var discovery = new DeviceDiscovery(
            DriverRegistry.Default.Factories,
            DeviceEnumerators.CreateDefault(),
            new PlatformTransportFactory(),
            message => Console.WriteLine("log: {0}", message));

        try
        {
            var sessions = await discovery.DiscoverAsync().ConfigureAwait(false);
            if (sessions.Count == 0)
            {
                Console.WriteLine("No supported UPS found.");
                return 1;
            }

            var failed = false;
            foreach (var session in sessions)
            {
                try
                {
                    var sampler = new UpsSampler(session.Driver);
                    var state = await sampler.PollOnceAsync().ConfigureAwait(false);
                    if (state.Latest is not { } snapshot)
                    {
                        Console.WriteLine(FormattableString.Invariant(
                            $"Device {session.Device.Path}: status read failed: {state.LastError}"));
                        failed = true;
                        continue;
                    }

                    var identity = session.Driver.Identity;
                    Console.WriteLine(FormattableString.Invariant($"Device: {session.Device.Path}"));
                    Console.WriteLine(FormattableString.Invariant($"Driver: {session.Factory.DriverId}"));
                    Console.WriteLine(FormattableString.Invariant($"Firmware: {identity.Firmware ?? "unknown"}"));
                    Console.WriteLine(FormattableString.Invariant(
                        $"Input: {snapshot.InputVoltage:F1} V, Output: {snapshot.OutputVoltage:F1} V, Load: {snapshot.LoadPercent} %, Frequency: {snapshot.FrequencyHz:F1} Hz, Battery: {snapshot.BatteryVoltage:F1} V, Temp: {snapshot.TemperatureC:F1} C"));
                    Console.WriteLine(FormattableString.Invariant($"Status: {string.Join(' ', snapshot.StatusTokens)}"));
                }
                finally
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
            }

            return failed ? 1 : 0;
        }
        catch (Exception ex) when (ex is UpsTransportException or UpsProtocolException or NotSupportedException)
        {
            Console.WriteLine("Probe failed: {0}", ex.Message);
            return 1;
        }
    }
}
