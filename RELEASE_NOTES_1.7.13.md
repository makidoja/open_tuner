# OpenTuner M0CKE v1.7.13

## New

- **AUTO REC.** A new column in the QO-100 quick tune strip (next to ROTATE 30s). When a station locks on that receiver, recording starts on its own; each station gets its own file named with the date, time, receiver and callsign (for example `2026-12-11_15-49-03_RX1_G8KOE.ts`). When the station drops, the recording stops until the next one locks. Remembered per receiver; works with Auto Scan and Rotate.
- **Keep recording when a station drops.** In MEDIA SETTINGS (bottom left): a recording started with RECORD carries on through dropouts into one file, for example a whole BATC net, as in the original OpenTuner. Off by default. AUTO REC still makes one file per station.

## Installation

Run `OpenTuner-M0CKE-1.7.13-Setup.exe`. It installs over earlier versions and keeps your settings.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
