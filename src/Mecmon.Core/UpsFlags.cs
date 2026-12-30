using System.Diagnostics.CodeAnalysis;

namespace Mecmon.Core;

[Flags]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Fixed by the canonical model in docs/architecture.md.")]
public enum UpsFlags
{
    None = 0,
    OnBattery = 1 << 0,
    BatteryLow = 1 << 1,
    AvrActive = 1 << 2,
    Fault = 1 << 3,
    LineInteractive = 1 << 4,
    SelfTest = 1 << 5,
    ShutdownActive = 1 << 6,
    BeeperEnabled = 1 << 7,
}
