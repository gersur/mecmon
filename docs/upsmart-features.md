# UPSmart — complete feature inventory (reverse-engineered)

What the vendor app does. Compiled from the binary itself, the manual, and its on-disk state.

> **Provenance.** Derived by interoperability analysis of the vendor application (its strings,
> dialogs, on-disk state and manual). No vendor code, binary or asset is redistributed; the labels
> quoted are short functional UI strings. Not affiliated with or endorsed by Guangdong IDBK Software
> Technology Co., Ltd. — see `NOTICE`.

Sources used:

| Source | What it gave |
|---|---|
| `UPSmart.exe` strings (22 888 unique, 2 436 prose) | every dialog label, prompt, event name, SQL statement, INI key |
| Qt widget object names (`on_*_clicked`, `SS_*`, `*Dlg`) | the dialog / field structure |
| `help_en.chm` (11 topics) | behaviour text, screens, feature list |
| `C:\ProgramData\UPSmart\db\*.db`, `param.ini` | real SQLite schema and settings keys |
| PE imports / xrefs | transport class, Win32 calls (see `protocol.md` §8) |

Legend: **[M]** = manual, **[S]** = strings / SQL, **[D]** = on-disk DB schema.

## 0. Application shell

- Qt 4 / C++ desktop app, 32-bit, 2015, `requireAdministrator`. The manual's OS list is
  **Windows 95/98/Me/NT/2000/XP/Vista/7/8 + Server 2003/2008/2012 and Linux (32/64)**, "not limited
  to the above" **[M]** — the shipped build is Windows-only (it does run on Windows 10/11; this unit
  was monitored on Windows 11).
- Tray-resident (`QSystemTrayIcon`): menu **Minimize(&N) · About(&A) · Resume(&R) · Exit(&Q)**;
  left-click activates main window; "Automatic Startup, Running in the Tray" **[S,M]**.
- Main window has three areas — *function select area*, *UPS status display area*, *software status
  area* **[M]**. The function area offers **Settings · Schedule · Log File · Close File · Control ·
  About** (strings: `Settings`, `Schedule management`, `Log File`, `Close File`, `UPS Control`,
  `About(&A)`); the manual's own list is: parameter settings, timing/special tasks, data + events +
  SMS + debug records, last shutdown + saved files, real-time UPS control, version & registration
  **[S,M]**. Generic dialog buttons: OK / Cancel / Confirm / Save-As / Browse.
- UI language switch: `en`, `zh_CN`, `zh_TW`, `ja` (`:/language/*.qm`) — restart required **[S]**.
- **Registration / CDKey** dialog: `CDKey:` field, `Register` button, "The Product Registration
  Information", "CDKey is not registered!" **[S]**.
- HTML-ish rendering in some views (`<br/>`, `<table>`, coloured `No Communication` /
  `Connecting` / `Successful` / `Communication Failure` / `Open Failed`) **[S]**.
- Alarm Prompt Dialog (popup): `countdown_label`, "Shutdown countdown:", close button, repeat
  interval configurable **[S]**.

## 1. Monitor modes / transports **[S, M]**

`Monitor Mode:` combo offers exactly six choices:

| Item |
|---|
| Single-phase UPS (COM) |
| Three-Phase UPS (COM) |
| Single-phase UPS (USB) |
| Three-phase UPS (USB) |
| **Mega(USB)** ← this unit |
| None |

`Communication Port:` enumerates COM ports from
`HKEY_LOCAL_MACHINE\HARDWARE\DEVICEMAP\SERIALCOMM\`. The manual also documents RS232 or USB cable
and "UPS supports serial-communication protocol".

## 2. Main window — live status **[S, M]**

Single-phase fields (string labels, all present as widgets):

`Input Voltage` · `Input Abnormal Voltage` · `Output Voltage` · `Load Level` · `Input Frequency` ·
`Battery Voltage` · `Temperature` · `Battery Capacity` · `SurplusTime` · `Battery Discharge Time` ·
`Battery Remaining Time` · `Shutdown System Countdown` · `Battery Status` · `Battery Low` ·
`Beeper Alarm` / `Beeper Close` / `Beeper Turn On` · `Test in Progress` · `Shutdown Active` ·
`UPS Type` (Online / Backup) · `UPS Status` (UPS Normal / UPS Fault) · `UPS Operating Mode`
(Inverter Mode / Bypass Mode / Buck Active) · `Utility Status` (Utility Normal / Utility Fault) ·
`Rating Voltage` · `Rating Current` · `Frequency` · `Manufacturer` · `UPS Model` · `Version`.

Three-phase adds: `R/S/T Phase Input Voltage` … (R · S · T phases throughout) **[S]**.

Display forms (manual): **digital, graph, curve, stopwatch**; software status strip shows serial
port number, connection status, SMS module status, system uptime **[M]**.

Connection states rendered in colour: *No Communication*, *Connecting*, *Successful*,
*Communication Failure*, *Open Failed* **[S]**.

## 3. Settings dialog (tabbed) **[S, M]**

Tab strings: **Public Param · Shutdown · Email · Battery Management**; separate **SMS**
(`SMSSetDlg`) and **SNMP** (`SnmpDialog`) dialogs exist — the manual groups settings as "UPS
parameters, shutdown parameters, e-mail, SMS, and battery management" **[S,M]**.

### 3.1 Public Parameter (`SysSetDialog`) **[S]**

- Monitor Mode (see §1), Communication Port.
- **Automatically Start** — "Automatic Startup, Running in the Tray."
- **Pop-up Alarm Box, Interval Time:** *(Minimum: 10s)*
- **Data Record Time:** *(Minimum: 30s)* — sample interval for the Data Log.
- **Close UPS Warning Time:** — countdown warning before the UPS output is dropped.
- **Configurations**: Switching Interface Language (Traditional/Simplified Chinese, English — plus
  Japanese resources present; needs restart); **Import External Settings File** (needs restart);
  **Export Settings to File** (Save As); **Restore Default Settings** (needs restart).
- Settings export/import is a **ZIP** (`Configuration File(*.zip)`, `db.zip`); size shown with
  Kb / MB / GB formats; confirmation: "The current configuration will be lost if use this
  configuration file, confirm to continue?".

### 3.2 Shutdown (`OFFSetDlg`) **[S]**

- **Shutdown Operation System** (checkbox `SS_ShutDown`)
- **Shutdown UPS Output** (checkbox `SS_UPSDown`)
- **Time to Shut down OS before UPS Turns off:** Min(s) — delay between OS down and UPS output off
- **When Mains Failure, Shut down OS in:** minutes, range **(0–2880)**
- **When Battery Low Voltage, Shut down OS in:** minutes, range **(0–600)**
- **Additional Parameters**: `Execute External Program` (path + `Max Running Time:`), `Select Path
  to Save All Open Documents` (file-save directory, browse)
- Validation message: "The value of battery low voltage countdown not more than %1" **[S]**

### 3.3 Email (`EmailDialog`) **[S]**

- **Email-enabled** toggle.
- **Sender Set** tab: Sender Display Name, Sender Email Address, SMTP Server Address,
  SMTP Server Port, "Server Requires Password Authentication", login username + password
  ("The account and password of mail can not be empty!").
- SMTP credentials have their own dialog (`authDialog`): *Login Information*, `Account Name:`,
  `Password:`, **"Use a Secure Password Authentication"** (`secureCheckBox`) **[S]**.
- Recipients list (Add / Modify / Delete → `emailuser` table), up to 5 in the config keys
  (`/emailRecerverN/Used`, `emailadr` N=1..5).
- **Events Setting** — choose which events raise an e-mail.
- **Sending Daily Data Report Time (HH:MM:SS)**; **Sending Monthly Event Report Date** (`ReportDay`).
- "Test" send → 'This is test Email'; result "Email send success" / "Email send failed, network
  error or configure error!". MIME body is multipart with boundary `===ytttestformail`,
  `X-Accept-Language` variants, subject encoded `=?utf-8?B?...`.

### 3.4 SMS (`SMSSetDlg`) **[S, M]**

- **SMS-enabled**, **Communication Port**, **Modem Type** (combo), phone list
  (Add/Modify/Delete → `smsuser`), **Events Setting**, Test phone number + Send.
- Serial modem control: `GetCommModemStatus`, "Modem connection failed / successful",
  "COM open failed, modem is disconnected".
- Constraint: "The SMS communication port and the UPS communication port can't be same!"
- **Manual says SMS needs an external messaging module** — otherwise unusable.
- "This is test SMS!" test message; **SMS Log** view stores sent messages.

### 3.5 Battery Management (`BatterySetDlg`) **[S, M]**

- **Enable Battery Management**; note: "used to calculate the battery remaining capacity and
  remaining time".
- **Group of Battery** (1–99), **Number of Battery**; **UPS Power(KVA)** (0.1–1000);
  **Battery Rated Capacity(Ah)** (1–250); **Date of Battery Installation** (YYYY/MM/DD);
  **Cell Battery Full Charge Voltage(V)** (0.01–99.99); **Cell Battery End of Discharge Voltage(V)**;
  **Constant Current Discharge Table** (Default / User-Defined).
- Panel fields: `CellCount`, `CellGroup`, `CellSingle`, `FullVoltage`, `EodVoltage`, `HighVoltage`,
  `TerminateVoltage`, `ReplaceBatTime`, `CellCapacity`, `UPSPower`, `CellQuality`, `BadCapacity`,
  `HighCur1..12` **[S]**.
- The discharge table is its own form (`BatteryTableForm`): `Cell Hight Voltage(V)` *(vendor typo)*
  (0.01–99.99), `Cell Low Terminate Voltage(V)`, rows at `15min · 30min · 60min · 90min · 2hrs ·
  3hrs · 4hrs · 5hrs · 6hrs · 8hrs · 10hrs · 20hrs` with `Battery Hight Current` /
  `Battery Low Terminate Current`; "If there is no corresponding parameter, use the value 0" **[S]**.
- Strings also carry `Single Battery Full Charge Voltage(V)` and
  `Single Battery End of Discharge Voltage(V)` **[S]**.
- Manual: "only an auxiliary function, results are not entirely accurate".

### 3.6 SNMP (`SnmpDialog`) **[S]**

- `snmpStartupFlag`, "Startup SNMP Agent"; trap receiver table `snmp(row int, snmpTrapIp,
  SnmpTrapCommunity)`.
- Full **SNMP++ v3** with the UPS-MIB: `upsBatteryStatus`, `upsSecondsOnBattery`,
  `upsBatteryVoltage`, `upsBatteryCurrent`, `upsBatteryTemperature`, `upsShutdownType`,
  `upsShutdownAfterDelay`, `upsAlarmId` / `upsAlarmTime` / `upsAlarmDescr`, `upsTrapOnBattery`,
  and the SNMPv3 engine-boot file (`# <encoded snmpEngineId> <bootCounter>`).
- `WinPcap` (`wpcap.dll`, `Packet.dll`) is bundled — device discovery.
- **SNMP objects are out of scope for the rewrite** (this UPS has no SNMP interface).

## 4. Control dialog (`UPS Control`) **[S, M]**

Buttons / prompts:

| Control | Prompt |
|---|---|
| Battery Test 10 Seconds | "Battery test 10 seconds ?" |
| Battery Low Voltage Test | "Battery low voltage test ?" |
| Switch Buzzer | "Switch buzzer?" |
| Cancel Test | "Cancel test ?" |
| Cancel Shutdown | "Cancel shutdown ?" |
| Battery Test (1-99) Minute(s) | — |
| Shutdown OS and UPS | "Shutdown OS and UPS ?" |

- Tip shown: "you had checked shutdown parameters in 'Settings' before execute the command";
  "some machines don't support for those command".
- Result strings: `Battery test command`, `Cancel test command`, `Cancel shutdown command`,
  `UPS shutdown command`, `UPS standby command`, `Schedule start/shutdown/test command`,
  `UPS connected` / `UPS unconnected`.
- These map 1:1 to the string-descriptor commands in `protocol.md` §4.

## 5. Schedule (`NextSheduleDialog`) **[S, M]**

- **Time schedule** tab — daily timed switch: `timeShedTableWidget` with `clearButton`,
  `HH:mm` entries.
- **Special schedule** tab — `SpecialShedlistWidget` + add/delete; fields `nStartupEdit`,
  `nShutdownEdit`, `nSelftestEdit`; frequency **once / daily / weekly / monthly** (`weekday int`);
  task type `SchelTast` (startup / shutdown / test / shut down the system), `testTime`.
- Header: **Next Time Shutdown:** · **Next Time Startup:** · **Next Time Selftest:**.
- `Schedule countdown start` / `Schedule countdown cancel` messages.
- Requires shutdown parameters configured first: "setup shutdown parameters in Settings before
  schedule manager".
- Persisted as SQLite `schedule(nowtime, nextStartupTime, nextShutdownTime, nextSelftestTime,
  Frequency int, SchelTast int, testTime, weekday int)` **[D]**.

## 6. Log File (`DASDialog`) **[S, M]**

Tabs: **Event Log · Data Log · SMS Log · Debug Log**.

- **Event Log** — by month (`yyyyMM`), table, delete by period: one / three / six months / one
  year / all (with confirmations).
- **Data Log** — samples at *Data Record Time* (min 30 s): voltage, current, frequency, load %, …
- **SMS Log** — sent messages (`sms` table, event id/flag).
- **Debug Log** — raw UART / USB traffic captured in memory tables
  `uart(id INTEGER, type, string)` / `usb(id INTEGER, type, string)`, with `Send` / `Receive` tags.
- Disk: `Available space:` / `Total space:`, warning "Available space is less than 50M!" (manual
  says warns at < 10 % and never auto-clears without asking).
- Export: `%1/SphUPSAlarm%2.csv` and `.db` alarm log files.

## 7. Close File dialog **[S, M]**

- **The Last Shutdown Time:** · **The Last Number(s) of Closed File:** · **The Last Number(s) of
  Saved File:** — from `close_file.db` tables `closedfile(name)`, `savedfile(name)`, `time(time)`.
- What it does on shutdown: enumerates open applications (`closedfile`), tries to save their
  documents to the configured folder (`Select Path to Save All Open Documents` → `savedfile`), then
  exits them. Manual admits only *some* apps supported (Office, txt, …).
- **We do not implement this** — we let the OS shut down; the data loss blame sits elsewhere.

## 8. Events (used for e-mail/SMS and the event log) **[S]**

Pairs *happen* / *disappeared*:

| Event | Variants |
|---|---|
| Low Battery Shutdown | low battery shutdown happen / disappeared |
| Over Temperature Shutdown | … happen / disappeared |
| Over Load Shutdown | … happen / disappeared |
| Short Circuit Shutdown | … happen / disappeared |
| Bypass Breaker on Shutdown | … happen / disappeared |
| Fail Shutdown | fail shutdown happen / disappeared |
| High DC Shutdown | — |
| Battery voltage low / normal | "Battery voltage low", "Battery voltage normal" |
| Utility Fault / Utility Normal, UPS Fault / UPS Normal | — |
| Battery boost charge / float charge / charging status | — |
| Test in Progress · Shutdown Active · Battery Low · Beeper state | state text |

## 9. Reports **[S, M]**

- **Daily data report** — sent by e-mail at *Sending Daily Data Report Time (HH:MM:SS)*.
- **Monthly event report** — sent at *Sending Monthly Event Report Date* (`ReportDay`).
- `UPS Report`, `Report_E`, `Report_S`, `Report_T` templates.

## 10. On-disk state — schemas **[D]**

`C:\ProgramData\UPSmart\db\`:

```sql
-- schedule.db
CREATE TABLE schedule(nowtime varchar, nextStartupTime varcar, nextShutdownTime varchar,
  nextSelftestTime varchar, Frequency int, SchelTast int, testTime varchr, weekday int);
-- sms.db
CREATE TABLE smsuser(user varchar);
-- smtp.db
CREATE TABLE emailuser(user varchar);
-- close_file.db
CREATE TABLE closedfile(name varchar);
CREATE TABLE savedfile(name varchar);
CREATE TABLE time(time varchar);
-- snmp.db (from strings)
CREATE TABLE snmp(row int, snmpTrapIp varchar(20), SnmpTrapCommunity varcar(20));
-- param.ini
[General]
Restart_para=false
```

Settings keys seen in strings (INI-style, `QSettings`): `PInterval`, `PopupAlarmFlag`, `RInterval`,
`SaveFlag`, `ShutDownFlag`, `AlarmTime`, `AutoStart`, `trayAuto`, `SavedfileDir`, `Language`,
`LangFlag`, `EventFlag`, `Emailflag`, `Emailauthflag`, `Emailsecureflag`, `SenderUsername`,
`SenderAdr`, `SenderName`, `ServerHostaddr`, `ServerHostPort`, `SenderPassword`, `DataTime`,
`ReportDay`, `email`; `/ClosesysConfig/{MainsError_CloseSys, MainsError_CloseTime_min,
MainsError_CloseUPS}`; `/emailRecerverN/{Used,emailadr}` (N=1..5); `/emailsender/{emailadr,host,
hostport,password}`; `emailconfig.ini`.

**Not found / not determined:** default values for those keys; exact meaning of `Close UPS Warning
Time` (countdown warning interval); the full event-id enum; whether `Report_E/S/T` are distinct
formats or event types.

### 10.1 Data + event logs (written to `VirtualStore`) **[D]**

UPSmart is 32-bit, so its logs land in
`C:\Users\<user>\AppData\Local\VirtualStore\Program Files (x86)\IDBK\UPSmart\`:

- `analogLogdb\SphUPSAnalogYYYYMMDD.db` — **one file per day**, `CREATE TABLE data(Time varchar,
  InputVolt varchar, InputUnnormalVolt varchar, OutputVolt varchar, Load varchar, InputFreq varchar,
  BatteryVolt varchar, Temperature varchar, BatteryCapacity varchar, BatteryRemainingtime varchar)`.
  One row every **30 s** (= *Data Record Time* minimum, i.e. the default). 49 268 samples were
  present for 2026-10-25 → 2026-12-28 across 56 daily files, 89 gaps > 10 min (PC/app off), and
  **no automatic pruning**. `BatteryCapacity` / `BatteryRemainingtime` are `0.0` in every row —
  battery management is off by default.
- `alarmLogdb\SphUPSAlarmYYYYMM.db` — **one file per month**, `CREATE TABLE data(Time varchar,
  AlarmString INTEGER)`. 163 events over the same period, ids `{73, 11, 10, 15, 74, 14, 4, 5, 64}`.
  Correlated against the analog samples:
  - **11** = AVR buck engaged (every nearby sample has output < input − 15 V); **10** = buck
    released (episodes 12 min … 6.9 h);
  - **14 / 15** coincide with `InputVolt < 100` (mains loss);
  - **73** = app start / UPS connected — it fires at every UPSmart launch;
  - 74, 4, 5, 64 are rare and unidentified.
- Two **all-zero** analog rows exist in normal operation (2026-12-02, 2026-12-18), so the all-zero
  Q1 case is not only a power-up artefact — the sampler must discard it whenever it appears.

## 11. Tech notes **[S / PE]**

Qt 4 (Core, Gui, Network, Sql, Svg, Xml), `QSQLITE`, `QSystemTrayIcon`, several threads
(`mainTimer`, `threadTimer`, `sms_thread`, `forTimer`), accessibility plugin folder, SSL (`ssleay32`,
`QtNetwork`), WinPcap, SNMP++ v3, `ExitWindowsEx` + `SeShutdownPrivilege` for OS shutdown,
`GetCommModemStatus` for the SMS modem, `HidD_*` resolved at run time for the USB path.

## 12. Mapping to mecmon

| UPSmart | mecmon |
|---|---|
| Monitor modes: 4 serial + 2 USB + Mega(USB) | **MEC0003 string-descriptor only** (docs/protocol.md). Serial/three-phase/SNMP out of scope |
| Status fields incl. three-phase R/S/T, rating, manufacturer | single-phase Q1 fields + 8 flags; identity (`I`=`0x0c`, `F`=`0x0d`) |
| digital / graph / curve / stopwatch | Avalonia window + history chart; data also via API |
| Shutdown: OS + UPS output, mains 0–2880 min, battery-low 0–600 min, delay before UPS off | `shutdown.onBatteryGraceSeconds`, `onBatteryLowSeconds`, `upsOutput=off\|stayOff`, `upsOutputDelayMinutes=3` |
| Extra: Execute external program, save-documents path | **not implemented** (no document saving); an optional "on-shutdown hook" could replace the external program |
| Pop-up alarm box interval (min 10 s) | desktop notification (no repeating popup loop) |
| Data Record Time (min 30 s) | `sampleIntervalSeconds` default 2 s (arbitrary, see retention) |
| Public param: language, import/export (zip), restore defaults, autostart | JSON config + hot reload; Windows autostart; Avalonia i18n optional |
| Control commands (7) | `/api/v1/commands` with **UPSmart's own labels**: `battery_test_10s`, `battery_low_voltage_test`, `switch_buzzer`, `cancel_test`, `cancel_shutdown`, `battery_test_minutes`, `shutdown_os_and_ups`. Verified on a Kenika KE-600: *Battery Test 10 Seconds* and *Shutdown OS and UPS* work; *Switch Buzzer* / *Cancel Test* / *Cancel Shutdown* had no effect. All stay **enabled** with the vendor's tip ("Some UPS models do not support these commands") — never "not supported by this unit". *Battery Test N Minute(s)* warns from 10 min up and warns that a test may not be cancellable. |
| Time + special schedule | **not implemented** — no scheduled shutdown/startup; the same actions are manual commands |
| Event log, data log, SMS log, debug log; delete by period | SQLite `events` + `samples` (50 MiB cap, forecast); structured log file |
| Close File / saved documents | OS shutdown only; shown as "last shutdown" in status |
| Email (SMTP) alarms + daily/monthly reports | SMTP notifications on event; optional scheduled summary |
| SMS via modem | **not supported** (e-mail + webhook instead) |
| Battery management estimate | dropped — no guessed numbers |
| SNMP agent/traps, WinPcap discovery | out of scope |
| CDKey registration, tray menu, multi-language | no registration; tray via Avalonia `TrayIcon`; UI language later |
| single Windows machine | **multi-host agent** (docs/agent.md), HTTP API, unix socket, `mecmonctl`, cross-platform |

## 13. Quick summary — what UPSmart offers, in one list

1. Live monitoring: voltages, frequency, load, battery, temperature, status flags, operating mode.
2. Two display styles + graphs + stopwatch.
3. Shutdown policy: on mains fail (0–2880 min) / on battery low (0–600 min); shut OS; still shut
   the UPS output after a delay; external program; start-page save path.
4. Remote control: 10 s test, long/low-voltage test, timed test (1–99 min), buzzer, cancel test,
   cancel shutdown, shut down OS+UPS.
5. Scheduling: daily times + one-off/recurring special tasks (startup, shutdown, selftest).
6. Logging: event, data, SMS, debug; clear by period; disk-space warnings; CSV export.
7. Notifications: e-mail (SMTP, up to 5 recipients, per-event selection, daily/monthly reports),
   SMS via external modem, local alarm popup.
8. Close File: remembers and tries to save open documents/apps at shutdown.
9. Battery management: estimates remaining capacity/time from KVA/Ah/voltage parameters.
10. SNMP: agent with UPS-MIB, traps, SNMPv3.
11. Tray app, autostart, languages (EN/zh_CN/zh_TW/ja), settings import/export (zip), CDKey.
