namespace Mecmon.Core;

public static class LogEventCatalog
{
    public static IReadOnlyList<string> AllKinds { get; } =
    [
        "power_lost",
        "power_restored",
        "battery_low",
        "shutdown_scheduled",
        "shutdown_cancelled",
        "shutdown_started",
        "ups_fault",
        "self_test_started",
        "self_test_finished",
        "config_changed",
        "command_executed",
        "api_auth_failed",
        "api_token_used",
        "agent_pairing",
    ];

    public static IReadOnlyList<string> Severities { get; } = ["Critical", "Warning", "Info"];

    public static IReadOnlyList<string> Modules { get; } =
        ["Power", "Battery", "Shutdown", "UPS", "Config", "Control", "API", "Agent", "System"];

    public static string Severity(string kind) => kind switch
    {
        "battery_low" or "shutdown_scheduled" or "shutdown_started" or "ups_fault" => "Critical",
        "power_lost" or "api_auth_failed" => "Warning",
        _ => "Info",
    };

    public static string Module(string kind) => kind switch
    {
        "power_lost" or "power_restored" => "Power",
        "battery_low" or "self_test_started" or "self_test_finished" => "Battery",
        "shutdown_scheduled" or "shutdown_cancelled" or "shutdown_started" => "Shutdown",
        "ups_fault" => "UPS",
        "config_changed" => "Config",
        "command_executed" => "Control",
        "api_auth_failed" or "api_token_used" => "API",
        "agent_pairing" => "Agent",
        _ => "System",
    };

    public static string Label(string kind) => kind switch
    {
        "power_lost" => "Mains power lost",
        "power_restored" => "Mains power restored",
        "battery_low" => "Battery low",
        "shutdown_scheduled" => "Shutdown scheduled",
        "shutdown_cancelled" => "Shutdown cancelled",
        "shutdown_started" => "Shutdown started",
        "ups_fault" => "UPS fault",
        "self_test_started" => "Battery self-test started",
        "self_test_finished" => "Battery self-test finished",
        "config_changed" => "Configuration changed",
        "command_executed" => "Command executed",
        "api_auth_failed" => "API authentication failed",
        "api_token_used" => "API token used",
        "agent_pairing" => "Agent pairing request",
        _ => kind,
    };

    public static string[] KindsForSeverity(string severity)
    {
        var result = new List<string>();
        for (var i = 0; i < AllKinds.Count; i++)
        {
            if (string.Equals(Severity(AllKinds[i]), severity, StringComparison.Ordinal))
            {
                result.Add(AllKinds[i]);
            }
        }

        return [.. result];
    }

    public static string[] KindsForModule(string module)
    {
        var result = new List<string>();
        for (var i = 0; i < AllKinds.Count; i++)
        {
            if (string.Equals(Module(AllKinds[i]), module, StringComparison.Ordinal))
            {
                result.Add(AllKinds[i]);
            }
        }

        return [.. result];
    }
}
