# Simagic P-Active USB protocol (community notes)

This document describes how the Simagic P-Active active pedal (USB VID `0x3670`, PID `0x0904`) talks to a PC, and how
its firmware interprets what it receives. It is the protocol the plugin in this repository uses. For how Simagic's own
app drives the pedal, see [simpro.md](simpro.md).

> **Unofficial community work.** Not affiliated with, endorsed or supported by Simagic. Everything here comes from
> observing USB traffic, testing on one pedal, and static analysis. It may be wrong or incomplete, and it may change
> with any firmware or SimPro Manager update. Sending the wrong frames to an active pedal can make it vibrate or change
> its force unexpectedly: test at low amplitude and keep your foot ready to come off the pedal.

**Versions examined:** P-Active firmware V1.0.19.0, SimPro Manager 3.2.6.14055, SimHub 9.13.11 (for the plugin).
Hardware tests were done on one P-Active used as the brake; the clutch and throttle on that setup were other pedals.

## Evidence legend

Every non-trivial claim carries one of these tags:

| Tag | Meaning |
|---|---|
| **[hardware]** | Observed on the USB wire, or felt or measured on the pedal. |
| **[firmware]** | From static analysis of the pedal firmware. Not necessarily tested on hardware. |
| **[SimPro]** | From static analysis of SimPro Manager. |
| **[inferred]** | Reasoned from the above, not directly shown. |

## Warning: do not force USB re-enumeration

Do **not** disable/enable the pedal in Device Manager (or with PnP commands) to provoke traffic. The pedal has its own
power supply, so a USB re-enumeration does not reset its firmware: it kept its previous host session, and afterwards no
application (SimPro Manager, games, SimHub) re-attached to it, even after SimPro Manager was restarted. Only a power
cycle of the pedal recovered it **[hardware]**. Why it stays stuck is **[inferred]** (the pedal keeps the old session
and does not hand-shake again; applications also open the device only at start-up).

## 1. Overview

- The pedal is a USB composite device. Everything described here uses its **HID interface** (interface 3).
  **[hardware]**
- Host to pedal: 64-byte HID reports with report ID **`0x80`** carrying framed **protobuf** messages (connection,
  settings, haptic effects), plus a raw 64-byte HID output report **`0x03`** for a simple pulse-train vibration.
  **[hardware]**
- Pedal to host: HID input report **`0x02`** carrying the same framing (connection, heartbeat), and HID input report
  **`0x01`** with continuous sensor values (~850-965 reports per second). **[hardware]**
- The HID interface is **not exclusive**: a second program can open it and send frames while SimPro Manager is running,
  and the pedal acts on them. **[hardware]**
- Inside the pedal an ~8 kHz control loop turns a configurable position-to-force curve into motor torque; vibration
  is layered on top. **[firmware]** (The loop rate comes from the integration step constant; **[inferred]** from
  that.)

## 2. USB interfaces and endpoints

| Interface | Class | Use |
|---|---|---|
| 0 | Vendor (WinUSB, bulk IN `0x81` / OUT `0x02`) | Not used by SimPro Manager for this protocol; purpose unknown. Normally admits one opener, so avoid it. **[hardware]** |
| 1 | CDC serial | Purpose unknown. **[hardware]** |
| 3 | HID | All of the protocol below. Interrupt IN `0x87`, interrupt OUT `0x08`, plus the control endpoint for feature reports. **[hardware]** |

HID reports declared by interface 3 (sizes exclude the report ID byte) **[hardware, firmware]**:

| Report ID | Type | Size | Use |
|---|---|---|---|
| `0x01` | Input | 18 B | Game axes (brake at bytes 3-4) and sensor values (section 9). |
| `0x02` | Input | 63 B | Framed messages, pedal to host. |
| `0x80` | Output | 63 B | Framed messages, host to pedal: **haptic effects** (`RunEffects`). |
| `0x80` | Feature | 63 B | Framed messages, host to pedal: **connection and settings**. |
| `0x03` | Output | 63 B | Raw pulse-train vibration channel (section 7). |
| `0x03` | Feature | 63 B | Declared; purpose unknown. |
| `0xF1` | Feature | 63 B | Declared; the firmware routes it to a separate handler. On Simagic's HPR haptic reactors `0xF1` carries the motor command; whether the P-Active acts on HPR-style commands is unknown. |

How SimPro Manager sends each kind **[hardware]**:

- Settings and connection messages: control transfer `SET_REPORT`, `bmRequestType 0x21`, `bRequest 0x09`,
  `wValue 0x0380` (feature, ID `0x80`), `wIndex 3`, 64 bytes (Windows `HidD_SetFeature`). The pedal completes each in
  well under a millisecond (median ~0.4 ms).
- `RunEffects` and report `0x03`: interrupt OUT endpoint `0x08` (an ordinary HID output report / `hid_write`).
- Pedal to host: interrupt IN endpoint `0x87`. Windows delivers a copy of every input report to every open handle, so
  a second program sees the same `0x02` frames SimPro Manager does.

Using the other report type for a message (for example `RunEffects` as a feature report) is untested on hardware. The
firmware appears to route `SET_REPORT` for IDs `0x80` and `0x03` into the same handler as the interrupt path
**[firmware]**, but use the report type SimPro Manager uses.

## 3. Framing of report `0x80` / `0x02` messages

Every protobuf message travels in one or more 64-byte reports with a 10-byte header **[hardware]**:

| Byte | Field | Notes |
|---|---|---|
| 0 | Report ID | `0x80` host to pedal, `0x02` pedal to host. |
| 1 | `0x1E` | Constant. |
| 2 | `0x89` | Constant. |
| 3 | Session | The session number the host assigned (section 4). `0xFF` = broadcast / no session. |
| 4 | Message | Message selector (`0x02` = `RunEffects`, `0x21` = brake curve, ...). |
| 5 | Category | `0x01`, `0x03` or `0x04` (see section 5). |
| 6-7 | Length | **Big-endian** total protobuf length across all fragments (header not counted). |
| 8 | Fragment count | `1` when the message fits in one report. |
| 9 | Fragment index | **1-based**: runs `1..count`. |
| 10-63 | Payload | Up to 54 protobuf bytes, zero-padded. |

- Messages longer than 54 bytes are split across several reports with the same header except byte 9. The firmware
  reassembles them. **[hardware]** (seen for curve messages, 4 fragments each)
- Byte 4 selects the message and byte 5 the category in both directions; this matches the captures and the firmware's
  dispatcher. **[hardware, firmware]**

### Protobuf encoding

- The schemas are proto2 (`optional` fields). Field numbers are listed per message below; the firmware uses a compact
  protobuf decoder and its field names are stripped, so names come from SimPro Manager. **[SimPro, firmware]**
- SimPro Manager omits fields whose value is zero or unset and writes fields in field-number order. Integers are
  varints; `double` fields are 8-byte little-endian IEEE 754. **[hardware]**
- Messages that carry a `session_id` field get the live session there **and** in header byte 3. **[hardware]**

## 4. Sessions, connection and heartbeat (category `0x04`)

The host assigns a session number; the pedal stamps it into byte 3 of every frame it sends and only accepts
`0x80` frames that carry it. **[hardware, firmware]**

| Direction | Msg / Cat | Message | Fields used |
|---|---|---|---|
| Pedal to host | `0x01` / `0x04` | `ConnReq` | `session_id`=1, `chip_id`=2 (`ChipId{chip_id_h=1, chip_id_l=2}`, uint64), `firmware_version`=3, `connection_mode`=4, `product_uuid`=6, `device_uuid`=7, board uuid=8 (other fields: `run_mode`=5, `build_no`=9, `hid_pid`=10, `hid_vid`=11) |
| Host to pedal | `0x02` / `0x04` | `ConnAck` | `session_id`=1, `chip_id`=2 |
| Pedal to host | `0x03` / `0x04` | `DeviceHeartBeatReq` | `session_id`=1, `system_staus`=3 (sic; `supply_voltage`=1, `connection_mode`=4, ...), plus optional vibrator state, pedal info, encoder info |
| Host to pedal | `0x04` / `0x04` | `DeviceHeartBeatAck` | `session_id`=1 |

Handshake as performed by SimPro Manager at start-up **[hardware]**:

1. The pedal sends `ConnReq` every 1-2 s whether or not a host is present. With no host it keeps its previous
   session number and keeps working as a pedal.
2. The host broadcasts `ConnAck{session_id=255, chip_id=all ones}` with header session byte `0xFF`.
3. The pedal answers with a `ConnReq` carrying its identity (`chip_id_h`, firmware version, `connection_mode=1`, product,
   device and board ids). This is the only identity/serial exchange; there is no separate "device info" request.
4. The host sends `ConnAck{session_id=N, chip_id{chip_id_h}}`. This **assigns session N**. Observed values: 3, 6, 7.
   A restarted SimPro Manager may pick a new number or the same one.
5. From then on: the pedal sends `ConnReq` about every 2 s and `DeviceHeartBeatReq` about every 2 s (offset by ~1 s);
   the host answers each (`ConnAck` again, `DeviceHeartBeatAck`). So something is exchanged about once a second.

Example frames (session 3; the chip id is replaced by a placeholder):

```
Host ConnAck      80 1E 89 03 02 04 00 0E 01 01  08 03 12 0A 08 <chip_id_h, 9-byte varint>
Pedal heartbeat   02 1E 89 03 03 04 00 08 01 01  08 03 1A 04 08 30 20 01
                                                 session=3, system_staus{supply_voltage=48, connection_mode=1}
```

`supply_voltage=48` is presumably the pedal's 48 V supply **[inferred]**.

**Second program alongside SimPro Manager:** do not hand-shake. Read byte 3 of any `0x02` input frame (ignore `0xFF`)
and use that session in your frames. Re-read it continuously; it changes if SimPro Manager restarts and picks a new
number. **[hardware]** (How a running second program copes with a changed session is untested: the one SimPro Manager
restart seen while the plugin ran re-used the same number.)

**Without SimPro Manager:** a program would have to answer `ConnReq` with its own `ConnAck` and answer every heartbeat.
This is **untested**. Whether the pedal still accepts frames on its old session when no host answers its heartbeats is
also untested.

**Firmware details [firmware]:** host frames whose header session byte does not match the current session are dropped;
the connection messages are exempt so a host can (re)assign the session. `RunEffects` additionally checks the
`session_id` inside each `HapticsPb`. There is also an identity-check message (msg `0x51`) comparing a 16-byte value
with the pedal's own ids; SimPro Manager does not use it over USB **[hardware: never seen]**.

## 5. Message catalogue

All host-to-pedal messages below use report `0x80`.

| Msg | Cat | Message | Report type | Sent by SimPro Manager | Evidence |
|---|---|---|---|---|---|
| `0x02` | `0x04` | `ConnAck` (assigns session) | Feature | At start-up, then ~1/s | [hardware] |
| `0x04` | `0x04` | `DeviceHeartBeatAck` | Feature | After each heartbeat | [hardware] |
| `0x02` | `0x03` | `RunEffects` (haptic tone) | **Output** | While an effect plays | [hardware] |
| `0x21` | `0x03` | `ConfigCalibrPos2D`, `target_id=2` (brake curve) | Feature | On connect and on every edit | [hardware] |
| `0x32` | `0x03` | `ConfigCalibrPos2D`, `target_id=3` (throttle curve, see open questions) | Feature | Same | [hardware] |
| `0x29` | `0x03` | `ActivePedalConfig` (damping, friction, end stops, limits) | Feature | Same | [hardware] |
| `0x22` | `0x01` | `ActivePedalStandardization` (calibration points) | Feature | Not seen on the wire | [SimPro] |
| `0x21` | `0x01`; `0x30`, `0x31` | Unknown | - | Not seen | [firmware] handlers exist |
| `0x51` | - | Identity check | - | Not used over USB | [firmware] |

Pedal-to-host messages (report `0x02`): `ConnReq` (`0x01`/`0x04`) and `DeviceHeartBeatReq` (`0x03`/`0x04`).
No protocol reply to `RunEffects` was seen **[hardware]**; settings messages only get the normal USB completion.

Part ids used throughout: **1 = clutch, 2 = brake, 3 = throttle** **[SimPro]**. Each pedal unit knows its own part id
and only acts on entries for it **[firmware]**. Only the brake (part 2) has been exercised on hardware.

## 6. Haptics: `RunEffects` (msg `0x02`, cat `0x03`, output report)

Schema **[SimPro]**:

```
RunEffects { ctrl = 1 (int32);  ffb = 2 (repeated ForceFB);  haptics = 3 (repeated HapticsPb);
             leds = 4; ledkeys = 5; dev_gpos = 6 }           // 4-6: LED/GPIO, presumably for other devices
HapticsPb  { part_id = 1; amplitude = 2; frequency = 3; elapse_time_ms = 4; wave_type = 5; session_id = 6 }  // all int32
ForceFB    { value = 1; session_id = 2 }
```

What the pedal does with each field:

| Field | Meaning on the pedal | Evidence |
|---|---|---|
| `ctrl` | SimPro Manager always sends 1. Meaning unknown. | [hardware] |
| `part_id` | Which pedal (1/2/3). Must match the receiving unit. | [firmware] |
| `amplitude` | Strength, clamped to 0-100 (%). **0 stops the tone** and resets its frequency to 0. | [firmware] |
| `frequency` | **The pedal plays 0.35 x this value**, clamped to 0-600 Hz after scaling. Wire 30 played 10.4 Hz, 60 played 20.9 Hz, 90 played 31.5 Hz. | [firmware, hardware] |
| `elapse_time_ms` | **Not a duration.** It is the frequency slew rate in Hz per second: the played frequency moves toward the target at this rate. 0 or absent = jump straight to the target. With elapse 20 and wire 90, the tone rose from ~5 to 31.5 Hz at ~20 Hz/s. | [firmware, hardware]; the "0 = no slew" case is [firmware] only |
| `wave_type` | Ignored. The firmware never reads it; the waveform is fixed. SimPro Manager sends 0 (so omits it). | [firmware] |
| `session_id` | Must equal the live session. | [firmware, hardware] |
| `ffb` (`ForceFB`) | Decoded and discarded. SimPro Manager never sends it. | [firmware, hardware] |

Behaviour:

- **A tone persists until it is stopped.** There is no timeout: a single frame with no refresh kept the pedal
  vibrating for the whole 2.5 s test window. **[hardware, firmware]** A program that crashes mid-effect therefore
  leaves the pedal vibrating until something stops it.
- After a stop the played frequency is 0, so every new tone glides up from 0 Hz at the `elapse` rate. With SimPro
  Manager's 400 Hz/s a 23 Hz tone takes ~60 ms to reach pitch. **[firmware]**
- Two ways to stop: `amplitude` 0 (the firmware's explicit stop) **[firmware]**, or `frequency` 0 with the last
  amplitude, which is what SimPro Manager sends **[hardware]**. With frequency 0 the tone should glide to 0 Hz at the
  slew rate and its drive fades out **[inferred]**; whether the two feel different is untested.
- Each unit has a single tone generator, so each new `RunEffects` for a pedal replaces the previous one; two programs
  writing the same pedal would overwrite each other **[firmware, inferred]**.
- `haptics` is repeated, so one frame could address several pedals. SimPro Manager and the plugin send one entry per
  frame; several entries per frame are untested.
- Re-sending a playing tone is not required by the firmware but is harmless. SimPro Manager re-sends every ~6 ms while
  an effect is on **[hardware]**. Frames at that rate are accepted.

Worked example (captured **[hardware]**): brake, amplitude 20, wire frequency 30 (plays ~10.5 Hz), elapse 500,
session 6.

```
80 1E 89 06 02 03 00 0F 01 01   header: session 6, msg 0x02, cat 0x03, length 15, fragment 1 of 1
08 01                           ctrl = 1
1A 0B                           haptics (field 3), 11 bytes:
   08 02                          part_id = 2
   10 14                          amplitude = 20
   18 1E                          frequency = 30
   20 F4 03                       elapse_time_ms = 500
   30 06                          session_id = 6
(zero padding to 64 bytes)
```

Stop frame in SimPro Manager's style (constructed from observed values: frequency omitted, last amplitude 78,
elapse 400, session 3):

```
80 1E 89 03 02 03 00 0D 01 01  08 01 1A 09 08 02 10 4E 20 90 03 30 03
```

## 7. Report `0x03`: continuous pulse-train channel

A raw 64-byte HID output report with no protobuf and **no session check**: any program with the HID interface open can
drive it. **[firmware]** SimPro Manager uses it for ABS and other continuous effects ([simpro.md](simpro.md)).

| Bytes | Content |
|---|---|
| 0 | `0x03` (report ID) |
| 1 | Clutch (part 1) frequency, Hz, 1-255 (0 = off) |
| 2 | Brake (part 2) frequency, Hz |
| 3 | Throttle (part 3) frequency, Hz |
| 4-23 | Clutch: 10 x int16 little-endian samples |
| 24-43 | Brake: 10 x int16 little-endian samples |
| 44-63 | Throttle: 10 x int16 little-endian samples |

Byte map **[SimPro, firmware, hardware for the brake slot]**; the clutch/throttle names come from the part ids
**[inferred]**.

Sample value = **-200 x amplitude %** (100 % = -20000 = `E0 B1`; 35 % = -7000 = `A8 E4`). **[SimPro, hardware]**

Behaviour:

- **The frequency is exact.** No 0.35 scaling: wire 30 played 30.0 Hz, wire 90 played 90.7 Hz. **[hardware]**
  Internally the period is `8000 / f` ticks of the 8 kHz loop, rounded to whole ticks. **[firmware]**
- **Each sample is one rectangular pulse**, one per period (50 % duty), with that sample as its height. It is a
  per-period amplitude sequence, not audio-style PCM. The output has a strong third harmonic (272.6 Hz at 90 Hz).
  **[firmware, hardware]**
- **It stops by itself** after the 10 samples have played (10 periods) unless a new report arrives. One report with
  1 non-zero sample gave one ~25 ms pulse at 40 Hz; with 10 samples, ten 25 ms periods (250 ms), then silence.
  **[hardware]**
- A new report takes effect at the next period boundary and restarts at sample 0. Refreshing faster than one period
  (as SimPro Manager does) means only sample 0 is ever played. **[firmware]**
- **Frequency 0 stops** that pedal's channel at once. A slot left at zero in a report therefore stops that pedal; an
  all-zero report stops all three. **[firmware]**
- **It adds to `RunEffects`.** The two channels are separate in the firmware and play together: 30 Hz on `0x03` plus
  wire 90 on `RunEffects` produced both 30.0 and 31.5 Hz. **[firmware, hardware]**
- At the same amplitude (60 %) report `0x03` moved the pedal's sensor reading ~2.5 x more than `RunEffects`.
  **[hardware]**
- The pulse height is also scaled by an internal servo parameter and by a measured value from the control loop
  (position or force; not identified), so its strength may depend on how the pedal is being pressed. **[firmware]**
  **[inferred]** for the consequence.
- The USB-attached unit forwards every `0x03` report to the other pedal units over an internal bus, and each unit plays
  only its own slot. **[firmware]**; the multi-unit topology is **[inferred]**.

Example (brake 40 Hz at 35 %, as SimPro Manager sends for ABS; **[hardware]**):

```
03 00 28 00                      bytes 0-3: report 3, clutch 0 Hz, brake 40 Hz, throttle 0 Hz
00 x 20                          bytes 4-23: clutch samples
A8 E4 (x 10)                     bytes 24-43: brake samples, -7000 each
00 x 20                          bytes 44-63: throttle samples
```

## 8. Pedal feel: force curve and pedal configuration

### `ConfigCalibrPos2D` (msg `0x21` brake / `0x32` throttle, cat `0x03`, feature report)

Schema **[SimPro]**:

```
ConfigCalibrPos2D { target_id = 1; start_index = 2; items = 3 (repeated ConfigCalibrPos2DItem);
                    x_min_val = 4 (double); x_max_val = 5 (double); y_min_val = 6 (double); y_max_val = 7 (double);
                    session_id = 8; work_mode = 9 }
ConfigCalibrPos2DItem { pos_2d = 5 (Pos2D); posf_2d = 6 (PosF2D) }
PosF2D { x = 1 (double); y = 2 (double) }
```

Meaning **[hardware]** (from captures while the curve, maximum force and travel were edited in SimPro Manager):

| Field | Meaning |
|---|---|
| `items[].posf_2d` | **8 curve points** in percent: x = pedal position (% of the configured travel), y = force (% of maximum). The first point is (0, 0) and is sent as an empty `PosF2D`. |
| `x_max_val` | **Travel**, % of the full stroke (moving SimPro's travel slider changed only this field). SimPro Manager's preset data put the full stroke at 73.67 mm **[SimPro]**. |
| `y_max_val` | **Maximum force in kg** (the max-force slider changed only this field). |
| `target_id` | 2 brake, 3 throttle. |
| `y_min_val`, `work_mode` | Sent only in the throttle message (7.0 and 1). Meaning unknown. |
| `session_id` | Live session. |

- Point coordinates are float32 values widened to double (14.3 arrives as 14.300000190734863). **[hardware]**
- A curve message is 180 bytes, so it takes **4 reports**. **[hardware]**
- The firmware expands the points into a dense piecewise-linear table read by the 8 kHz loop; the loop uses both the
  curve value and its slope at the current position. **[firmware]**

Example, the first of four reports for the "Formula" brake preset (session 7) **[hardware]**:

```
80 1E 89 07 21 03 00 B4 04 01      session 7, msg 0x21, cat 0x03, length 180, fragment 1 of 4
08 02                              target_id = 2
1A 02 32 00                        point (0, 0): empty PosF2D
1A 14 32 12                        point: item (20 bytes) > posf_2d (18 bytes)
   09 00 00 00 A0 99 99 2C 40        x = 14.3
   11 00 00 00 00 00 00 39 40        y = 25.0
...                                (six more points, continued in fragments 2-4)
... 29 00 00 00 00 00 00 59 40     x_max_val = 100.0   (travel 100 %)
    39 9A 99 99 99 99 09 64 40     y_max_val = 160.3   (kg)
    40 07                          session_id = 7
```

That preset's points are (0,0) (14.3,25) (28.6,45) (42.9,62) (57.1,75) (71.4,85) (85.7,93) (100,100).

### `ActivePedalConfig` (msg `0x29`, cat `0x03`, feature report)

```
ActivePedalConfig { session_id = 1; damping = 2 (bool); damping_pressed = 3; damping_released = 4; friction = 5 (bool);
                    friction_strength = 6; front_stop = 7 (enum); back_stop = 8 (enum); target_id = 9;
                    limit_min = 10 (double); limit_max = 11 (double); friction_strength_rleased = 12 }
```

Example for the "Formula" brake **[hardware]**:

```
80 1E 89 07 29 03 00 19 01 01  08 07 18 32 20 32 30 32 38 01 40 01 48 02 59 00 00 00 00 00 00 59 40 60 32
session 7; damping_pressed 50, damping_released 50, friction_strength 50, front_stop 1, back_stop 1,
target_id 2, limit_max 100.0, field 12 = 50 (damping/friction booleans false, so omitted)
```

- `limit_max` stayed at 100.0 while maximum force was changed; SimPro Manager's force control is `y_max_val`, not
  `limit_max`. What `limit_max` does is unknown. **[hardware]**
- SimPro Manager always sends the whole configuration. Sending only some fields probably resets the rest to zero
  **[inferred, untested]**.
- The enum for the stops is named `unknown=0, relaxed=1, default=2, compact=3` in SimPro's schema **[SimPro]**, while
  SimPro's presets describe stop levels as 0 soft / 1 default / 2 firm **[SimPro]**. Which naming matches the pedal is
  unresolved.

### Writing the curve from a second program

- **The pedal honours curve messages from a second program while SimPro Manager owns the session.** Sending the
  "Formula" curve with `y_max_val` 30 kg made the brake instantly lighter. No hand-shake or exclusive access was
  needed. **[hardware]**
- **Rate:** re-sending the whole 4-report curve with a changing `y_max_val` felt smooth and immediate at 20, 60 and
  120 updates per second. 250/s was not tried. **[hardware]** An in-car test that wrote the curve only when the force
  changed by at least 0.25 kg ran at about 30 writes per second while braking without errors. **[hardware]**
- With the foot holding a constant force, changing `y_max_val` makes the pedal **move**: the travel stays fixed while
  the force needed to reach each position changes. This is how a force-domain "G-force" effect can be made.
  **[hardware]**
- The pedal does not report its settings back, and SimPro Manager does not read them. After a second program writes a
  curve, SimPro's display still shows its own value, and **any edit or preset change in SimPro Manager re-sends its
  whole bundle and overwrites the second program's curve** (and vice versa). A program that streams the curve should
  restore the original when it stops. **[hardware]**
- Whether a curve survives a power cycle of the pedal is unknown.

## 9. Input report `0x01` (sensor values)

- About 850-965 reports per second on interrupt IN `0x87`. **[hardware]**
- The descriptor declares three 12-bit axes (Rx, Ry, Rz) in bytes 1-6, then six 16-bit vendor channels in bytes 7-18.
  **[hardware, firmware]**
- **The declared axes are the game axes.** Bytes **3-4** (the second 12-bit axis, little-endian) carry the brake value
  the game reads: across a 6-minute iRacing drive it matched iRacing's `BrakeRaw` with correlation 1.000 (0-4022
  seen). It reads 0 with a resting foot because of the output mapping's minimum (e.g. 7 %), which is why earlier
  idle tests saw zeros there. Bytes 1-2 and 5-6 (clutch and throttle slots) stayed 0 on a brake-only setup.
  **[hardware]**
- Two vendor channels also move: bytes **9-10** and bytes **15-16** (little-endian). The bytes 15-16 channel responds
  most strongly to foot pressure and vibration and is probably the load cell. **[hardware]**
- Vibration from both channels shows up in these values, which makes them usable for measuring played frequencies.
  **[hardware]**

## 10. Firmware behaviour notes

- **Control loop [firmware]:** ~8 kHz. Each tick reads the pedal position, looks up the force curve and its slope,
  and computes a torque from a normalised force set-point (clamped 0.05-1.0). There is a 0.3 s soft start, a
  current limit that falls with pedal travel, and a temperature derating. There is no "move to position X mm"
  command: the loop is a force law over the measured position.
- **`RunEffects` synthesis [firmware]:** a phase accumulator at the (slewed) frequency drives a damped resonator whose
  output is a very small offset (hard-limited) added to the force target. A filter term rolls off the drive at low
  frequencies. Exact damping and filter constants are not settled.
- **Report `0x03` synthesis [firmware]:** rectangular pulses injected at a different point of the loop (section 7).
- **Strength scale [firmware]:** the `RunEffects` drive is multiplied by an internal gain for which no writer was
  found in the firmware. On hardware `RunEffects` clearly vibrates the pedal, so it is non-zero in practice
  **[hardware]**; its value is unknown.
- **Clamps [firmware]:** `RunEffects` amplitude 0-100, played frequency 0-600 Hz; report `0x03` frequency 1-255 Hz
  (one byte).

## 11. Notes for implementers

What the plugin in this repository does, and why **[hardware]** unless noted:

- Opens the HID interface with a 64-byte output report, reads `0x02` frames to track the session, and sends
  `RunEffects` as output reports with the session in the header and in `session_id`.
- Sends `frequency = desired Hz / 0.35` so the pedal plays the frequency SimHub shows. Profile 25 Hz goes out as 71.
- Uses `elapse_time_ms = 4000` so tones reach pitch in ~13 ms instead of SimPro's ~60 ms. **[firmware]** for the
  timing.
- Sends on every change from SimHub (about every 17 ms during effects) plus a keep-alive every 25 ms, a stop frame when
  an effect ends, and stops on shutdown. A crash cannot send the stop (see section 6).
- Offers both channels side by side: SimHub channels 0-2 go out as `RunEffects`, 3-5 as report `0x03`.
- Report `0x03` is the safer channel for unattended use because it stops by itself; it plays exact Hz but rectangular
  pulses. It is only felt while the pedal is pressed; with no foot on it nothing plays. Whether its strength also varies
  with foot force is not measured.

## 12. Open questions

1. Does `wave_type` really do nothing? The firmware never reads it; no hardware A/B test was done.
2. What scales `RunEffects` strength (the internal gain) and what are the internal parameter and measured value that
   scale report `0x03`? Does `0x03` get stronger with foot force?
3. Do report `0x03` patterns with varying samples feel as expected (for example a 10-period on/off pattern)? Only
   constant fills and single pulses were tested.
4. Clutch and throttle slots (parts 1 and 3) are untested on hardware for both channels.
5. Is msg `0x32` the throttle's pedal-feel curve or its output mapping? Notes disagree; captures show it as a linear
   8-point curve with `y_min_val` 7 and `work_mode` 1, sent even though the tested throttle was not a P-Active.
6. What do `y_min_val`, `work_mode`, `start_index`, `limit_min`/`limit_max` and `ActivePedalConfig` field 12 do?
7. Does the pedal keep curves and configuration across a power cycle, and does SimPro Manager re-send them on every
   reconnect? It sends them after its own start-up hand-shake; a USB re-enumeration test was inconclusive (see the
   warning above).
8. Behaviour with SimPro Manager closed: does the pedal accept frames on its old session, and does a home-made
   hand-shake work?
9. Does `RunEffects` sent as a feature report (instead of an output report) work?
10. What are interface 0 (WinUSB), the serial interface, feature reports `0x03` and `0xF1`, and messages `0x21`/cat
    `0x01`, `0x30`, `0x31` for?
11. The exact input report `0x01` layout (section 9).
