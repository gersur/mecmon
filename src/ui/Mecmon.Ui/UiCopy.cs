namespace Mecmon.Ui;

public sealed class UiCopy
{
    public string CommandSupportWarning { get; } = UiText.CommandSupportWarning;

    public string BatteryTestWarning { get; } = UiText.BatteryTestWarning;

    public string LongTestWarning { get; } = UiText.LongTestWarning;

    public string ShutdownWarning { get; } = UiText.ShutdownWarning;

    public string AgentPlaceholder { get; } = UiText.AgentPlaceholder;

    public string Version { get; } = typeof(UiCopy).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public string VersionLabel => FormattableString.Invariant($"v{Version}");
}
