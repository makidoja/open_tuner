# DATV-OT v1.9.7

## New

- **Last heard and MER history** (after DH1RK's OpenReceiver). Click **HEARD** beside the spectrum's QO-100 / SDR switch, or click a receiver's MER reading. The window shows each receiver's MER over the last 10 minutes in its own colour, and a list of the stations received: callsign, frequency, symbol rate, receiver, best MER, and when each was first and last heard. The list is kept between sessions (up to 300 stations); CLEAR LIST empties it.
- **Keys over a video** (after DH1RK's OpenReceiver). With the mouse over a receiver's video: **B** big (full screen), **R** retune, **U** UDP stream on/off, **S** snapshot. They also work in full screen.
- **Volume in dB.** The volume slider now follows the ear: equal steps sound equal, over a 40 dB range, and the same in VLC, MPV and FFmpeg. The volume bar on the video uses its full height, in green segments.
- **SDR overload warning.** When the SDR's input reaches full scale even at its lowest gain, the hardware label shows **SDR · OVERLOAD** in amber: add an attenuator (about 10 dB).

## Fixed

- The SDR spectrum now starts at 10490.2 MHz, so the beacon is always at its left.
- Switching from a 4-receiver source (PicoTuner) to a 2-receiver one (SDRplay) before connecting now lays the receiver information panels out properly.

## Installation

Run `DATV-OT-1.9.7-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
