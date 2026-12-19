# Logitech GROUP camera — behaviour research

One-time research document. Sources are (a) direct measurements against the
user's camera (firmware as installed, USB VID 046d, PID 086e in the Windows
device path; Logitech lists GROUP as 046d:0858 — see §2 note) via the app's
`--probe` / `--probe-test` diagnostics in Dec 2026, (b) direct user
observations during those runs, and (c) published sources cited inline.
Statements are labelled **measured**, **documented**, or **unknown**.
Speculation is labelled as such and kept out of the conclusions.

Scope note: no information was found, via any interface, about the camera's
breakfast preferences, favourite colour, or political opinions. It exposes
no such selectors.

## 1. Device identity and hardware specification

Documented (Logitech GROUP technical specifications):

- USB 2.0 high-speed, UVC 1.5, H.264 via hardware; 1080p30.
- Pan ±90° (marketed as 260° mechanical pan), tilt +35°/−45°.
- Zoom 10× HD (5× optical + 2× digital), raw DS values 100–1000 measured.
- Field of view 90° diagonal / 82.1° horizontal / 52.2° vertical (wide);
  22° diagonal at full tele.
- Autofocus; focal length 10cm–∞ (wide) to 80cm–∞ (tele).
- 5 camera presets (remote), blue LED.

A same-hardware caveat from independent measurement (obs-ptz issue #278):
the ConferenceCam hardware (V-U0032) enumerates as `046d:0858` with GROUP
firmware and `046d:0848` with CC3000e firmware; the PID reflects firmware
feature set, and XU presets reportedly work only on `0858`. The camera used
here enumerates in its Windows device path as `vid_046d&pid_086e` and its
XU presets work (measured).

## 2. Interfaces

### 2.1 Standard UVC / DirectShow (`IAMCameraControl`, `IAMVideoProcAmp`)

Measured on this camera (Windows, DirectShow):

| Property | Supported | Range | Step | Notes |
|---|---|---|---|---|
| Pan (absolute) | **No** | — | — | `Get` fails; range unsupported |
| Tilt (absolute) | **No** | — | — | `Get` fails; range unsupported |
| Roll | No | — | — | `Get` fails |
| Zoom | Yes | 100–1000 | 1 | 100 = 1.0×; manual only (`auto=False` always) |
| Exposure | Yes | −11…−2 | 1 | auto available; sat at −5 auto in all dumps |
| Iris | No | — | — | `Get` fails |
| Focus | Yes | 0–255 | 1 | auto+manual; 0 = infinity … 255 = macro (uvcdynctrl) |

Processor-plane (`IAMVideoProcAmp`), measured: Brightness, Contrast,
Saturation, Sharpness, Gain (0–255, step 1); WhiteBalance (2000–7500,
step 1, auto available); BacklightCompensation (0–1); PowerLineFrequency
(1–2, manual **not** supported — skip on write). Hue, Gamma,
ColorEnable: unsupported.

Independent corroboration: on Linux the same cameras expose only
`zoom_absolute` (100–1000 step 1) plus `pan_speed`/`tilt_speed` (−1..1)
via standard V4L2 — i.e. **there is no standard absolute pan/tilt on this
hardware anywhere** (obs-ptz #278). Standard relative pan/tilt exists as
motor start/stop only (see §4.3).

Note: the app drives XU absolute positioning over the standard interface
because the Logitech XU provides a register the standard interface lacks.
That register is not an encoder feed (see §5).

### 2.2 Logitech XU property sets (documented)

From PTZControl `ExtensionUnitDefines.h` (the only public header found;
author obtained the Logitech Collaboration Software Reference Kit (CSRK)
from Logitech):

- `LOGITECH_XU_DEVICE_INFORMATION` {69678EE4-410F-40DB-A850-7420D7D8240E}:
  0x01 firmware version, 0x02 CRC, 0x03 EEPROM version, 0x04 sensor info,
  0x05 processor info, 0x06 USB info, 0x09 lens FOV, 0x0A sensor dimension,
  0x0B extended firmware version.
- `LOGITECH_XU_VIDEOPIPE_CONTROL` {49E40215-F434-47FE-B158-0E88D750231B}:
  0x01 colour boost, 0x02/0x03 native mode forced/auto, 0x04 RightLight
  mode, 0x05 RightLight ZOI, 0x06 FW zoom, 0x07 dual ISO, 0x08 sensor
  cropping, 0x09 MJPEG resync, 0x0A advanced digital zoom, 0x0B MJPEG
  compress ratio, 0x0C HDR.
- `LOGITECH_XU_TEST_DEBUG` {1F5D4CA9-DE11-4487-840D-50933C8EC8D1}: register/
  EEPROM/sensor/ISP test access, peripheral mode/op/access (0x07–0x09,
  0x15), TDE mode, gain access, low-light priority, colour-processing
  disable, pixel-defect correction, lens shading, gamma, integration time,
  raw bits/pixel, H264 frame number (0x16).
- `LOGITECH_XU_PERIPHERAL_CONTROL` {FFE52D21-8030-4E2C-82D9-F587D00540BD}
  — the unit this app and all cited tools use for PTZ:
  0x01 relative pan/tilt, 0x02 preset/reset mode, 0x03 max-resolution
  support (name per header), 0x04 AF motor control, 0x05 AF blob,
  0x06 AF VCM parameters, 0x07 AF status, 0x08 AF thresholds, 0x09 LED,
  0x0A peripheral status, 0x0B speaker volume, 0x0C device codec status
  (name per header — see §3 conflict on GROUP firmware), 0x0D speaker,
  0x0E mode, 0x0F audio library mode, 0x10 motor steps control.

### 2.3 XU peripheral unit as measured on this camera (GET scan 0x00–0x1F)

Method: GET with `KsPropertyTypeGet|Topology` (the same flags the app uses
for 0x01/0x02/0x0C), 16-byte buffer (256 for 0x00), at the initial position
(P=−28800, T=−32400, zoom 180).

| Sel | hr | Ret | Data at initial position | Semantics (evidence) |
|---|---|---|---|---|
| 0x00 | 0x8007007A at 16B; OK at 256B | 24 | `212DE5FF 30802C4E 82D9F587 D00540BD 0D010303 0349FF00` | First 16 bytes are the peripheral GUID in LE byte order (`FFE52D21-…`); trailing 8 bytes unknown (version/caps). Not position. |
| 0x01 | OK | 4 | last relative command (int16 pan, int16 tilt) | **Measured**: diffs show it equals the last relative values sent (50/35, then 200/0, then 0/0 after stop, then −50/0). It is a command register, not feedback. |
| 0x02 | OK | 1 | last mode byte sent | **Measured**: 0x0C after slot-1 recall, 0x0E after slot-3 recall (recall = 11+slot). Command register. |
| 0x03–0x08 | 0x80070490 (not found) | 1 | `00` | Not GET-able on GROUP firmware (may be SET-only or absent). |
| 0x09 | OK | 5 | `02 03 01 00 03` | Constant across all positions/states in diffs. Documented as LED on other models; semantics here unconfirmed. Never changed in any diff. |
| 0x0A, 0x0B | not found | 5 | zeros | — |
| 0x0C | OK | 8 | int32 LE pan, int32 LE tilt (arcsec) | **Measured**: tracks every absolute/slot/relative result in this document. The app's absolute pan/tilt register. (Named "device codec status" in PTZControl's header — that name does not match GROUP firmware behaviour; treat the header name as wrong/model-specific for 0x0C.) |
| 0x0D, 0x0E | not found | 8 | zeros | Buffer returned zeroed despite error. |
| 0x0F | OK | 14 | `0200 0600 FCFF F4FF F4FF 0000 0000` (int16s 2, 6, −4, −12, −12, 0, 0) | Constant across all positions/states. Structure unknown (limits/caps-like). |
| 0x10 | not found | 14 | zeros | Documented "motor steps control" — not GET-able here. |
| 0x11–0x18 | OK | 1–4 | `00`, `00000000`, `00`, `0000`, `0000`, `BB02` (699), `2B02` (555), `38` (56) | Constant across pan −90°…+90°, tilt, zoom, focus in diffs. Not position encoders. Semantics unknown. |
| 0x19–0x1F | not found | 1 | `00` | — |

Differential scans (baseline vs after +30° absolute, slot recall, zoom 900)
changed **only 0x01, 0x02 and 0x0C**. No other scanned selector carries
position, zoom, or focus state.

## 3. Absolute pan/tilt (XU 0x0C)

Protocol (measured): 8 bytes, int32 LE pan then tilt, arcseconds.
Set and Get use the same selector. Documented pan range ±4480 relative
units is unrelated; absolute range is the mechanical ±90° / +35°…−45°
(spec) — measured sets to (−324000, −144000) and (+324000, +108000)
read back exact register values.

Measured behaviour:

- **Sub-degree setpoints are representable in the register**: set
  −27900 read −27900; set −30600/−30600 read exact, both runs.
- **Register updates instantly on SET; the motor does not.** Trajectory
  sampling (300ms) after a +30° absolute set: samples at t=0–930ms
  already show the target register, then −244800/−144000 (run 2) or
  −190800/−100800 (run 3) for ~4s, then target again. After an absolute
  set back to start, samples show start instantly, then the *previous*
  target for ~1.5s, then start. Reported position during/after large
  moves is therefore some combination of commanded register, stale
  register, and transit artefacts — **not a reliable physical position
  feed during motion**.
- **One deterministic anomaly**: set pan to start+1800 from −28800 landed
  readback −25200 (start+3600) in two independent runs, overshooting the
  setpoint by 1800. Other absolute sets (+900, +3600, −1800/+1800,
  back-to-start, min, max) read back exact.
- Settle polls that break on 3 equal reads (~930ms) routinely fire
  during the pre-motion dead time (see §7 latency), i.e. "stable" reads
  frequently mean "hasn't started yet."

## 4. Relative pan/tilt

### 4.1 XU relative (selector 0x01) — documented

- Payload: two LE int16 (pan, tilt). Documented range pan ±4480,
  tilt ±1920, resolution 1 unit (GET_MIN/MAX/RES on Linux; obs-ptz #278
  measurement on GROUP/CC3000e hardware).
- Kernel uvcdynctrl data for Logitech motor control states the unit as
  **1/64 of a degree with 1° resolution** (documented for the older
  motor-control GUID; whether the peripheral-control GUID shares the
  scale is not documented — treat as approximate).
- cameractrls uses fixed magnitudes per step count
  (pan int16 256/512/1024/2048-ish patterns: LEFT1=`00 01`, LEFT8=`00 08`,
  RIGHT1=`FF FE`, DOWN1 tilt=256, UP1 tilt=−257) — i.e. its "1 step"
  is 256 units. At 1/64°/unit that is 4°; at 1/256°/unit (fixed-point
  degrees) it is 1°. Our measurements below favour ~50–72 arcsec/unit.

### 4.2 XU relative — measured here

- Single +50 pan step from −28800 (long observation): reported jumped
  **+3600 within ~610ms** and stayed; −50 returned −3600 by the next
  sample. Implied 72 arcsec/unit if the reported jump is the full
  displacement.
- Raw +200 pan (selector 0x01 direct): reported unchanged for ~1.85s,
  then jumped **+14400** in one 300ms sample interval and stayed there
  for 10s+ with no stop command. 200 units → 14400 arcsec = 72/unit.
- +100 pan disturb in-session: reported +7200 (72/unit). Via short-lived
  CLI processes: +100 reported +3600 (36/unit) — truncated, see §7.
- Cumulative +50×12 in-session: reported never changed during the steps
  (~930ms polls); one −50 back-step then produced −3600. Large steps
  (+500/+1000) consistently took effect **one phase late** (each probe
  reflected the previous command). Tilt +35×16: no reported change at
  all during the steps.
- Sign: pan positive = reported pan increases (right). Tilt positive
  (0x01 tilt int16) = reported tilt *decreases* in the large-step data
  (+500 → −25200…−28800 reported change, lag-contaminated).
- **User observation (interactive run)**: an XU +50 step produced **no
  visible camera movement** at all, while earlier harness runs showed
  reported register jumps after XU steps. Register change ≠ guaranteed
  physical movement for this selector; treat XU relative as unreliable
  for physical positioning until a long-observation single-step test in
  a fresh session says otherwise. (The v3 single-step test above is
  exactly that, in a long-lived session, and did show a reported jump —
  physical movement during that specific test was not independently
  observed with timestamps.)

### 4.3 DirectShow relative motor (GUI D-pad default path)

- `IAMCameraControl` Pan/Tilt *relative* properties exist as motor
  start/stop (`pan_speed`/`tilt_speed` −1..1 on Linux; same semantics
  via DirectShow). PTZControl documentation: standard timer mode
  (motor on for a timer interval, default 70ms) is the finer control;
  Logitech XU step mode is rougher. Our app's tap = motor on for
  `MotorPulseMs` (default 70ms), fine = repeated 45ms pulses, hold =
  continuous until release.
- User-observed: 1–2 D-pad taps left corrected Högtalaren framing while
  the displayed degrees stayed −38.00. Physical displacement per tap is
  sub-degree; exact arcsec-per-ms-pulse was **not measured** (no
  pulse-width series was run — see §9).

## 5. Hardware presets (XU 0x02)

Documented/measured encoding (1 byte): 1 = reset pan, 2 = reset tilt,
3 = home/both, 4–11 = save slot 1–8, 12–19 = recall slot 1–8.
Our code: home=3 ✓, save=3+slot ✓, recall=11+slot ✓.

Measured:

- Recall execution latency: in slot-from-far trajectories the reported
  position did not begin changing for ~1–3s after the recall command;
  endpoints then arrived during later phases.
- Endpoint reported position vs stored preset values varied by run:
  slot2 recall landed exact (−136800/−28800) in one run, −129600/−32400
  (off by +7200/−3600) in another; slot3 landed −28800/+54000 vs stored
  −32400/+57600; slot1 recalls while already there: exact.
- Second consecutive recall (pressing again) changes nothing when
  already at the recalled position (user observation + logs).
- Stored preset Pan/Tilt in config are whole-degree or absolute-register
  captures (see §6); the camera slot itself stores the motor position at
  save time, which can be sub-degree. The two representations can differ
  by 3600 arcsec (observed Standard: stored −46800 vs slot readback
  −50400 at one point; later config had −28800/−32400 matching reads).

## 6. Storing positions at save time

- `CaptureCurrentIntoPreset` (app): reads XU absolute (0x0C) into
  stored Pan/Tilt, then `SaveHardwarePreset` teaches the camera slot at
  the current physical position. The stored arcsec and the slot's motor
  counts have different granularities; neither is a complete record of
  sub-degree framing.
- Editor Pan/Tilt fields were integer degrees until the fractional
  display change; any preset saved through integer fields was rounded
  to whole degrees at that moment.
- Absolute readbacks after absolute sets can be sub-degree multiples of
  900 arcsec (observed −27900, −30600); after slot/relative moves they
  were always multiples of 3600 in our logs. Whether that is register
  quantization per path or simply the positions involved is **not
  resolved** — no test isolated readback granularity at a known
  sub-degree physical position (that would require visual confirmation
  of physical angle, which no API here provides).

## 7. Command latency, cadence, and apparent drift

Measured here and independently (obs-ptz #278, same hardware family):

- One XU command: ~100–200ms latency + 400–700ms travel; travel time
  near-constant regardless of magnitude (firmware varies speed).
- **Cadence limit ~700ms**: issuing XU commands faster than ~700ms
  apart can wedge the motor (unresponsive until replug, video keeps
  streaming, requests still return success) — independent measurement.
  Our `MoveRelativeStepAsync` already enforces a 700ms cadence for
  relative steps only; absolute/slot/zoom/focus sets have no rate limit
  in app code.
- In our trajectories, reported position frequently does not change for
  1–3s after a command, then jumps (register updates) — by the time a
  load's settle polls break (3 equal reads ≈ 930ms), the motor may not
  have started. Load completion based on reported stability therefore
  routinely precedes physical arrival; subsequent movement reads as
  "drift after load." A 60s untouched watch at Standard showed **zero**
  reported drift (P/T/focus/gain/exposure constant), so sustained
  creep at a fixed position was not observed in reported values.
- Tilt backlash is documented by independent measurement: reversing
  direction eats part of the first step (256 tilt units: +73px one way,
  −62px back at 720p). Not independently measured here.

## 8. Zoom and focus

- Zoom: DS property, 100–1000 step 1 (100 = 1.0×), readbacks exact in
  all tests (160, 180, 900). Hardware is 5× optical + 2× digital
  (Logitech spec); the optical/digital crossover value was not probed.
- Focus: DS property 0–255 step 1 (0 = infinity, 255 = macro per
  uvcdynctrl). Settled readback after a manual set:
  94→93, 56→55, 200→199, 102→102 (repeated across runs; −1 typical,
  not a constant offset).
- Zoom→focus coupling (measured in-session): after setting zoom 900
  from a known focus 199, focus readback fell to 17 within one 300ms
  sample and stayed 17 while zoom stayed 900; after zoom back to 180
  it stayed 17, then 18. Earlier CLI-per-process runs showed focus
  falling over seconds after zoom changes (55@1.8× → 43@1.6× → 17@9×).
  Focus must therefore be set **after** zoom in any load sequence, and
  verified after settling, not immediately.
- Autofocus: initial state in tests was auto (52) before any preset
  load; preset loads set manual focus per preset and readback
  `auto=False` thereafter.

## 9. Image / proc-amp properties

Measured supported: Brightness, Contrast, Saturation, Sharpness, Gain
(0–255 step 1); WhiteBalance (2000–7500 step 1, auto available);
BacklightCompensation (0–1); Exposure (−11…−2 step 1, auto available,
sat at −5 in all dumps); PowerLineFrequency (1–2, read-only).
Hue, Gamma, ColorEnable unsupported.

Set/read/restore per property: exact (+1 step read back +1, restore
exact) for all writable properties tested.

Anomaly: Gain readback wandered uncommanded over minutes between runs
(19→9 in one run span, 26→30 in another, then stable at 30 for the 60s
watch; exposure and white balance stayed constant throughout).
Cause unknown — scene lighting changed as the camera moved during
tests is a possible contributor; automatic gain behaviour despite
`auto=False` readback is unconfirmed. Not resolved.

## 10. What remains unknown

1. Physical displacement per DirectShow motor pulse width
   (10/45/70/150/300/1000ms) in arcsec — never measured; the GUI tap
   path's displacement curve is inference-free territory right now.
2. XU relative step: true displacement per unit (documentation says
   1/64°/unit with 1° resolution for the older motor-control GUID;
   our data fits ~50–72 arcsec/unit under lag contamination), and
   whether it is displacement- or velocity-like when commands are
   spaced ≥3s apart (single-step long-observation tests were
   contaminated by queue lag from prior phases).
3. Physical vs registered position during transit — resolvable only
   with visual timestamps (user pressing Enter when movement stops),
   which the interactive harness attempted but whose first step
   (XU +50) produced no visible movement, invalidating that step.
4. Selector 0x00 tail bytes (8 bytes after the GUID), 0x0F structure
   (14 bytes: int16s 2, 6, −4, −12, −12, 0, 0), 0x11–0x18 semantics
   (static across every state tested), SET semantics of all selectors
   other than 0x01/0x02/0x0C/0x09 (not probed — unknown writes are
   risky), and the 0x03 "maximum resolution support" selector
   (GET not-found on GROUP).
5. Focus behaviour at other zoom levels and approach directions;
   optical/digital zoom crossover; focus motor hysteresis.
6. Long-duration drift (hours), behaviour at pan/tilt limits under
   relative commands (one anomalous readback at max: −28800/−144000
   after a beyond-limit relative step), and multi-camera behaviour.
7. Why stored-vs-slot reported values differ by exactly 3600 in some
   saves (e.g. −46800 stored vs −50400 readback): save-time capture
   rounding, editor integer-degree entry, and slot quantization are
   all consistent with parts of the data; no single cause is proven.

## 11. Implications for programming the app (only what the data above supports)

- Never trust reported stability within ~3s of a pan/tilt command.
- Rate-limit XU commands to ≥700ms apart (all command types, not just
  relative steps) per independent measurement.
- Treat camera slots as authoritative for slot presets; stored
  Pan/Tilt are whole-degree-ish captures and must not be force-set over
  a slot recall.
- Set zoom before focus; verify focus after ≥800ms settle.
- Prefer one correctly-sized command over repeated small ones
  (firmware travel time is near-constant; repeated commands queue/lag).
- Sub-degree framing achieved by stepping cannot be represented in
  stored Pan/Tilt if readback at save time is whole-degree; any exact
  return-to-point design must either rely on the camera slot's own
  stored motor position or record additional offset information
  captured at save time. Which of those the firmware slot actually
  preserves is item 1–3 of §10.

## 12. Probe-all run (2026-12-21, in-session, single long-lived session)

Method: one process/session, live-streamed transcript, stability polls
(300ms, 3 equal reads) per measurement unless noted. Initial state:
P=−28800, T=−32400, zoom 180, focus 58 manual, gain 5. Config presets at
run time: Standard slot1 (−28800/−32400, 180, F60), Högtalaren slot2
(−136800/−28800, 900, F102), Kungen slot3 (−32400/+57600, 730, F67).

### 12.1 Topology (KS filter graph)

10 nodes, 11 connections, 3 categories
(6994AD05-93EF-11D0-A3CC-00A0C9223196,
65E8773D-8F56-11D0-A3B9-00A0C9223196 [capture category],
E5323777-F976-4F5B-9B55-B94699C46E44).

| Node | Type GUID | Name (Swedish Windows) | Logitech sets supported (BASICSUPPORT) |
|---|---|---|---|
| 0 | DFF229E6-F70F-11D0-B917-00A0C9223196 | Videokameraterminal (video camera terminal) | none of the 4 |
| 1 | DFF229E5-F70F-11D0-B917-00A0C9223196 | Videobehandling (video processing) | none |
| 2–8 | 941C7AC0-C559-11D0-8A2B-00A0C9255AC1 | Enhetsspecifik (device specific) | see below |
| 9 | DFF229E1-F70F-11D0-B917-00A0C9223196 | Direktuppspelad video (direct-streaming output) | none |

Device-specific nodes by supported property set:

- **Node 3 — Device Information** {69678EE4-…}: selectors GET succeed for
  0x00 (23B: GUID + `070103023F0F00`), 0x01 (4B `06088500` — firmware
  related, undecoded), 0x02 (2B `1DF0`), 0x03 (2B `0602`), 0x04 (2B
  `0426`), 0x05 (2B `3200`=50), 0x06 (6B `6D04 6E08 1800` — contains
  VID 046D and PID 086E as LE int16s), 0x09 (2B `0001`), 0x0A (4B zero),
  0x0B (2B `0400`), 0x0C (1B `01`). BASICSUPPORT access=1 (GET).
  DEFAULTVALUES responses carry the KS general type-set GUID
  {A09BE997-EABD-11CF-A5D6-28DB04C10000} with member lists whose final
  value equals the current GET value in each case.
- **Node 4 — Test/Debug** {1F5D4CA9-…}: GET succeeds for 0x00 (24B GUID+
  tail `10010303FFFFC300`), 0x01 (`0094`), 0x02–0x03 (0), 0x04 (`AA`),
  0x05–0x08 (0), 0x09 (`5555`), 0x0A–0x0D (0), 0x0E (`03`), 0x0F–0x10
  (`01`), 0x11 (0, 4B), 0x12 (`31` on peripheral node in earlier scan;
  `31` here is node 4 sel 0x12), 0x17–0x18 (0). Mostly zero/status.
- **Node 5 — VideoPipe** {49E40215-…}: GET succeeds for 0x00 (23B GUID+
  tail `0B010302AAFF00`), 0x02 (0), 0x04 (0), 0x06 (`0100`=1), 0x08
  (6B `000000000101`), 0x09 (`010A`), 0x0A (`0100`), 0x0B (`0100`),
  0x0C–0x0D (0), 0x0E (0, 2B), 0x0F (0, 4B), 0x10 (16B zeros;
  GETPAYLOADSIZE itself insufficient-buffer at 8B).
- **Node 6 — Peripheral Control** {FFE52D21-…}: as §2.3, plus GET
  payload-size quirks: GETPAYLOADSIZE returns the payload bytes
  themselves misinterpreted (our harness read first uint32 as size:
  sel 0x01 → 200 after a +200 command, sel 0x0C → 4294938496 =
  0xFFFF8F80 pan value). I.e. GETPAYLOADSIZE on this firmware echoes
  data rather than reporting a size — do not rely on it.
- Nodes 2, 7, 8 (device-specific): no Logitech set supported
  (BASICSUPPORT 0x80070492). Their purpose is unknown; they exist in
  the topology between processing and peripheral nodes (connections
  2–8 chain 0→1→2→…→9 in order).

Selector 0x00 on every Logitech node returns: 16-byte property-set GUID
(LE), then 7–8 tail bytes that differ per unit
(peripheral `0D0103030349FF00`, device-info `070103023F0F00`,
test-debug `10010303FFFFC300`, videopipe `0B010302AAFF00`).
Tail semantics unknown (version/unit-id/caps candidates).

**Pins/formats: NOT obtained.** `IBaseFilter::EnumPins` cast failed
(`InvalidCastException` in marshaling, caught and logged as
`PINS ERROR`); the run continued. Video formats/resolutions therefore
remain documented-only (1080p30 max, 90° diag FOV) from Logitech specs.

### 12.2 Raw DirectShow sweep (IDs beyond the named enums)

CameraControl IDs (GetRange/Get, hr): 0 Pan, 1 Tilt, 2 Roll, 5 Iris —
all `0x80070490` (not found). 3 Zoom (100–1000/1), 4 Exposure
(−11…−2/1), 6 Focus (0–255/1) supported as in §2.1. **IDs 10 and 11
(pan/tilt relative) report range min=1, max=1, step=1, default=1,
caps=0, value=1** — the driver reports relative properties as
present-but-degenerate ranges. IDs 7–9, 12–15: not found.

ProcAmp IDs: 0,1,3,4,7,8,9,13 supported as in §2.1; 2 (Hue), 5 (Gamma),
6 (ColorEnable), 10–12, 14–20 not found.

### 12.3 XU relative steps (single session, restore-to-start between sizes)

Pan (restore = absolute set to start, then step, then 10s trajectory +
stable read; reported delta vs restored start):

| Size | Reported Δ (arcsec) | Notes |
|---|---|---|
| +1 | 0 | trajectory flat 10s |
| +10 | 0 | flat 10s |
| +50 | 0 | flat 10s (contrast v3 run: +3600 within 610ms — see note) |
| +100 | +3600 | first change at t=2168ms |
| +256 | +14400 (from −25200 baseline*) | first change t=618ms |
| +500 | +25200 (from −14400*) | first change t=1240ms |
| +1000 | +50400 (from −3600*) | first change t=1237ms |
| +4480 | −7200 (from +21600*) | **reversed/clamped at range max** |

*Baselines marked * are the pre-step read after restore, which itself
had not yet taken effect in several cases (restore reads lagged the
absolute set by a whole poll cycle), so per-size deltas for
256/500/1000 carry that contamination. Clean cases (+1/+10/+50 → 0;
+100 → +3600 at 2.2s) are uncontaminated.

Tilt (sign: positive int16 → reported tilt decreases):

| Size | Reported Δ |
|---|---|
| +1 | 0 (pan also jumped +7200 during this poll — backlog) |
| +35 | 0 |
| +100 | −3600 at t=308ms |
| +256 | −14400 from −36000 baseline (step Δ −10800) |
| +500 | −25200 from −46800 baseline (step Δ −10800) |
| +1920 | −111600 (to range min −144000) |

Contradiction with the v3 run unresolved: there, a single +50 pan step
reported +3600 within 610ms; here +50/+10/+1 all reported 0 over 10s
each. Session age/state, preceding command backlog, and cadence-lock
state all differed between runs. XU relative displacement per unit is
therefore **not reliably measurable from reported values alone** in
either run; documented scale is 1/64°/unit (56.25 arcsec/unit), which
fits the clean +100 → +3600 (36/unit, truncated by whole-degree
reporting) and +256 → ~+10800–14400 (42–56/unit) observations only
approximately.

### 12.4 DirectShow motor pulse widths (pan right, restore between)

| Pulse | Reported Δ |
|---|---|
| 10ms | 0 |
| 45ms | 0 |
| 70ms | 0 |
| 150ms | 0 |
| 300ms | +14400 (first change t=1543ms) |
| 1000ms | +43200 (first change t=1854ms) |

Tilt pulses: dir+1 (up) 70ms → +7200 (t=929ms); dir−1 70ms → −7200
(t=2166ms); dir+1 300ms → +21600 (t=1237ms); dir−1 300ms → −7200
(t=2172ms, **asymmetric**: 300ms down moved no more than 70ms down).

Caveat: several pulse baselines read tilt at −144000 (range min)
because the restore absolute set had not yet taken effect in reported
values — pan deltas remain valid (pan baselines were start), tilt
baselines were verified start each time. Sub-150ms pan pulses produced
no reported movement in this session state; whether the motor moved
sub-degree invisibly to the readback is unknown (no visual timestamps
were collected in this run).

### 12.5 Absolute matrix (lag-contaminated, see notes)

Pan sets from start −28800: −324000, −136800, −28800, 0, +28800,
+324000, −27900 all read back −28800 within their stable polls
(1.5–2.5s); −27000 read −25200; −30600 read −25200. Tilt sets then
landed in sequence one step behind: set −144000 read −32400 (previous),
set −32400 read −144000 (previous set), set 0 read 0, set 54000 read
54000, set 108000 read 108000, set −30600 read 108000 (unchanged).
Restore to start then read exact. Interpretation limited to: absolute
commands take effect in reported values with multi-second, variable
delay; reading too early shows the previous position.

### 12.6 Slot matrix (12s sampling per slot, endpoints)

| Slot | Final read (P,T) | Stored preset (config) | Latency to first reported change |
|---|---|---|---|
| 1 | −28800, −32400 | Standard −28800, −32400 | already there |
| 2 | −140400, −25200 | Högtalaren −136800, −28800 | 3716ms |
| 3 | −32400, +57600 | Kungen −32400, +57600 | 2160ms |
| 4 | 0, 0 | (no preset) | 2474ms |
| 5 | 0, 0 | (no preset) | never moved |
| 6 | 0, 0 | (no preset) | never moved |
| 7 | −28800, +108000 | (no preset) | 3407ms |
| 8 | 0, −7200 | (no preset) | 1856ms |

Empty slots 4–8 contain factory/leftover positions (home 0/0 for
4–6; slot 7 = (−8°, +30°), slot 8 = (0°, −2°)) — they are not blank.
Slot 2 endpoint in this run: pan −140400 (stored −136800, Δ−3600),
tilt −25200 (stored −28800, Δ+3600) — both one degree off in opposite
directions from stored whole-degree values.

### 12.7 Limits trajectories

- abs-min set: register reads min instantly (t=0), flips to
  start (−28800/−32400) at t=613ms, back to min at t=4637ms, stays.
- abs-max set: register max instantly, flips to min at t=621ms,
  back to max at t=8700ms, stays.
- Relative step beyond max (+50/+35 at pan+90°/tilt+30°): reported
  moved to (320400, 104400) — exactly one degree *inside* each limit —
  by t=615ms and stayed. Relative step beyond min (−50/−35 at
  −90°/−40°): reported tilt moved +3600 (one degree inside), pan stayed.

### 12.8 Focus matrix (settled readback)

Zoom 180: set 0→18, 56→55, 94→93, 102→100, 200→199, 255→255.
Zoom 900: set 0→17, 56→55, 94→93, 102→102, 200→199, 255→255.
Focus 0 never settles at 0 (18/17 observed); 255 settles exact.
Zoom matrix (focus read ~1.5s after zoom set, prior focus 255):
100→255, 160→43, 500→255, 900→17, 1000→17. Focus readback after a
zoom change is a function of zoom direction, magnitude, and history —
not a constant offset.

### 12.9 Proc-amp matrix

Every supported property: min/max/mid sets read back exact; restore
exact — except WhiteBalance restore to auto re-tracked to 4822
(original auto value at dump 3081; auto WB re-converges to scene
dependents) and Gain, which after restore read 5 in the final dump
(original 5 this run; in earlier runs final gain differed from initial
by −10/+2 with no commands in between — slow wander, cause unknown).
Exposure stayed −5 auto in every dump of every run. LED selector 0x09:
GET `0203010003`, SET with identical bytes succeeds, GET unchanged.

### 12.10 Remaining unknowns after probe-all

1. Physical vs registered position during transit (no visual
   timestamps were collected; reported values during motion include
   stale, previous-target, and out-of-path values).
2. DS motor pulse-width → displacement curve below 300ms (all pan
   pulses ≤150ms reported zero; physical sub-degree movement
   cannot be excluded).
3. XU relative unit scale and execution semantics under clean
   conditions (results differ between runs; queue lag dominates).
4. Pin formats/resolutions (enumeration cast failed).
5. Semantics of peripheral selectors 0x0F, 0x11–0x18 (static values
   that drift slowly between runs: 0x16 699→705, 0x17 555→540,
   0x18 56→24 across days) and SET behaviour of all non-PTZ selectors.
6. Focus behaviour at intermediate zooms and approach directions;
   optical/digital zoom crossover point.
7. Gain/white-balance auto wander causes; drift over hours.

## Sources

- PTZControl `ExtensionUnitDefines.h` (xMRi) —
  https://raw.githubusercontent.com/xMRi/PTZControl/main/PTZControl/ExtensionUnitDefines.h
- PTZControl project/readme (modes, CSRK origin) —
  https://github.com/xMRi/PTZControl
- obs-ptz issue #278 (independent measurements on 046d:0858/0848) —
  https://github.com/glikely/obs-ptz/issues/278
- cameractrls Logitech peripheral constants —
  https://github.com/soyersoyer/cameractrls/blob/main/cameractrls.py
- Linux kernel uvcdynctrl Logitech data (motor relative unit/resolution) —
  https://github.com/cshorler/webcam-tools/blob/master/uvcdynctrl/data/046d/logitech.xml
- Logitech GROUP technical specifications —
  https://support.logi.com/hc/en-001/articles/360023301834-GROUP-Technical-Specifications
- Empirical probe transcripts from this camera (Dec 2026): CLI-per-process
  run, in-session run v2, in-session run v3 with trajectories and 60s
  drift watch (values quoted above; full transcripts retained by the user).
