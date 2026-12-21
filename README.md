# P-Active for SimHub (community plugin)

A SimHub device plugin that plays SimHub's pedal haptic effects (ABS, wheel lock, wheel slip, kerbs, gear shifts and the
rest of SimHub's per-pedal effects) on the **Simagic P-Active** active pedal, the same way SimHub drives Simagic's HPR
haptic pedal reactors. The repo also documents the pedal's USB protocol, as far as it is understood.

> **Unofficial.** Not made, endorsed or supported by Simagic or by SimHub's author. It is built from protocol analysis,
> may be wrong in places, and has been tested on exactly one setup (below). Use at your own risk; if the pedal behaves
> oddly, disable the device in SimHub.

## Status

Tested only on this setup:

| | Version |
|---|---|
| SimHub | 9.13.11 |
| SimPro Manager | 3.2.6.14055 |
| P-Active firmware | V1.0.19.0 |
| Windows | 11 |
| Pedals | P-Active as **brake**; clutch and throttle were other pedals |

Other SimHub versions may fail to load the plugin: it uses SimHub's internal device classes, which can change between
SimHub releases. Reports from other setups are welcome (see [Contributing](#contributing)).

## What it does

- Adds a device **"Simagic P-Active Pedals (community)"** to SimHub's Devices tab, using SimHub's standard haptic-pedal
  page: per-pedal effects, gain, test button, correction curve, "block effects when not pressed".
- Plays each effect at the **frequency SimHub shows**. The pedal's firmware plays 0.35 times the frequency it is sent;
  the plugin compensates for that.
- Effects reach their pitch quickly (about 13 ms for a 50 Hz effect, against about 125 ms with SimPro Manager's own
  setting), and changes are sent as soon as SimHub makes them.
- An **Enabled** checkbox on each pedal (after "Trigger pressure level") says which pedals are P-Active pedals.
  By default only the brake is enabled. Pedals that are not ticked get nothing.
- **Two channels per pedal**, so each SimHub effect can be routed to either of the pedal's two vibration channels
  (tick "Brake (Tone)" or "Brake (Pulse)" in the effect's routing). The pedal plays both at the same time.
  - **Tone** ("Clutch/Brake/Throttle (Tone)"): the smooth "RunEffects" tone SimPro Manager uses for most effects. It
    barely touches the brake value the game reads (about 0.1 % ripple measured). Needs SimPro Manager's session.
    These keep SimHub's usual channel numbers, so existing profiles play on Tone unchanged.
  - **Pulse** ("... (Pulse)"): the pedal's pulse channel (HID report `0x03`, the one SimPro Manager uses for ABS). It
    plays the exact frequency as sharp pulses and is felt more strongly, and it stops by itself within 10 periods if
    SimHub stops sending. **But the pulses push on the load cell:** while one plays, the brake value the game reads
    jumps by about 10 % from one frame to the next (measured in iRacing at 35-50 %; SimPro Manager's own ABS effect
    does the same). Route only what you want there (for example ABS), at low gain.
  - **Pulse only plays while the pedal is pressed.** With no foot on it, the pedal ignores Pulse (SimHub's Test button
    included: press the pedal, then click Test). That suits braking cues (ABS, lock, threshold) and rules Pulse out for
    kerbs, impacts or road texture, which you also want when you are off the brake. Measured with the brake held at
    about 20 % (30 Hz): Pulse 20 % gives about 8x the vibration of Tone at 100 %, with about 1.2 % ripple in the brake
    value; Pulse 100 % about 50x, with about 7 % ripple.
  - Nothing is routed to Pulse until you tick it: new effects start on the Tone channels only. The Enabled tick is per
    pedal and lives on its Tone channel's page.
  - The device page's "Inverted" option is not available (it assumes three channels).

It does not change the pedal's force, travel or curve: those stay in SimPro Manager.

## Requirements

- SimHub (see [Status](#status) for the tested version).
- **SimPro Manager running.** The pedal's firmware only accepts effects that carry the session number SimPro Manager
  negotiates with it. The plugin reads that number from the pedal's own messages and sends on the same session, so it
  sends nothing until SimPro Manager has connected. (Running without SimPro Manager, with the plugin doing the
  handshake itself, is not implemented or tested.)
- In SimPro Manager, **turn the P-Active's own effects off**, so SimPro and SimHub don't both send effects to the pedal.

## Install

1. Download `PActiveSimHub.dll` from the [Releases](../../releases) page. Optionally check it against
   `PActiveSimHub.dll.sha256`:
   `(Get-FileHash .\PActiveSimHub.dll -Algorithm SHA256).Hash`.
2. Unblock it: right-click > Properties > tick **Unblock** > OK, or in PowerShell `Unblock-File .\PActiveSimHub.dll`.
   Windows marks downloaded DLLs, and .NET may refuse to load a marked DLL.
3. **Exit SimHub** from its tray icon (right-click > Exit). Don't kill it in Task Manager: SimHub saves device settings
   on exit, and killing it loses recent changes.
4. Copy the DLL into your SimHub folder (by default `C:\Program Files (x86)\SimHub`; Windows asks for administrator
   permission).
5. Start SimHub. In **Devices**, add or enable **Simagic P-Active Pedals (community)**.
6. On the device page, check that only your P-Active pedals have **Enabled** ticked, and press **Test** on one of
   them. You should feel a buzz.

To uninstall, exit SimHub and delete `PActiveSimHub.dll` from the SimHub folder.

## Tips

- Frequencies: the P-Active can play roughly 5-200 Hz. Effects tuned for other pedals may feel different, so try a few
  values with the Test button.
- Leave **Block effects when not pressed** off, or use it with an **external axis**. The plugin does not yet decode
  the pedal position from the P-Active's own reports, so the "native" axis reads 0 and would block everything.
- **Wheels Lock effect weak or silent?** In the effect's settings, choose **Use lock only** instead of **Use lock and
  slip**. Lock only checks whether a wheel turns too slowly for your speed; lock and slip usually relies on the game's
  general tyre-slip data, which varies between games. This is a SimHub setting, not part of this plugin. It is greyed
  out for games that don't report wheel rotation, such as iRacing. A lower **Lock Sensibility** makes the effect start
  later, closer to a fully locked wheel.
- Problems: SimHub's log (`Logs\SimHub.txt` in the SimHub folder) has the plugin's lines, prefixed `[P-Active]`:
  when it opened the pedal, which session it uses, and any errors.

## Documentation

- [docs/protocol.md](docs/protocol.md): the P-Active's USB protocol and how the firmware interprets it.
- [docs/simpro.md](docs/simpro.md): how SimPro Manager uses that protocol (session handshake, in-game effects, curve
  messages).
- [BUILDING.md](BUILDING.md): building from source, tests, CI and releases.

## How it works, briefly

SimHub's built-in haptic-pedal device works out a gain and frequency per pedal from the game telemetry many times a
second. This plugin registers a device that reuses SimHub's own HPR pedal page and settings, and replaces only the
output, and exposes six channels instead of three. Tone channels go to the pedal as "RunEffects" messages (a small
protobuf payload in a 64-byte HID report), tagged with SimPro Manager's current session. Pulse channels go in a raw
64-byte HID report `0x03` (frequency and amplitude for each pedal). Details in [docs/protocol.md](docs/protocol.md).

## Contributing

Issues and pull requests are welcome, especially results from other SimHub, SimPro or firmware versions, or from P-Active
clutch/throttle setups. Please include your versions and the `[P-Active]` lines from SimHub's log.
For code changes, see [Contributing a change](BUILDING.md#contributing-a-change) in BUILDING.md.
