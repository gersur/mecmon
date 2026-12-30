using Mecmon.Core;

namespace Mecmon.Ui;

public static class UiText
{
    public const string CommandSupportWarning = "Some UPS models do not support these commands.";
    public const string BatteryTestWarning = "A battery test may not be cancellable and can run to completion.";
    public const string LongTestWarning = "Not recommended — tests of 10 minutes or more may not run for the expected duration.";
    public const string ShutdownWarning = "The UPS output turns back on when you press the UPS button or when mains power returns.";
    public const string AgentPlaceholder = "Agent pairing is not available in this version.";

    public static string EventLabel(string kind) => LogEventCatalog.Label(kind);

    public static string EventSeverity(string kind) => LogEventCatalog.Severity(kind);

    public static string EventModule(string kind) => LogEventCatalog.Module(kind);

    public static string EventDescription(UiEvent apiEvent)
    {
        ArgumentNullException.ThrowIfNull(apiEvent);
        var parts = new List<string>(3) { EventLabel(apiEvent.Kind) };
        if (!string.IsNullOrWhiteSpace(apiEvent.Detail))
        {
            parts.Add(apiEvent.Detail);
        }

        if (apiEvent.DurationSeconds is { } duration)
        {
            parts.Add(FormattableString.Invariant($"duration={duration:0.###}s"));
        }

        return string.Join(" — ", parts);
    }

    public static string PolicyStateLabel(string state) => state switch
    {
        "onMains" => "On AC power",
        "onBattery" => "Running on battery",
        "shuttingDown" => "Shutting down UPS and PC",
        _ => state,
    };

    public static string StatusTokenLabel(string token) => token switch
    {
        "OL" => "Online",
        "OB" => "On battery",
        "LB" => "Low battery",
        "TRIM" => "Voltage trim",
        "BOOST" => "Voltage boost",
        "CAL" => "Self-test",
        "FSD" => "Shutdown scheduled",
        "ALARM" => "Fault",
        _ => token,
    };

    public static string CommandLabel(string id) => id switch
    {
        "battery_test_10s" => "Battery Test 10 Seconds",
        "battery_low_voltage_test" => "Battery Low Voltage Test",
        "switch_buzzer" => "Switch Buzzer",
        "cancel_test" => "Cancel Test",
        "cancel_shutdown" => "Cancel Shutdown",
        "battery_test_minutes" => "Battery Test (1-99) Minute(s)",
        "shutdown_os_and_ups" => "Shutdown OS and UPS",
        _ => id,
    };
}
