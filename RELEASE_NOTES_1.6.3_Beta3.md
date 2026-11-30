# OpenTuner M0CKE v1.6.3 Beta 3 — band plan on the spectrum, sticky mute (testing)

**This is a beta for testing.** The latest stable release is v1.6.2. It includes everything in v1.6.3 Beta and Beta 2 (Longmynd status in the modern UI, 4K video fix, send the TS to this PC).

## QO-100 band plan on the spectrum

- A coloured strip along the bottom of the BATC wideband spectrum shows the **Beacon**, **Wide & Narrow DATV** (1 MS – 500 kS) and **Narrow DATV** (333 kS and below) sections, with dashed lines through the trace at each edge.

## Mute and volume stay as you left them

- Previously every receiver was un-muted each time you connected. Now each receiver starts muted or unmuted, at the volume it had when you closed OpenTuner.
- New option in **MEDIA SETTINGS**: **Remember mute and volume per receiver** (on by default). Turn it off to use **Mute at Startup** instead.
- Fixed: a receiver could re-mute or un-mute itself when its video restarted, so the MUTE button and the sound disagreed.

## Installation

Run `OpenTuner-M0CKE-1.6.3-Beta3-Setup.exe` on Windows. It installs over v1.6.2 or an earlier 1.6.3 beta and keeps your settings. To go back, install v1.6.2 again.

**73 de M0CKE**
