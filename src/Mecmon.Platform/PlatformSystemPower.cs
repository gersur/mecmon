using System.ComponentModel;
using System.Diagnostics;
using Mecmon.Core;

namespace Mecmon.Platform;

public sealed class PlatformSystemPower : ISystemPower
{
    public async Task<bool> RequestShutdownAsync(CancellationToken ct = default)
    {
        if (OperatingSystem.IsWindows())
        {
            return await RunAsync("shutdown.exe", ["/s", "/t", "30"], ct).ConfigureAwait(false);
        }

        if (OperatingSystem.IsLinux())
        {
            if (await RunAsync("systemctl", ["poweroff"], ct).ConfigureAwait(false))
            {
                return true;
            }

            return await RunAsync("shutdown", ["-h", "now"], ct).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task<bool> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            for (var i = 0; i < arguments.Count; i++)
            {
                startInfo.ArgumentList.Add(arguments[i]);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
