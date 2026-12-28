# The MEC0003 (0001:0000) UPS protocol

Everything we know about how UPSmart talks to this UPS, and what a replacement must implement.
Verified against the physical unit on 2026-12-27/28 (**Kenika KE-600**, bridge `MEC0003`, firmware `V3.8`),
cross-checked against several independent sources — NUT's `ebkpro` / `krauler` / `hunnox` subdrivers,
the `mec0003-ups` project, `gcups-rs` and `Kri-stof/energenie-ups-linux` (§9).

**Bottom line:** it is the Megatec **Q1** serial command set, tunnelled through **USB string
descriptor requests**. There is no write channel: *the string-descriptor index IS the command*.

> **Provenance.** Everything here was derived by interoperability analysis — observing the device
> and studying how the vendor (UPSmart) application talks to it — plus public sources. No vendor
> code, binary or asset is redistributed in this repository; the short excerpts shown (the
> `hid.dll` behaviour note, one small dispatcher excerpt) are minimal and quoted only to document a
> wire-format fact. Not affiliated with or endorsed by Guangdong IDBK Software Technology Co., Ltd.
> See `NOTICE`.

## 1. Device identity

| | |
|---|---|
| USB VID:PID | `0001:0000` (generic; not unique to this product) |
| HID interface path | `\\?\hid#vid_0001&pid_0000#<instance>#{4d1e55b2-f16f-11cf-88cb-001111000030}` |
| HID usage page / usage | `0x86` (a reserved page in the HID **Power** range 0x84–0x87 — not the defined Power Device page 0x84) / `0x04` |
| Report lengths (caps) | input **9**, output **0**, feature **16** bytes |
| String descriptor 1 | `MEC0003` (product / bridge name) |
| String descriptor `0x0c` (= alias `I`) | `#                           V3.8      \r` → firmware **V3.8** |
| String descriptor `0x0d` (= alias `F`) | `#   .   .  12.00   . \r` (ratings) |

The instance id (`8&2053f39a&0&0000` here) is not stable — **enumerate by VID:PID**, never hard-code
the path (the old `ups_status.py` did, and its hard-coded instance id no longer matches).

## 2. The HID facade is a facade

The descriptor sits in the HID **Power** page range (page `0x86`, reserved there), but the real USB
traffic isn't HID reports:

- `HidD_GetFeature` / `HidD_SetFeature` fail: report ids 1–3 return `ERROR_GEN_FAILURE` (31),
  ids 0 and 4–8 return `ERROR_INVALID_PARAMETER` (87) — that is the whole range we tested
  (ids 0–8, 16-byte buffers). Calling the app's own path
  (`DeviceIoControl` with `0xB0192` = `IOCTL_HID_SET_FEATURE`, what UPSmart's `SendFeatureReport`
  does) fails the same way.
- `IOCTL_HID_GET_REPORT_DESCRIPTOR` failed with error 1.
- Nobody answers HID `GET_REPORT`, writes to the interrupt OUT endpoint time out (community).
- Yet `HidD_GetIndexedString` does work — because that is a **string descriptor** request.

**Do not send HID reports. There is nothing there but STALLs and lock-ups.**

## 3. The real channel — USB string descriptors

One control transfer on endpoint 0, standard `GET_DESCRIPTOR`, type *string*, and the **index is the
command**:

```
bmRequestType  0x80        (device → host, standard, device)
bRequest       0x06        GET_DESCRIPTOR
wValue         0x0300 | index
wIndex         0x0409      LANGID en-US (the device declares only 0x0409; community notes say it must be)
wLength        0x66        (102) — exactly this for reads, see §7
```

Reply is a normal UTF-16LE string descriptor: `[0]` = `bLength`, `[1]` = `0x03`, then the reply text
as UTF-16LE, CR-terminated.

### On Windows

```csharp
// SetupDiGetClassDevsW(&GUID_DEVINTERFACE_HID {4d1e55b2-f16f-11cf-88cb-001111000030},
//                     nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE)
// → SetupDiEnumDeviceInterfaces / SetupDiGetDeviceInterfaceDetailW → pick VID 0x0001, PID 0x0000
// → CreateFileW(path, GENERIC_READ|GENERIC_WRITE, FILE_SHARE_READ|FILE_SHARE_WRITE, ...)

HidD_GetIndexedString(hid, index, wcharBuf, byteLength);   // hid.dll, dynamically resolved
```

`HidD_GetIndexedString` is what UPSmart resolves from `hid.dll` by `GetProcAddress` — the binary has
imports for `SetupDi*`/`CreateFileA`/`DeviceIoControl` but loads `HidD_GetIndexedString`,
`HidD_SetFeature`, `HidD_GetFeature`, `HidD_GetAttributes`, … at run time (also two hidapi-style
names, `hid_get_feature_report` / `hid_send_feature_report`).

Behaviour of the Windows system library, decompiled from `C:\Windows\System32\hid.dll` (Ghidra)
— quoted to document the call shape; not redistributed code:

```c
BOOL HidD_GetIndexedString(HANDLE h, ULONG index, PVOID buf, DWORD len) {
    DWORD ret = 0;
    return DeviceIoControl(h, 0xB01E2 /* IOCTL_HID_GET_INDEXED_STRING */,
                           &index, 4,      // input = the index only, no language id
                           buf, len,       // output length is ours to choose
                           &ret, NULL);
}
```

So we control the index and the output length; the driver supplies `wIndex` (this device declares
only 0x0409).

**Measured on this unit (2026-12-28), with a CPU burner running so the load visibly changes:**

| `BufferLength` passed | result |
|---|---|
| 64, 66, 68, 80 | transfer **fails** (reply is 96 bytes; buffer too small) |
| 96, 98 | succeeds, **stale cache** (load stuck at the old value) |
| **100 (0x64)** | **refreshes** — next reads show the new load; 35 distinct replies in 40 reads at 0.7 s |
| 102, 104, 106, 128, 160, 200, 254, 510, 1024 | succeed but only replay the cache |

⇒ The bridge refreshes only when the wire `wLength` is exactly `0x66`, and the measurements are
consistent with the Windows HID stack sending `wLength = BufferLength + 2` (inferred, not captured
on the wire). **On Windows pass `BufferLength = 0x64` (100 bytes);** on
Linux/usbfs set `wLength = 0x66` directly. UPSmart does exactly this — Ghidra shows its wrapper
`hid_get_megatec_string` calling `HidD_GetIndexedString(handle, index, buf, len - 2)` with
`len = 0x66` pushed by the poll function at `0x44b35c`.

### On Linux

No libusb needed. Open `/dev/bus/usb/<bus>/<dev>` and issue the same control transfer through usbfs:

```c
struct usbdevfs_ctrltransfer t = {
    .bRequestType = 0x80, .bRequest = 0x06,
    .wValue = 0x0300 | index, .wIndex = 0x0409, .wLength = 0x66,
    .timeout = 1000, .data = buf /* 0x66 bytes */
};
ioctl(fd, USBDEVFS_CONTROL /* _IOWR('U',0,struct usbdevfs_ctrltransfer) */, &t);
```

Find the device by reading `/sys/bus/usb/devices/*/idVendor` + `idProduct` (0001/0000) → busnum +
devnum → node. The `usbhid` driver may stay bound; string requests work alongside it (documented;
verify on the Pi in phase 3). Parse the descriptor: `bLength`, `bDescriptorType == 3`, UTF-16LE to
`\r`.

## 4. Command table (index → serial command)

| index | command | UPSmart label (Control dialog) | wLength |
|---|---|---|---:|
| `0x01` | — | — (product string `MEC0003`) | 0x66 |
| `0x02` | — | — (bridge status text `UPS No Ack`) | 0x66 |
| `0x03` | `Q1` | — (status reply, see §5) | 0x66 |
| `0x0c` | `I` | — (identification / firmware → `# … V3.8 …`) | 0x66 |
| `0x0d` | `F` | — (ratings → `# … 12.00 …`) | 0x66 |
| `0x04` | `T` | **Battery Test 10 Seconds** | 0x66 |
| `0x05` | `TL` | **Battery Low Voltage Test** | 0x66 |
| `0x0b` | `C` / `CT` | **Cancel Test** *and* **Cancel Shutdown** (one index for both) | 0x66 |
| `0x07` | `Q` | **Switch Buzzer** | 0x66 |
| `0x06` | `T<n>` | **Battery Test N Minute(s)** (1–99) | `0x64 + (n%10) + ((n/10)<<4)` (UPSmart's formula — implemented) |
| `0x_8` grid (see below) | `S<mm>` | **Shutdown OS and UPS** — output off after the grid delay, **stay off** | 0x66 |
| `0x_0` grid | `S<mm>R<rrrr>` | same, **restore when mains returns** — not implemented | — |
| `0xf3` | `BL` | — **banned: locks some bridges** | 0x66 |

- `T` / `TL` / `CT` / `Q` / `T<n>` / `S…` are **completion-only**: there is no ASCII ACK. A completed
  transfer means the request was received; the bridge then returns `UPS No Ack` (`(… )`) text.
- The delay is a **fixed grid**, not free-form minutes: 30 / 35 / 40 / 47 / 53 s, 60 s, then 2–9 min
  (grid table under the verified bullet below). UPSmart exposes it as *Time to Shut down OS before
  UPS Turns off: Min(s)* (param key `DelayOFFTime`, picked from a combo box). Measured on this PC
  (2026-12-28, 134 shutdowns over 120 days): median **12 s**, p90 **21 s**, worst **126 s**, zero
  unclean shutdowns — hence our default of **3 minutes** (`shutdown.upsOutputDelayMinutes`) —
  ~15x the median, 1.4x the worst.
- **Verified on this unit (2026-12-28): commands use the same request shape as reads** (Windows
  `BufferLength = 0x64`; the bridge answers `UPS No Ack`, which means "received, no ASCII ack"):
  - `T` / **Battery Test 10 Seconds** (`0x04`) **works.** Within ~1 s `utility fail` **and**
    `self-test` go to `1`, the AVR bit clears, output moves to ~220 V (inverter), the load reading
    rises ~10 points, and it ends by itself after ~10 s. The battery sags ~0.5 V per test.
  - `Q` / **Switch Buzzer** (`0x07`) — **no observable effect** (status byte unchanged).
  - `CT` / **Cancel Test** (`0x0b`) — **no effect**: issued 6 s into a 10 s test, the test still ran
    to completion. **Do not design anything that relies on cancelling a pending UPS command on
    this unit** — once sent, it will happen.
- **`T<n>` uses UPSmart's own length formula** `0x64 + (n%10) + ((n/10)<<4)`, read out of its
  dispatcher assembly. For n ≤ 9 that is identical to NUT's `0x64 + n`; for n ≥ 10 the two differ
  and the **device's decode has never been observed**, so durations ≥ 10 min are unverified.
  Consequence for the UI: warn from **10 minutes upward** ("tests of 10 minutes or more may not
  run for the expected duration"), allow 1–9 without a warning, and warn that a battery test may
  not be cancellable. UI copy stays **model-neutral** — the verification unit is one Kenika KE-600,
  but the app ships for other MEC0003 units.
- Any index not in this table → `UPS No Ack` at best, a **bridge lock-up** at worst. Never probe
  unknown indices (this is what kills `nutdrv_qx` autodetection and `usbhid-ups`).
- **`S<mm>` (stay off) is verified on this unit (2026-12-28).** The delay is a fixed **grid** in the
  index high nibble — `0x58 + (minutes<<4)` for minutes 1–9, and the grid extends lower (GreenCell's
  GCUPS app, via `gcups-rs` PROTOCOL.md; matches UPSmart's dispatcher for minutes ≥ 1):

  | index | delay | index | delay |
  |---|---|---|---|
  | `0x18` | 30 s | `0x68` | 60 s |
  | `0x28` | 35 s | `0x78` | 2 min |
  | `0x38` | 40 s | **`0x88`** | **3 min — verified live** |
  | `0x48` | 47 s | `0x98` | 4 min |
  | `0x58` | 53 s | `0xA8` … `0xE8` | 5 … 9 min |

  Low nibble `0` (`0x10` … `0xE0`) is the same grid for "shutdown then restore when mains returns".
  **`0x58` is 53 s, not a zero-minute / immediate delay** — so NUT's `S01R0000 → 0x58` is a ~53 s
  delay. Length is `0x66` (Windows `BufferLength = 0x64`); the serial builder writes `S` + two ASCII
  digits + `\r`.
  Observed: bridge replied `UPS No Ack`, the **`shutdown active` bit went to 1 within 1.4 s**, and
  the output was cut **exactly at T+3 min** (command ≈21:37:11 → cut 21:40). OS shutdown had finished at
  21:37:59 — a 2 min 18 s margin, clean (Event 6006, no 6008 / Kernel-Power 41). The bridge came
  back fine. Full log: `docs/shutdown-test.md`.
- **Unverified claims from `gcups-rs`** (GreenCell GCUPS app analysis, code partly LLM-written):
  index `0x0a` as a *wake-up / restore power* command · `I` (`0x0c`) returning a model string
  (`# 2000VA`) on GreenCell units instead of firmware (`# V3.8` here) · its PROTOCOL.md quotes
  `wIndex 0x0000` and `wLength 96`, which conflicts with `mec0003-ups` (0x0409 / 0x66), NUT
  (`langid_fix`) and our own length sweep — treat that as an error until someone reproduces it.
- The **restore** form (`S<mm>R<rrrr>`) is **not implemented and not needed.** Its encoding above
  comes from UPSmart's code only and was never tested; the nightly flow does not require it, because
  the unit is expected to **auto-restart its output when mains returns after being removed** (the
  AWP/Micronet product pages list "Auto restart" as a feature). Note the two cases are different: *mains present the
  whole time* → stay-off holds until the button (verified 2026-12-28); *mains removed and later
  restored* → auto-restart expected, **to be confirmed after the first nightly run**.
- `S…` cuts the outlet: never send it while anything you care about is still running.

## 5. Q1 reply format

```
(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000
```

| field | example | meaning |
|---|---|---|
| 1 | `237.0` | input voltage, V |
| 2 | `000.0` | input-fault voltage, V |
| 3 | `237.0` | output voltage, V |
| 4 | `037` | load, % |
| 5 | `50.0` | frequency, Hz |
| 6 | `13.4` | battery voltage, V |
| 7 | `29.0` | temperature, °C |
| 8 | `00001000` | 8 status bits, left→right |

Status bits, left→right:

| pos | bit | flag | 1 means |
|---|---|---|---|
| 1 | b7 | utility fail | **on battery** (mains lost) |
| 2 | b6 | battery low | battery exhausted |
| 3 | b5 | AVR | AVR active (buck or boost) |
| 4 | b4 | UPS fault | fault |
| 5 | b3 | line-interactive | this unit is line-interactive (reads `1` here) |
| 6 | b2 | self-test | test in progress |
| 7 | b1 | shutdown active | shutdown pending |
| 8 | b0 | beeper | beeper enabled — **never observed to change** on the KE-600 (stayed `0` even during a self-test) |

Note the earlier draft `ups_status.py` labelled position 5 "standby" — it is the
**line-interactive topology bit**; on the Kenika it is `1` while on mains.

Position 3 is the AVR bit and we can now read it directly: on this unit it is `1` while the UPS is
bucking (e.g. in 241 V / out 205 V) and `0` during a self-test, when the inverter feeds the load.

**A self-test sets `utility fail` (pos 1) together with `self-test` (pos 6)** — measured
`00101000` → `10001100` → `10001000` → `00101000` over a 10 s test. The policy layer must ignore
`utility fail` while `self-test` is set, otherwise running a test starts the shutdown countdown.

**Known chip quirk** (`VTFLAB/nut-krauler-mec0003-fix`, CLASSIC PRO UPS1200LX through NUT's `krauler`
subdriver): the **2nd byte of the Q1 string can arrive as the descriptor type** (`0x03` / `0x04`)
instead of the first digit — e.g. `(\x0404.0 …` where it should read `(104.0 …`. Never seen on the
KE-600, but the parser must validate (reply starts `(`, numeric fields) and retry rather than accept
garbage.

**Position 7 (`shutdown active`) is our acknowledgement for output-off commands.** After sending
`S03` the status went `00101000` → `00101010` within 1.4 s and stayed there until the cut — so the
daemon can confirm a pending UPS shutdown instead of assuming the command worked.

## 6. Which replies we saw on this unit

| index | reply (as read) | meaning |
|---|---|---|
| `0x01` | `MEC0003` | bridge name |
| `0x03` | `(237.0 000.0 237.0 037 50.0 13.4 29.0 00001000\r` | Q1, load 37 %, batt 13.4 V, 29.0 °C |
| `0x0c` | `#                           V3.8      \r` | `I` — firmware V3.8 |
| `0x0d` | `#   .   .  12.00   . \r` | `F` — ratings (mostly blank on this model) |
| everything else `0x00`..`0x20` | `UPS No Ack` | bridge answer for unsupported indices |

The reply strings we observed carried a trailing `\r` (sometimes `\r\r` because the C API adds a
terminator). Trim and strip CR before parsing.

## 7. Timing, pacing and lock-up rules — mandatory

These are not suggestions; getting them wrong makes the device *look* fine while silently lying, or
bricks it until replug.

1. **The read length must be exact — `wLength = 0x66` (102) on the wire.** Any other length returns
   the cached reply and never refreshes (measured: 96/98 stale, 102+ stale, ≤80 fails). In practice:
   **usbfs/libusb → `wLength = 0x66`; Windows `HidD_GetIndexedString` → `BufferLength = 0x64` (100)**,
   because the HID stack adds 2 — see §3.
2. **≥ 500 ms between any two requests, single-flight.** A request arriving while the bridge is
   still exchanging with the UPS can lock it: every control transfer then fails (`EIO`, errno -71)
   until the device is physically replugged. **Try a software USB reset first**: `usbreset` → sysfs
   `authorized` 0→1 cycle → xHCI controller rebind (`carl0sfelipe/nobreak-omarchy`'s autoheal does
   exactly that on a timer). The vendor software sends one request per timer tick.
3. **After power-up `Q1` returns all zeros** until the bridge has talked to the UPS once; discard
   that sample and ask again a few seconds later.
4. **Never probe**: only the indices in §4. Unknown requests can lock it (same as #2).
5. **Do not let `usbhid`/autodetect probe it** (nutdrv_qx autodetection, usbhid-ups). The kernel
   `usbhid` driver staying bound is fine; *other tools* are not.
6. **Gate on `self-test`.** A running self-test sets `utility fail` (§5); never treat that as a
   mains failure.
7. **Treat every UPS command as final.** `CT` (`0x0b`) does nothing on this unit, so a sent `S…`
   cannot be recalled — send it only when the shutdown is already committed.
8. **One talker per device, across processes too.** Never run alongside the vendor app, NUT's
   driver, or another reader (`mec0003-ups`) — interleaved requests are what locks the bridge.
   On Windows the OS enforces this (the vendor app holds the device exclusively, WinError 32);
   on Linux nothing does, so our daemon must be the only process touching `/dev/bus/usb`.

Consequence for the implementation: one sampler loop, one request in flight, a hard 500 ms floor
between requests, a stale-sample state (never synthesise values), and no other component ever talks
to the device.

## 8. Why UPSmart behaves the way it does

From the UPSmart.exe binary (Qt 4, 32-bit, 2015, `requireAdministrator`, 4.4 MB):

- Enumerates HID **with `SetupDi*`**, opens the interface with `CreateFileA`, drives it with
  `HidD_GetIndexedString` (resolved at run time) — i.e. **the same channel as §3**.
- Contains a `SendFeatureReport` method (`DeviceIoControl(handle, 0xB0192, buf, len, …, OVERLAPPED)`
  and `GetOverlappedResult`, strings `Send Feature Report DeviceIoControl` /
  `Send Feature Report GetOverLappedResult`) — but the wrapper has **no static callers** and every
  `SET_FEATURE` we issued fails; consistent with the bridge having no usable feature-report path.
- Also ships RS232 (QextSerialPort), SNMP++ v3 (UPS-MIB agent/traps) and WinPcap — i.e. UPSmart
  handles several transports / three-phase / SNMP UPSes. Our scope is only this bridge.

## 9. Where this comes from

Everything marked **yes** was verified on one **Kenika KE-600** (MEC0003 bridge, VID_0001/PID_0000,
firmware V3.8) on 2026-12-28. Other MEC0003 units share the bridge but were not tested, so the
application's user-facing copy must never claim a behaviour is specific to "this unit".

| Claim | Source | Verified here? |
|---|---|---|
| index → command table | NUT `drivers/nutdrv_qx.c`, `ebkpro` subdriver | partly — `0x01/0x03/0x0c/0x0d` read, `0x04` and `S03` (`0x88`) executed here |
| 500 ms pacing floor, bridge lock-up, all-zero Q1 after power-up, **`usbhid` may stay bound** (string requests work alongside it), one talker at a time | `jeroentrappers/mec0003-ups` README (Energenie 1200VA, Debian 13) | policy adopted; pacing partly re-tested (0.7 s fine), lock-up never reproduced; the `usbhid` coexistence is their report, not ours |
| HID reports dead | own probe: `HidD_GetFeature`/`SetFeature`/`DeviceIoControl` fail | **yes** |
| string descriptor content | own probe `HidD_GetIndexedString(0..0x20)` | **yes** |
| read length rule (wire `wLength 0x66`; Windows `BufferLength = 0x64`) | own length sweep + Ghidra of `hid.dll` and of UPSmart's poll | **yes** |
| 0.7 s request spacing is healthy (35 distinct replies in 40 reads, 0 errors) | own test | **yes** |
| command channel works; `0x04` executes, `0x07`/`0x0b` have no effect | own test 2026-12-28 | **yes** |
| self-test sets `utility fail` + `self-test`, clears AVR, runs ~10 s, cannot be cancelled | own test | **yes** |
| `S<mm>` stay-off on the delay grid (`0x18`…`0xE8`; `0x58 + (min<<4)` for minutes ≥ 1), len 0x66, `0x88` = 3 min cuts at T+3 min | UPSmart dispatcher + assembly, `gcups-rs` grid, then live test | **yes** |
| `shutdown active` bit confirms a pending output-off | live test | **yes** |
| delay grid `0x18`…`0xE8` (30 s … 9 min); wake-up `0x0a` | `gcups-rs` PROTOCOL.md (GreenCell GCUPS app) | grid partly — `0x88` = 3 min verified here; `0x0a` untested |
| `wLength 0x66` is required (independent confirmation) | `Kri-stof/energenie-ups-linux` (EnerGenie EG-UPS-032) | agrees with our measurement |
| Q1 2nd byte may be overwritten by the descriptor type (0x03/0x04) | `VTFLAB/nut-krauler-mec0003-fix` (NUT 2.8.3, krauler) | no — not seen on the KE-600; parser validates |
| wedged bridge recovery: `usbreset` → sysfs authorized cycle → xHCI rebind | `carl0sfelipe/nobreak-omarchy` autoheal | no — untested here |
| `S01R0001/2` → `0x10` (len 4) | NUT `ebkpro_command()` | no — restore form not implemented / not needed |
| `BL` locks some bridges | `mec0003-ups` README | no — banned anyway |
| UPSmart uses the same channel | binary inspection (imports, `SendFeatureReport` wrapper) | **yes** |

## 10. Open items (phase 3)

- ~~Confirm the exact `wLength` Windows sends and that values refresh~~ — **resolved 2026-12-28**:
  Windows `BufferLength = 0x64` (100) → wire `wLength 0x66`; everything else is stale (§3).
- Confirm usbfs control transfer works while `usbhid` is bound on the Pi (arm64) — deferred until the
  Linux transport is built (no Linux box has this device). **`mec0003-ups` reports it does on Debian
  13** ("string requests work alongside it"), so only our own arm64 check is outstanding.
- Capture one full raw descriptor (`bLength`, `bDescriptorType`, UTF-16LE) for the tests.
- Test whether index `0x0a` really is a **wake-up / restore power** command (`gcups-rs` claim), and
  whether `0x0c` returns a model string on some units — both untested here.
- ~~Check whether `T` sets the self-test bit~~ — **resolved 2026-12-28**: it does, and it also sets
  `utility fail`; `Q` (buzzer) and `CT` (cancel) do nothing on this unit (§4, §5).
- Whether the bridge decodes UPSmart's `T<n>` length as intended for n ≥ 10 — untested (the
  encoding is implemented; only the device's decode is unobserved). Settle it later with a decoy
  load: send n=10 and time the self-test bit. Until then the UI warns at ≥ 10 minutes.
- ~~Does stay-off really stay off?~~ **Yes** — the user pressed the UPS button to bring it back.
- **Confirm the mains-cycle behaviour** after the first nightly run: with the output off *and* mains
  removed, does the output come back by itself when mains returns? (Expected: yes.) No test needed —
  the routine itself verifies it.
