# How SimPro Manager drives the P-Active (community notes)

This document describes how Simagic's own app, SimPro Manager, uses the P-Active protocol: what it sends at start-up,
how it plays haptic effects in games, and how it sends the pedal-feel settings. The byte-level protocol is in
[protocol.md](protocol.md).

> **Unofficial community work.** Not affiliated with, endorsed or supported by Simagic. Based on USB captures, tests on
> one pedal and static analysis of SimPro Manager. It may be wrong, and it can change with any SimPro Manager update.

**Versions examined:** SimPro Manager 3.2.6.14055, P-Active firmware V1.0.19.0. Games observed: iRacing only. The
P-Active was the brake; clutch and throttle were other pedals.

Evidence tags (same as protocol.md): **[hardware]** = seen on the wire or felt on the pedal; **[firmware]** = static
analysis of the pedal firmware; **[SimPro]** = static analysis of SimPro Manager; **[inferred]** = reasoned, not shown.

## 1. Overview

- SimPro Manager owns the pedal's session: it does the connect hand-shake, answers heartbeats, and sends the
  pedal-feel settings and haptic effects. **[hardware]**
- Its effect engine has **two output channels per pedal** **[SimPro, hardware]**:
  - a **pulse channel**, sent as protobuf `RunEffects` on output report `0x80` (gear shift, wheel lock, wheel spin,
    clutch bite, engine RPM);
  - a **continuous channel**, sent as raw output report `0x03` (ABS, traction control, "Force Feedback Blending").
- It does not hold the HID interface exclusively, so other programs can send to the pedal at the same time.
  **[hardware]**

## 2. Start-up and steady state

Observed when SimPro Manager starts with the pedal already powered **[hardware]**:

1. Broadcast `ConnAck{session 255}` with header session byte `0xFF`. SimPro Manager appears to send this feature
   report to other Simagic HID devices too: its log fills with "error 87" failures for this frame at about 15 per
   second **[hardware]**, most likely from a device without report `0x80` such as an HPR reactor **[inferred]**.
2. The pedal replies with its identity (`ConnReq`); SimPro Manager assigns a session with `ConnAck{session N}`.
3. **Settings burst**, about 0.6 s, every message sent 2-4 times, all as feature reports: brake curve
   (`0x21`), `ActivePedalConfig` (`0x29`), throttle curve (`0x32`). See section 5.
4. About 3 s later one `RunEffects{part_id 2, amplitude -1, elapse 400}`; it looks like a reset of the tone
   generator **[inferred]**.
5. After that, nothing periodic except the connection exchange: the pedal sends `ConnReq` and `DeviceHeartBeatReq`
   each about every 2 s (offset by ~1 s) and SimPro Manager answers each, so roughly one exchange per second.

Settings are not streamed: they are sent at start-up and when something changes in the UI, so they rarely collide with
another program's traffic. **[hardware]**

## 3. Haptic effects in games

### Send cadence

| | Pulse channel (`RunEffects`) | Continuous channel (report `0x03`) |
|---|---|---|
| Rate while on | every ~6 ms (~170 Hz) **[hardware]**; the sender loop sleeps 3 ms per pass **[SimPro]** | same, ~6 ms **[hardware]** |
| Frames per message | one pedal (`part_id`), one `HapticsPb` | one 64-byte report; only the active pedal's slot is filled |
| `elapse_time_ms` | always 400 in game **[hardware]** (a frequency slew rate on the pedal, not a duration; see protocol.md) | n/a |
| End of effect | one frame with frequency omitted (0), last amplitude **[hardware]** | one all-zero report per on-to-off transition **[hardware, SimPro]** |
| While no effect | nothing **[hardware]** | nothing **[hardware]** |

- The report `0x03` samples are always a constant fill of `-200 x amplitude %`; SimPro Manager never uses the ten
  samples as a pattern. Because it refreshes faster than one period, only the first sample is ever played.
  **[SimPro, firmware]**
- Within one pass only the selected pedal of a device gets values, so in this version SimPro Manager does not play
  effects on two pedals of one device at the same time **[SimPro]**.

### Frequency scaling

SimPro Manager multiplies some preset frequencies by 3 before sending; the pedal then plays 0.35 x the `RunEffects`
wire value; report `0x03` plays the exact value. The net result **[SimPro; hardware where marked]**:

| Effect | Channel | Wire value | Played on the pedal |
|---|---|---|---|
| ABS | `0x03` | preset Hz **[hardware]** | preset Hz **[hardware]** |
| Traction control | `0x03` | preset Hz | preset Hz |
| Gear shift, neutral, clutch bite | `RunEffects` | 3 x preset Hz **[hardware for gear]** | ~1.05 x preset Hz |
| Engine RPM | `RunEffects` | from preset min up to 3 x preset max | from ~0.35 x min up to ~1.05 x max |
| Wheel lock, wheel spin | `RunEffects` | preset Hz (no x3) **[hardware for lock]** | **~0.35 x preset Hz** (preset 67 plays ~23 Hz) |

So a wheel-lock preset of 49-67 Hz is felt at roughly 17-23 Hz in game. **[hardware]** for the 0.35 factor.

### What triggers each effect

All **[SimPro]** unless marked. "Fade with brake" multiplies amplitude by the brake input percentage when enabled.

| Effect | Trigger | Output |
|---|---|---|
| ABS | The game's ABS-active flag. | Fixed frequency and strength, continuous while the flag is set. In iRacing it follows `BrakeABSactive` **[hardware]**. |
| Traction control | The game's TC-active flag. | Fixed frequency and strength, continuous. |
| Force Feedback Blending | The 60-100 Hz content of the steering wheel's force feedback, analysed by SimPro's own FFB driver for Simagic wheelbases; only while TC is idle; passes only above the configured frequency threshold. | Continuous; strength from the FFB signal, capped at the set strength. |
| Wheel lock | Only while ABS is **not** active and brake > 4 %. iRacing: brake >= 50 % (no lock detection at all). Other games: any wheel slower than 0.8 x the mean of the four wheel speeds, with the mean above 5. | Between the preset min and max; see below. |
| Wheel spin | iRacing: a wheel-slip-derived value > 50. Other games: any wheel slower than 0.81 x the mean wheel speed. Off while TC is active. | Same maths as wheel lock. |
| Gear shift | Any gear change; a separate "neutral" pulse when the new gear is neutral. | 3 x frequency, set strength, for the set duration. |
| Engine RPM | RPM inside the configured start-end window. | Frequency and amplitude interpolated, optional x throttle %. |
| Clutch bite | Clutch input inside the configured threshold window. | 3 x frequency, set strength, continuous. |

**Priority on the pulse channel:** gear shift blocks everything else; wheel lock comes next, then wheel spin; RPM and
clutch bite are lowest. **[SimPro]** Observed: every downshift under braking replaced the lock tone with a ~0.1 s gear
pulse, after which lock resumed within ~10 ms. **[hardware]**

**Wheel-lock output (all games) [SimPro]:** the set Sensitivity saturates at 20 (any value >= 20 gives full output) and
does not change detection; the result is then scaled down by a speed fade of `1 - mean wheel speed (km/h) / 200` and
clamped to the preset range. In titles other than iRacing, this pins the output level at the preset's **minimum** at racing speeds, and seems to me like a SimPro bug that prevents significantly-felt feedback

**Wheel speeds per game [SimPro]:** SimPro Manager derives wheel speeds from each game's own data; the quality varies
by title (one title uses a fixed tyre radius for every car, and in one, apparently AC EVO, the speeds are hard-coded
to zero so wheel lock never has the opportunity fire).

### iRacing, as observed via USB packet captures and iRacing telemetry recording [hardware]

- **Wheel lock = "brake held hard".** It came on whenever the brake passed roughly 50-65 % (sometimes later) and ran
  through each braking zone, from 180 km/h down to 14 km/h. iRacing's live data has no per-wheel speeds, so SimPro
  Manager cannot tell a locked wheel from threshold braking.
- **Always at the top of the preset range** (67 Hz wire / 78 % in the test preset) at every speed. The likely reason
  is that the speed fade uses the mean wheel speed, which SimPro Manager reads as 0 in iRacing **[SimPro, inferred]**.
- **Lock stops the moment iRacing's ABS flag comes on**, and ABS then plays on report `0x03` at the preset value
  (40 Hz / 35 % in the test preset).
- **Gear shift:** 90 Hz wire (3 x 30) at 20 % for ~0.1 s on every up- and downshift.
- On a car without ABS no report `0x03` frames were sent at all.

## 4. The effect "Test" button vs in-game

The wave icon next to each effect starts a test thread that sends `RunEffects` about every 24 ms **[hardware]**:

- **Ranged effects** (wheel lock, wheel spin, RPM): the wire frequency steps +1 per tick from the preset minimum up to
  **3 x the preset maximum**, then wraps; amplitude is interpolated between the preset min and max. `elapse` 400.
  Captured: a 49-67 Hz lock preset swept the wire value 49 to 201 with amplitude 60 to 78, 152 steps in 3.9 s,
  repeating until stopped. **[hardware, SimPro]**
- **Fixed effects** (ABS, TC): amplitude = strength, wire frequency = 3 x value displayed **[SimPro]**. SimPro Manager also has
  a test path that fills report `0x03` from the preset for some effect types **[SimPro]**; which path the ABS test
  uses on the wire was not captured.
- **Gear:** `elapse` = 1100 - 10 x Duration. **[SimPro]**
- **Stop:** one frame with frequency 0, the last amplitude, `elapse` 1000. **[hardware, SimPro]**

**Consequence:** the Test is not a preview of in-game feel. The brake-lock test sweeps ~17-70 Hz on the pedal, while in game
the same preset plays a steady ~23 Hz (iRacing) or sits at the preset minimum (other games, at speed). **[hardware]**
for the 0.35 factor and the in-game values; **[inferred]** for the comparison.

## 5. Pedal feel: preset and curve messages

What the SimPro Manager UI controls map to **[hardware]** unless marked:

| UI control | Message and field |
|---|---|
| Pedal Feel curve points | `ConfigCalibrPos2D` (`0x21`, brake) `items`: 8 points in %, first (0, 0) |
| Travel | `x_max_val` (% of full stroke) |
| Maximum force | `y_max_val` (kg), e.g. 160.3 kg for the "Formula" preset |
| Damping (pressed/released), friction, end stops | `ActivePedalConfig` (`0x29`) |
| (none seen in the UI) | `ActivePedalConfig.limit_max` stays 100.0 |

When the settings are sent:

- At start-up after the hand-shake (section 2).
- On **every** edit or preset change: SimPro Manager sends the whole bundle, brake curve, then `ActivePedalConfig`,
  then throttle curve, each message **twice**, about 16 ms between reports (median); one bundle takes ~230 ms.
  Moving a curve point changes only the points; the max-force slider changes only `y_max_val`; the travel slider only
  `x_max_val`. **[hardware]**
- SimPro Manager never reads settings back from the pedal. Changing values directly with custom USB packets results in no visible SimPro Manager change **[hardware]**

Preset notes **[SimPro]**:

- The official P-Active presets in this version set travel to 100 % on every pedal, so applying one resets a shorter
  travel. Keep a shorter travel in your own preset.
- The official presets map the brake to **pressure** output, so a pedal that moves under a constant foot force (for
  example from a second program changing `y_max_val`) does not change the game's brake input.
- In the end-stop settings the "Before End Stop" control edits the `back_stop` value and "After End Stop" edits
  `front_stop`: the labels look swapped relative to the field names.

## 6. Practical consequences for third-party software

- **SimPro Manager needs to remain running.** It owns the session; a second program reads the session byte from the pedal's
  `0x02` frames and sends on it. That works while SimPro Manager runs **[hardware]**. Running without it (own
  hand-shake, or relying on the pedal's old session) is untested, and third-party software would need to implement the initial handshake and keep-alive
- **SimPro Manager cannot be asked to step aside.** Its local control interface has an "external control" switch that
  SimHub uses for Simagic's HPR haptic reactors, but the P-Active is not on its list. **[SimPro]**
- **Turn off the P-Active's effects in SimPro Manager** before another program sends haptics. With effects off, its
  haptic sender only sends while a value is non-zero, so it stays silent **[SimPro]**; captures with SimPro Manager
  idle showed no haptic frames from it **[hardware]**. Otherwise:
  - its `RunEffects` and yours replace each other on the same pedal's tone generator every few milliseconds
    **[inferred]**;
  - its report `0x03` effects (ABS, TC) **add** to your `RunEffects` rather than replacing them **[firmware, hardware]**.
- A per-pedal split (for example SimPro Manager on one pedal, another program on another) should work, because each
  `RunEffects` names one pedal and report `0x03` has one slot per pedal **[inferred, untested]**. Note that SimPro
  Manager's report `0x03` frames carry zeros for the other pedals' slots, which stops any report-`0x03` vibration a
  second program plays on those pedals **[firmware, inferred]**.
- **Matching SimPro's feel:** to reproduce what SimPro Manager plays, account for its x3 and the pedal's x0.35 (table
  in section 3). For example, SimPro's in-game wheel lock at a 67 Hz preset is ~23 Hz on the pedal.
- **Force curve:** a second program's curve is applied instantly and can be updated at up to at least 120 Hz
  **[hardware]**. Any curve edit or preset change in SimPro Manager overwrites it, and SimPro's display will not show
  the second program's value. Restore SimPro's values when you stop (re-sending them yourself, or nudging the setting
  in SimPro Manager so it re-sends its bundle). **[hardware]**
- **Elapse:** SimPro Manager's 400 means a tone needs ~60 ms to reach a 23 Hz pitch. A higher value gives a crisper
  onset. **[firmware]**
