# Architecture — drivers, transports and the canonical model

Status: design. **v1 ships one driver (`mec0003`)** — but the layering is NUT-style on purpose: a
second protocol must be a new project plus one registry line, with **zero** changes to the sampler,
policy, storage, API or UI.

## 1. Why a driver layer

UPS protocols differ wildly: string-descriptor tunnels, HID feature reports, serial lines, SNMP,
vendor dialects. If any of that leaks into the core, every new protocol touches the whole codebase
(the classic NUT-less vendor-app problem). So the core speaks **only a canonical model**; everything
protocol-specific lives in a driver.

## 2. Layers

```
UI (Avalonia desktop / browser)      mecmonctl        external HTTP clients
        │  HTTP/JSON · unix socket · SSE
        └──────────────────┬────────────────────────────────
                     mecmond core
   sampler · policy · storage · events · notifications
                            │   canonical model only
                            │   (UpsSnapshot · UpsCommand · UpsCapabilities · UpsIdentity)
                     DriverRegistry   (compile-time list, no reflection)
                            │
                  IUpsDriver — mec0003 today; qx-serial, usbhid-report, snmp … later
                            │
                  IUpsTransport — Windows HID · Linux usbfs · serial · fake
                            │
                       the device
```

## 3. Canonical model (protocol-neutral)

```csharp
public sealed record UpsSnapshot(
    DateTimeOffset Timestamp,
    double? InputVoltage, double? InputFaultVoltage, double? OutputVoltage,
    int? LoadPercent, double? FrequencyHz, double? BatteryVoltage, double? TemperatureC,
    double? BatteryChargePercent, TimeSpan? RuntimeRemaining,
    UpsFlags Flags, IReadOnlySet<string> StatusTokens);   // StatusTokens are NUT-style: OL, OB, LB, TRIM, BOOST, CAL, FSD … 

public sealed record UpsIdentity(string? Model, string? Firmware, string? Serial, string? Manufacturer);

[Flags] public enum UpsFlags { None, OnBattery, BatteryLow, AvrActive, Fault, LineInteractive,
                               SelfTest, ShutdownActive, BeeperEnabled }

public sealed record UpsCapabilities(
    IReadOnlySet<UpsMeasurement> Measurements,      // what the device can actually report
    IReadOnlySet<UpsCommand> Commands,              // what it can actually execute
    IReadOnlyList<DelayOption> OutputOffDelays,     // the choices it supports (may be empty)
    bool CanCancelOutputOff);
```

- `StatusTokens` are derived once in the core from `Flags` (+ voltages for TRIM/BOOST), so every
  driver gets NUT-compatible status strings for free: `utility_fail` → `OB`, `battery_low` → `LB`,
  AVR + out<in → `TRIM`, AVR + out>in → `BOOST`, `self-test` → `CAL`, `shutdown active` → `FSD`,
  `!utility_fail` → `OL`.
- `UpsCapabilities` declares what the **protocol** can attempt — not what one particular unit
  honours. The MEC0003 driver offers beeper / cancel (other MEC0003 units may support them), so the
  UI keeps those controls enabled and carries the vendor's tip ("Some UPS models do not support
  these commands"). Per-unit behaviour is discovered at runtime (e.g. `shutdown active` going to 1
  after an output-off command is the acknowledgement).
- Nullable numbers, never sentinels: "unknown" is `null` and the UI shows `—`.

## 4. Driver contract

```csharp
public interface IUpsDriver : IAsyncDisposable
{
    UpsIdentity Identity { get; }
    UpsCapabilities Capabilities { get; }
    ValueTask<UpsSnapshot> ReadStatusAsync(CancellationToken ct);
    ValueTask<CommandResult> ExecuteAsync(UpsCommand command, CancellationToken ct);
}

public interface IUpsDriverFactory
{
    string DriverId { get; }                    // stable config id: "mec0003"
    DriverInfo Info { get; }                    // display name, protocol family, doc link,
                                                // pacing (min interval, max in flight)
    bool Matches(DeviceDescriptor device);      // cheap, no I/O: vid/pid/product substring
    ValueTask<ProbeResult> ProbeAsync(IUpsTransport transport, CancellationToken ct);
    IUpsDriver Create(DeviceDescriptor device, IUpsTransport transport, DriverOptions options);
}

public sealed class DriverRegistry              // explicit list — AOT-safe, no assembly scanning
{
    public static DriverRegistry Default { get; } = new(new IUpsDriverFactory[]
    {
        new Mec0003DriverFactory(),
        // add future drivers here — one line each
    });
}
```

The registry type lives in the `src/Mecmon.Drivers/` composition project (namespace
`Mecmon.Core`): it references `Mecmon.Core` and every `Mecmon.Drivers.<Name>` project, so driver
projects only reference `Mecmon.Core` and there is no project cycle.

`UpsCommand` is a closed enum with optional parameters: `BatteryTestQuick`, `BatteryTestTimed`
(+ minutes), `BatteryTestDeep`, `CancelTest`, `ToggleBeeper`, `OutputOff` (+ delay option),
`CancelOutputOff`. NUT names (`test.battery.start.quick`, `beeper.toggle`, `shutdown.stayoff` …)
are the canonical ids; UPSmart labels (`Battery Test 10 Seconds`, …) are the display/alias names.

`CommandResult` is `Ok | NotSupported | Failed(reason)` — never a silent no-op.

## 5. Transports and pacing

```csharp
public interface IUpsTransport : IAsyncDisposable { DeviceDescriptor Device { get; } }

public interface IHidTransport : IUpsTransport       // Windows HID · Linux usbfs
{
    ValueTask<byte[]> GetStringDescriptorAsync(ushort index, ushort length, CancellationToken ct);
    ValueTask<byte[]> GetFeatureReportAsync(byte reportId, int length, CancellationToken ct);
    ValueTask SetFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken ct);
    ValueTask<byte[]> ReadInputReportAsync(byte reportId, int length, CancellationToken ct);
}

public interface ISerialTransport : IUpsTransport    // future (RS232 Q1 / Megatec)
{
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    ValueTask<byte[]> ReadUntilAsync(byte terminator, TimeSpan timeout, CancellationToken ct);
}
```

- A driver declares the transport **kind** it needs; a transport that cannot do an operation throws
  `NotSupportedException` and the driver must not call it (capability flags keep that honest).
- **Pacing is declared by the driver** (`DriverInfo.Pacing`), enforced in the core with a
  `PacedTransport` decorator: MEC0003 = ≥ 500 ms between requests, max 1 in flight (rule 2 of
  `protocol.md` §7). Other protocols can declare different pacing without touching the core.
- Transports are platform implementations behind the same interface: Windows `hid.dll` P/Invoke,
  Linux `ioctl(USBDEVFS_CONTROL)`, a `FakeTransport` for tests/demos, serial later.

## 6. Discovery and matching

- `IDeviceEnumerator` (per platform) lists `DeviceDescriptor`s: `Path`, `VendorId`, `ProductId`,
  `Product`, `Serial?`, `TransportKind`. Config defaults to `0001:0000`.
- Core: enumerate → for each factory in registry order `Matches(...)` → `ProbeAsync` (a cheap read
  that must succeed, e.g. descriptor 1 == `MEC0003` and a parseable Q1) → `Create(...)`.
- **A driver may only probe what it owns.** No generic probing of unknown indices (the MEC0003
  bridge locks up — `protocol.md` §7 rule 4). An unmatched device is logged, not poked.
- `device.driver` in config: `auto` (registry order) or a `DriverId` to force one.
  Driver-specific knobs live under `drivers.<id>`.

## 7. Capabilities drive the UI and the API

- `GET /api/v1/device` returns driver id, info, identity and capabilities.
- The UI builds the *Control* surface from `Capabilities`: a command the driver doesn't declare is
  not offered; if the driver declares it but the model may ignore it, the vendor's own tip is shown
  ("Some UPS models do not support these commands").
- The output-off delay picker is filled from `OutputOffDelays` — MEC0003's is the fixed grid
  (`protocol.md` §4); another protocol can offer a different list or a free field, without UI code.

## 8. Adding a protocol — the checklist

1. New project `src/Mecmon.Drivers.<Name>/` referencing `Mecmon.Core` (+ a transport if the kind is
   new — e.g. an SNMP transport).
2. Implement `IUpsDriverFactory` + `IUpsDriver`: `Matches`, `ProbeAsync`, `ReadStatusAsync`,
   `ExecuteAsync`, `Capabilities`, `Pacing`.
3. Add one line to `DriverRegistry.Default` (plus the project reference in
   `src/Mecmon.Drivers/Mecmon.Drivers.csproj`).
4. Add `tests/DriverConformance` cases (same suite for every driver: snapshot shape, commands vs
   capabilities, pacing, cancellation, stale handling, never-NaN).
5. Add a `docs/compatibility.md` row and a `docs/protocols/<name>.md`.
6. Nothing else — sampler, policy, storage, API, CLI and UI are untouched.

## 9. v1 slice

- `Mecmon.Drivers.Mec0003` — the only registered factory (`MEC0003` string-descriptor protocol).
- Transports: Windows HID, Linux usbfs, Fake.
- `DriverRegistry.Default` contains one entry; the conformance suite is written from day one so a
  second driver cannot cut corners.

## 10. Deliberately not in v1

- **NUT-protocol server (RFC 9271)** — could be added later as an API facade over the canonical
  model; it needs no driver changes.
- **Dynamic plugin loading** — AOT-hostile (reflection, assembly loading). Drivers are compile-time
  references inside the registry; that is the whole extension mechanism.
- **Multiple devices at once** — the model allows N `DeviceSession`s (one sampler per device); v1
  configures one.
- **RS232 Q1 / three-phase / SNMP transports** — each is a driver + (at most) one transport, per §8.
