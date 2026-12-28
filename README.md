# mecmon

Monitoring, control and safe shutdown for UPSes with the **MEC0003** USB bridge
(`VID 0001` / `PID 0000`, product string `MEC0003`, "Mega(USB)").

> This README is a placeholder; the overview, install and usage sections will be added
> as the code lands. Protocol notes live in [`docs/protocol.md`](docs/protocol.md).

## Compatibility

mecmon speaks the **MEC0003** ("Mega(USB)") protocol — the Megatec **Q1** command set tunnelled
through USB **string descriptors**. **MEC0003** is the USB bridge chip inside the UPS (product
string `MEC0003`, `VID 0001` / `PID 0000`); it is *not* the UPS model — the model name is not
readable over the protocol.

A UPS is in scope if UPSmart's *Monitor Mode* offers **Mega(USB)**, and its USB device is
`0001:0000` with product string `MEC0003` and answers Q1. It does **not** cover UPSmart's other
transports (RS232 COM, three-phase, other USB-HID dialects, SNMP).

### Confirmed on hardware

| Brand / model | UPS type | Evidence |
|---|---|---|
| **Kenika KE-600** | 600 VA · line-interactive · AVR | **verified** on this unit (firmware `V3.8`) |
| **Energenie 1200VA AVR** (`EG-UPS` / Smart 2000R family) | 1200 VA · line-interactive · AVR | `mec0003-ups` (Debian 13, firmware V3.8) |
| **EB Elettronica EBK PRO 1–3K** | 1–3 kVA | NUT `ebkpro` subdriver (vendor-contributed) |
| **GreenCell PowerProof / PureWave / RACK TOWER** (UPS01–UPS15) | 600–3000 VA · line-interactive and online models | `gcups-rs`, `greencell-ups-monitor` |
| **CLASSIC PRO UPS1200LX** | 1200 VA | `VTFLAB/nut-krauler-mec0003-fix` |
| **EnerGenie EG-UPS-032** | — | `Kri-stof/energenie-ups-linux` |
| **GEAR GU-1000PS** | 1000 VA | `fiksamir/gear-gu1000ps-monitor` |

### Reported working (community driver lists)

PowerCool, DEXP, Hunnox, Crown, CPC, SMS, NHS, Eurocase — `nobreak-omarchy` (`nutdrv_qx` with the
`hunnox` subdriver, tested live 2026-10-28).

### Same USB ID, different dialect — test before trusting

`0001:0000` is a generic chip used by several protocols. Also seen on that ID: SNR, Fideltronik
LUPUS 500 USB (`fabula`), Krauler UP-M500VA, Fuji / "ATCL FOR UPS" (ATCL). Identify by the
`MEC0003` product string and a Q1-shaped reply, never by VID:PID alone.

Full map, sources and the 2-minute check: [`docs/compatibility.md`](docs/compatibility.md).

## References and credits

mecmon is an independent implementation. It was built by observing the MEC0003
bridge and by studying how the vendor's UPSmart application talks to it
(interoperability analysis). **No code from UPSmart or from the projects below is
included in this repository** — they were used as references only.

- **Network UPS Tools (NUT)** — GPL-2.0-or-later — `nutdrv_qx` (`ebkpro` / `hunnox` /
  `krauler` subdrivers): the command index table and compatibility facts.
  <https://networkupstools.org>
- **jeroentrappers/mec0003-ups** — Python, MIT — the `wLength 0x66` refresh rule,
  `usbhid` coexistence, one-talker rule, and the NUT pacing/length shim.
  <https://github.com/jeroentrappers/mec0003-ups>
- **zommiommy/gcups-rs** — Rust, Apache-2.0 — the shutdown delay grid, the
  restore-nibble layout, and the wake-up index claim.
  <https://github.com/zommiommy/gcups-rs>
- **carl0sfelipe/nobreak-omarchy** — Python, MIT — the software USB reset ("autoheal")
  recovery idea for a wedged bridge.
  <https://github.com/carl0sfelipe/nobreak-omarchy>
- **VTFLAB/nut-krauler-mec0003-fix** — the Q1 second-byte corruption note.
  <https://github.com/VTFLAB/nut-krauler-mec0003-fix>
- **Kri-stof/energenie-ups-linux** — C, MIT — independent confirmation of
  `wLength 0x66`. <https://github.com/Kri-stof/energenie-ups-linux>
- **AlessioSavelli/greencell-ups-monitor** — Python, MIT — the GreenCell compatibility
  note. <https://github.com/AlessioSavelli/greencell-ups-monitor>
- **UPSmart** (Guangdong IDBK Software Technology Co., Ltd) — the vendor application
  this project interoperates with and replaces. Not affiliated; no vendor code or
  assets are included. See [`NOTICE`](NOTICE).

## Similar and related projects

Other open-source work on the same bridge or the same UPS families — listed for
reference only; none of these contributed to mecmon. The projects that did contribute
are credited above.

- **mcanyucel/upsight** — GPL-3.0 — early-stage desktop monitor for `0001:0000` /
  MEC0003 units (protocol parsers only). <https://github.com/mcanyucel/upsight>
- **MuhammadAliKhan1/crown-ups-monitor** — MIT — Windows tray app for Crown Micro and
  other Megatec-protocol UPSes, automatic safe shutdown.
  <https://github.com/MuhammadAliKhan1/crown-ups-monitor>
- **jamess66/zircon-ups-monitor** — MIT — Windows 11 tray monitor for Zircon PI 1200VA.
  <https://github.com/jamess66/zircon-ups-monitor>
- **dedvmedved-dot/proxmox-ups-monitor** — no licence file — Proxmox/K8s power-loss
  shutdown monitor. <https://github.com/dedvmedved-dot/proxmox-ups-monitor>
- **fajfer/gcups** — the GreenCell Electron app that `gcups-rs` was
  reverse-engineered from. <https://github.com/fajfer/gcups>

The full compatibility picture (brands, chip variants, transports) is in
[`docs/compatibility.md`](docs/compatibility.md).

Licensed under Apache-2.0 — see [`LICENSE`](LICENSE). Copyright the mecmon
contributors.
