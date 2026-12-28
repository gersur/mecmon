# UPS output-off test — 2026-12-28

Run on the Kenika MEC0003 with the PC **on the UPS** (deliberately), to verify the
`S<delay>` output-off command end to end.

## What was sent

| item | value |
|---|---|
| index | `0x88` = `((3 << 4) + 0x58) & 0xFF` → `S03` (3 minutes, **stay off**) |
| buffer length | 100 bytes on Windows (wire `wLength 0x66`) |
| expected reply | `UPS No Ack` (completion-only) |
| OS shutdown | `shutdown /s /t 30`, issued ~4 s after the UPS command |

Formula source: the vendor application's own `S<dd>` command builder (its USB dispatcher, stay-off
case). The index is `((delay_minutes << 4) + 0x58) & 0xFF` and the request length is `0x66` on the
wire (100 bytes on Windows). `delay_minutes` is the "Time to Shut down OS before UPS Turns off:
Min(s)" setting; the serial transport writes it as `S` + two ASCII digits + `\r`.

## Expected behaviour

- T+0 s — command sent, bridge answers `UPS No Ack`.
- T+30 s — OS shutdown starts (median 12 s, worst ever measured 126 s).
- T+3 min — UPS cuts its output. **It cannot be cancelled** (`CT`/`0x0b` does nothing on this unit).
- Output stays off until the **UPS power button** is pressed (or mains returns after a cycle); then
  the PC gets power again.

## To check after the PC comes back

1. Windows event log: was the shutdown clean? (Event 6006 = clean stop, 6008 / Kernel-Power 41 =
   unexpected.) Compare the shutdown start time against the UPS cut.
2. UPSmart's own analog log (`SphUPSAnalogYYYYMMDD.db`) — the last rows before the gap show what
   the UPS reported while the output was off.
3. Whether the UPS output really went off (the PC being off at T+3 min is the evidence), and
   whether it came back on the button press.

## Result — 2026-12-28, worked

| check | outcome |
|---|---|
| command | `0x88` @ 100 bytes sent ≈21:37:11 (`shutdown.exe` ran at 21:37:17), bridge replied `UPS No Ack` |
| acknowledgement | `shutdown active` bit 0 → 1 within 1.4 s (`00101000` → `00101010`) |
| OS shutdown | `shutdown.exe` initiated 21:37:17; EventLog stopped 21:37:53; kernel shutdown 21:37:59 — **clean** |
| UPS output cut | 21:40 — exactly T+3 min; margin after the OS was down: **2 min 18 s** |
| unclean markers | none (no Event 6008, no Kernel-Power 41) |
| bridge afterwards | healthy — UPSmart restarted 21:41:23 and logs normally |
| recovery | the user **pressed the UPS button**; the PC booted at 21:40:34 — so stay-off really holds |

Conclusion: `S<mm>` stay-off works, the delay is honoured to the minute, the command cannot be
cancelled, and the output really stays off until the button is pressed. The `restore` form
(`S<mm>R<rrrr>`) is **not implemented** — after a mains cycle the unit is expected to bring its
output back by itself, which the nightly routine will confirm.
