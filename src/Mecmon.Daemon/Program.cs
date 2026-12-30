using System.Runtime.InteropServices;
using Mecmon.Platform;

namespace Mecmon.Daemon;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string? configPath = null;
        var checkConfig = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config":
                    if (++i >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --config");
                        PrintUsage();
                        return 1;
                    }

                    configPath = args[i];
                    break;
                case "--check-config":
                    checkConfig = true;
                    break;
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
                default:
                    Console.Error.WriteLine("Unknown option: {0}", args[i]);
                    PrintUsage();
                    return 1;
            }
        }

        var paths = PlatformPaths.ForCurrentPlatform();
        if (checkConfig)
        {
            return CheckConfig(configPath ?? paths.ConfigFile);
        }

        using var balloonNotifier = OperatingSystem.IsWindows() ? new WindowsBalloonNotifier() : null;
        using var host = new DaemonHost(paths, configPath, userNotifier: balloonNotifier);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };
        using var sigterm = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                cts.Cancel();
            });

        return await host.RunAsync(cts.Token).ConfigureAwait(false);
    }

    private static int CheckConfig(string configPath)
    {
        try
        {
            if (File.Exists(configPath))
            {
                _ = Mecmon.Core.ConfigJson.LoadFile(configPath);
            }

            Console.WriteLine("config ok");
            return 0;
        }
        catch (Exception ex) when (ex is Mecmon.Core.ConfigLoadException or Mecmon.Core.ConfigValidationException)
        {
            Console.Error.WriteLine("Configuration error: {0}", ex.Message);
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage: mecmond [--config path] [--check-config]");
    }
}
