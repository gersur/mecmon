# Compatibility — which UPSes this works with

Short version: **this project speaks the `MEC0003` / UPSmart "Mega(USB)" string-descriptor
protocol** (see `protocol.md`). It covers the UPS this was built for (**Kenika KE-600**, tested
here) and the small family of UPSes built on the same MEC0003 USB bridge. It does **not** cover
UPSmart's other transports (RS232, three-phase, SNMP, other USB HID dialects).

## 1. The six UPSmart monitor modes — the compatibility map

UPSmart's *Public Param → Monitor Mode* combo is the vendor's own compatibility statement. The
strings in `UPSmart.exe` list it exactly:

| Monitor Mode | Transport | This project |
|---|---|---|
| Single-phase UPS (COM) | RS232, Megatec/Q1 | not implemented (same Q1 commands over a COM port — could be added later) |
| Three-Phase UPS (COM) | RS232, 3-phase (R/S/T) | no |
| Single-phase UPS (USB) | USB HID, report-based (not MEC0003) | no — unknown protocol |
| Three-phase UPS (USB) | USB HID | no |
| **Mega(USB)** | **USB string descriptors, MEC0003 bridge** | **✔ this is what we implement** |
| None | — | — |

So: **a UPS is in scope if UPSmart offers "Mega(USB)" for it** — and, in practice, if USB VID:PID
is `0001:0000` and string-descriptor index 1 returns `MEC0003`.

## 2. What is verified on real hardware

| Device | Evidence | Confidence |
|---|---|---|
| **Kenika KE-600** — one unit, firmware `V3.8`, bridge `MEC0003`, VID:PID `0001:0000` | full protocol exercise, 2026-12-27/28 (details below) | **verified** |

Verified on that unit:

- string indices → `MEC0003` (index 1), Q1 (index 3), `I` → `V3.8` (index `0x0c`), `F` → `12.00` (index `0x0d`);
- the **read-length rule** — only wire `wLength = 0x66` refreshes the bridge (Windows: `BufferLength = 100`);
  every other length replays a stale cache (`protocol.md` §3);
- the status byte, including AVR buck, the **self-test guard** (`utility fail` *and* `self-test` set
  together) and `shutdown active` as the acknowledgement for an output-off command;
- the **command channel**: *Battery Test 10 Seconds* (`0x04`) runs; *Switch Buzzer* (`0x07`) and
  *Cancel Test* / *Cancel Shutdown* (`0x0b`) have **no effect** on this unit;
- **output-off** `S03` (`0x88`, length `0x66`): cut exactly at T+3 min, clean OS shutdown, bridge
  healthy afterwards (`docs/shutdown-test.md`).

The model name is **not readable from the protocol** — the bridge reports only the firmware
(`0x0c`), so "KE-600" comes from the owner, not the device; AWP/Kenika model numbers and ratings
are not exposed by Q1 / `I` / `F`.

Everything else in this document is **not** hardware-verified here.

## 3. Same protocol, confirmed by other sources

| Brand / model | Evidence | Confidence |
|---|---|---|
| **Energenie** 1200VA AVR (`EG-UPS` / Smart 2000R family) | `mec0003-ups` project: tested, firmware V3.8, NUT 2.8.1, Debian 13 | high |
| **EB Elettronica** EBKPRO 1–3K | NUT `nutdrv_qx.c` comment: "EB Elettronica EBKPRO 1-3K / MEC0003 MegaUSB transport" | high |
| **GreenCell** PowerProof / PureWave (UPS01–UPS15) | `gcups-rs` (Rust) and `greencell-ups-monitor` (Python, Windows): same MEC0003 chip, Q1 verified; some models use **other** transports (Cypress HID `0665:5161`, Prolific serial `067b:2303`) — not ours | high |

**NUT in practice:** the community project drives this bridge with the stock `nutdrv_qx` and the
`krauler` subdriver, plus a small `LD_PRELOAD` shim (`mec0003-pace.c`) that enforces the 500 ms gap
and caps string requests at `wLength = 0x66`. NUT's own HCL uses `ebkpro` (EB Elettronica) and
`hunnox` (CPC / Powercool) entries for the same chip — pick the entry matching the brand, and expect
to need the pacing + length workarounds either way.

### Other open-source projects for this bridge (checked 2026-12)

| Project | Lang / licence | What it is |
|---|---|---|
| `jeroentrappers/mec0003-ups` | Python, MIT | reader + NUT pace/length `LD_PRELOAD` shim + KDE Plasma widget (Energenie 1200VA) |
| `Kri-stof/energenie-ups-linux` | C, MIT | reverse-engineered notes + reader for `0001:0000` (EnerGenie EG-UPS-032); independently uses `wLength 0x66` |
| `zommiommy/gcups-rs` | Rust, Apache-2.0 | library + CLI for GreenCell (MEC0003 + Cypress + Prolific); documents the delay grid |
| `AlessioSavelli/greencell-ups-monitor` | Python, MIT | Windows monitor for GreenCell 2000VA; read-only by design, battery estimator |
| `mcanyucel/upsight` | GPL-3.0 | early-stage desktop monitor for `0001:0000` / MEC0003 units |
| `carl0sfelipe/nobreak-omarchy` | Python, MIT | NUT kit for Arch/Hyprland: power-guardian notifications, **USB autoheal**, MQTT/Home Assistant |
| `VTFLAB/nut-krauler-mec0003-fix` | patch (no licence file) | NUT `krauler` fix: Q1 2nd byte overwritten by the descriptor type (CLASSIC PRO UPS1200LX) |
| `MuhammadAliKhan1/crown-ups-monitor` | MIT | Windows tray app for Crown Micro / Megatec units, automatic safe shutdown |
| `fiksamir/gear-gu1000ps-monitor` | Rust, MIT | Windows service + tray + CLI for GEAR GU-1000PS (`MEC0003`) — closest in shape to this project |
| `jamess66/zircon-ups-monitor` | MIT | Windows 11 tray monitor for Zircon PI 1200VA (HID; protocol unconfirmed) |
| `dedvmedved-dot/proxmox-ups-monitor` | no licence file | Proxmox/K8s power-loss shutdown monitor (mentions MEC0003) |
| `fajfer/gcups` | — | the GreenCell Electron app that `gcups-rs` reverse-engineered |

## 4. Same USB bridge (0001:0000), but *different* dialects — test before assuming

NUT's FAQ says `0001:0000` ("Fry's Electronics" / `MEC0003`) is a **generic USB chip used by many
devices and several protocols** — Megatec Q* variants, ATCL, USB-HID. Community reports and NUT's
table name these on the same VID:PID, usually with a different subdriver:

| Brand / model | NUT subdriver seen | Note |
|---|---|---|
| PowerCool (VA1500, 650VA …) | hunnox | ships UPSmart (v1.5/v1.9 reported) |
| DEXP / SNR / HUNNOX / Crown (EA200-based) | hunnox / snr | |
| Hunnox HNX-850 | hunnox | |
| SNR UPS-LID-XXXX | snr | |
| Fideltronik LUPUS 500 USB | fabula | |
| Krauler UP-M500VA | krauler | |
| Fuji / "ATCL FOR UPS" | fuji | ATCL protocol — different |

These are **not guaranteed** to answer the MEC0003 string-descriptor commands the same way. Some
will (they are Q1-ish); some won't. Treat as "try it" — run the probe in §6 before trusting it.

## 5. Brands that ship UPSmart (vendor-side)

The software is **IDBK**'s — "Guang IDBK Software Technology Inc" (from the UPSmart manual PDF
hosted by SNR). It is OEM'd under several UPS brands:

| Brand | Where | What we saw |
|---|---|---|
| **AWP** — American Wise Power (upsawp.com Indonesia; wisepowerusa.com) | vendor site | "Monitoring Software UPSmart" as a product (pid `A-MSUPSM`); line-interactive Aide 400–2000VA, Aide Plus 650–850VA, Arc Pure 500–3000VA; online Alpha Pro 1–3kVA, Alpha 6–10kVA, Axiom, Aegis…; SNMP/AS400 cards |
| **Micronet** (micronet.co.id, Micronet Jaya) | distributor site | Aide 400–2000VA, AidePlus, Alpha Pro 1–3kVA; credits "AWP Software" for unattended shutdown |
| **Kenika** (kenika.com) | vendor | "Software Kenika UPS KE-600 VA" download; line: KE/KS/KZ offline & line-interactive, KC-2000, HS-2000/3000 (2200HS/2300HS), HE-6000/10000, MS 10–60kVA 3-phase; "Smart RS232/USB" on the online models |
| **SNR** (snr.systems) | manual host | `UPSmart_EN.pdf` — Copyright Guang IDBK Software Technology Inc |
| EAST (eastups.com) | vendor site | lists "Mornitoring Software UPSmart"; third-party pages call it an **EA G3 protocol** tool — likely a different/rebranded build; **not verified** as the same protocol |
| "ding jian" single-phase | UPSmart manual text | "…most of the single-phase and three-phase UPS and ding jian's single phase UPS" |

**Be careful with the name**: there are at least two unrelated "UPSmart" products (the IDBK one and
EAST's). Only the IDBK/MEC0003 one matters here.

## 6. How to check a new UPS (2 minutes)

1. In UPSmart: Settings → Public Param → **Monitor Mode**. Is **Mega(USB)** listed? (The other
   USB entries mean another protocol.)
2. Device Manager / `lsusb`: **VID `0001`, PID `0000`**, HID interface, usage page `0x86`.
3. Read string descriptor index `0x03` **with `wLength = 0x66`** (Windows: `BufferLength = 100`) —
   any other length returns a **stale cached reply** and will fool you. The reply must start with
   `(` and contain 8 space-separated fields ending in 8 bits (e.g. `(237.0 000.0 237.0 037 50.0
   13.4 29.0 00001000`), and index `0x0c` should look like `# … V3.8 …`.
4. Do **not** judge by VID:PID alone — §4 shows several protocols share it.

`mecmonctl device probe` (to be added in phase 3) does 1–3 and prints the verdict.

## 7. Out of scope (for now)

- RS232 single-phase — the same Q1 command set over a COM port; small future addition.
- Three-phase, three-phase USB, other USB-HID dialects, SNMP/SNMP-card units, EAST's EA G3.
- UPSmart's own SMS modem path.

## 8. Sources

- UPSmart strings/PE analysis and `docs/protocol.md` (this repo)
- `jeroentrappers/mec0003-ups` README (Energenie 1200VA AVR, measured on Debian 13)
- NUT `nutdrv_qx.c` (`ebkpro` subdriver; USB VID:PID table), NUT FAQ and issues #537, #1539, #1836, #1947
- upsawp.com (AWP) product page `pid=A-MSUPSM`; wisepowerusa.com `id=409`
- micronet.co.id `protec.php?cat=ups`
- kenika.com product pages + "Software Kenika UPS KE-600 VA" download page
- snr.systems UPSmart manual PDF (`UPSmart_EN.pdf`)
- eastups.com "Mornitoring Software UPSmart" page
