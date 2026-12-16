# DATV-OT v1.9.4

Windows and Linux are both version 1.9.4.

## SDR

- **Idle SDR receivers rest.** An SDR receiver that finds no picture for 12 s now pauses, then searches again: after 5 s, then 10 s, then every 20 s. A searching receiver uses most of a CPU core, so receivers left on empty channels no longer load the PC. Tuning a receiver starts a search straight away, and a station that appears on its frequency is found within about 20 s.
- **The beacon in the SDR spectrum.** QO-100's beacon sits at the low edge of the SDR's capture, where the SDR's own filter cuts part of it, so it had shown as about 1000 kS at 10491.7. It is now shown, and tuned on a click, as 10491.5 MHz and 1500 kS.

The SDR receiver is based on OnAir by Kristijonas Adomaitis - https://on-air.dev
OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md

## Installation

Run `DATV-OT-1.9.4-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
