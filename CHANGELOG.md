# Changelog

## v0.3.0 (2026-12-21)

- **Tone and Pulse channels per pedal, chosen per effect.** The device now has six channels instead of three. In each
  effect's routing, tick "Brake (Tone)", "Brake (Pulse)" or both; the pedal can play the two at the same time.
  - **Tone** (RunEffects) is smooth and barely affects the brake value the game reads.
  - **Pulse** (HID report `0x03`) is much stronger, but makes that brake value ripple while it plays (about 1 % at 20 %
    gain, 7 % at 100 %). It only plays while the pedal is pressed, so it suits braking cues such as ABS, at low gain.
- **Upgrading from v0.2.0:** the per-pedal **Output** choice is gone, replaced by this routing. If you had set a pedal to
  Pulse, its effects play on **Tone** after the upgrade: tick the Pulse channel on the effects you want there, and
  lower their gain. Otherwise your profiles play as before.
- New effects start on all Tone channels and no Pulse channel.
- The device page's "Inverted" option is gone (it assumes three channels).
- README: what Pulse needs and how strong it is, and a tip for SimHub's Wheels Lock effect ("Use lock only").

## v0.2.0 (2026-12-10)

- Per-pedal **Output** choice: **Tone** (default; RunEffects, the v0.1.0 behaviour) or **Pulse** (HID report `0x03`:
  exact Hz, felt more strongly, stops by itself, no SimPro session needed, but it makes the brake value the game reads
  jump ~10 % per frame while it plays). Saved as `PActiveOutput`; settings from v0.1.0 load as Tone.

## v0.1.0 (2026-12-09)

First public version.

- SimHub device "Simagic P-Active Pedals (community)": plays SimHub's per-pedal haptic effects (the same effects
  SimHub uses for Simagic's HPR pedal reactors) on the P-Active pedal.
- Frequencies play at the value SimHub shows (the firmware's 0.35 scale is compensated).
- Effects reach their pitch quickly (about 13 ms for a 50 Hz effect) and are sent as soon as SimHub changes them.
- "Enabled" checkbox per pedal on the device page; default: brake only.
