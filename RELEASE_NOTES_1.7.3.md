# OpenTuner M0CKE v1.7.3 — connect fix, speaker mute

## Fixes

- **"OpenTuner could not initialise the selected receiver source — Invoke or BeginInvoke cannot be called…"** (1.7.2): when the new PicoTuner check had something to tell you (a corrected base port or address), showing that message made the whole connect fail. The message is now shown properly and the connection goes ahead.
- **No PicoTuner reset on DISCONNECT.** In WinterHill mode a reset also reset the unit's control port, so the next connect couldn't reach it. Disconnecting now leaves the PicoTuner as it is, and CONNECT is available again straight away (no WAITING / RESETTING). A deliberate reset is still available from the PicoTuner (WH) Broadcast Listener.

## New

- **Mute with the speaker icon**: click the speaker in a receiver's header to mute / unmute. Muted, it turns red with a line through it. The MUTE button has gone, giving the volume slider more room.

## Installation

Run `OpenTuner-M0CKE-1.7.3-Setup.exe`. It installs over earlier versions and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
