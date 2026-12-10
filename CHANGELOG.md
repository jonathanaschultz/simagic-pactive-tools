# Changelog

## Unreleased

- Per-pedal **Output** choice: **Tone** (default; RunEffects, the v0.1.0 behaviour) or **Pulse** (HID report `0x03`:
  exact Hz, felt more strongly, stops by itself, no SimPro session needed, but it makes the brake value the game reads
  jump ~10 % per frame while it plays). Saved as `PActiveOutput`; settings from v0.1.0 load as Tone.

## Unreleased (planned v0.1.0)

First public version.

- SimHub device "Simagic P-Active Pedals (community)": plays SimHub's per-pedal haptic effects (the same effects
  SimHub uses for Simagic's HPR pedal reactors) on the P-Active pedal.
- Frequencies play at the value SimHub shows (the firmware's 0.35 scale is compensated).
- Effects reach their pitch quickly (about 13 ms for a 50 Hz effect) and are sent as soon as SimHub changes them.
- "Enabled" checkbox per pedal on the device page; default: brake only.
