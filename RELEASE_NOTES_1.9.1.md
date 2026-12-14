# DATV-OT v1.9.1

Windows and Linux are both version 1.9.1.

## Fixed

- **"Not Responding" fixed.** When a receiver's buffer was emptied in the middle of a read (on a retune, for example), the MPV player's reader could loop for ever. It wrote "Failing to dequeue" to the log on every pass, filled a 1 GB log and froze the window. The MPV and FFmpeg players and the UDP stream output now read the same safe way the VLC player already did.
- **The log no longer stops.** It starts a new file every 50 MB. Before, at 1 GB it stopped for the rest of the day.

## SDR spectrum

- **Steady stations.** The SDR spectrum is averaged over about a second, and each station keeps its box from one frame to the next instead of jumping about.
- **Correct widths.** A station's width is measured from its typical level, not from its highest point. A weak 500 kS station with a spike on top had shown as 33 kS. A box appears once a station stands 4 dB or more above the noise.
- **Uses the full height.** The trace is scaled so the noise sits near the bottom and the strongest station near the top.
- **Linux shows as much as Windows.** On Linux the SDRplay now runs at 10 MS/s, as on Windows, so about 9 MHz is shown: 10491–10499 MHz on QO-100 at once. The 1500 kS beacon gets a wider channel on both.

## SDR settings (Windows)

- The Radio and Receivers lists use the dark style, and the fields line up in one column.

## Credits

The SDR receiver is based on OnAir by Kristijonas Adomaitis - https://on-air.dev
OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
The SDR drivers come from SDR-Tiouner by HB9IIU.

## Installation

Run `DATV-OT-1.9.1-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
