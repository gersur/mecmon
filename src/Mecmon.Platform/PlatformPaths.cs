using Mecmon.Core;

namespace Mecmon.Platform;

public sealed class PlatformPaths : IPaths
{
    private const string ApplicationName = "mecmon";

    public PlatformPaths()
    {
        if (OperatingSystem.IsWindows())
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                ApplicationName);
            ConfigDirectory = root;
            DataDirectory = root;
            ConfigFile = Path.Combine(root, "mecmon.json");
            DatabaseFile = Path.Combine(root, "history.db");
            ApiSocketPath = null;
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            ConfigDirectory = "/etc/mecmon";
            DataDirectory = "/var/lib/mecmon";
            ConfigFile = "/etc/mecmon/mecmon.json";
            DatabaseFile = "/var/lib/mecmon/history.db";
            ApiSocketPath = "/run/mecmon.sock";
            return;
        }

        throw new PlatformNotSupportedException("mecmon is supported on Windows and Linux.");
    }

    public string ConfigDirectory { get; }

    public string ConfigFile { get; }

    public string DataDirectory { get; }

    public string DatabaseFile { get; }

    public string? ApiSocketPath { get; }

    public static IPaths ForCurrentPlatform()
    {
        return new PlatformPaths();
    }
}
