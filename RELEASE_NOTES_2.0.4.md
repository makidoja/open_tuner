# DATV-OT v2.0.4 — SDR LNB fix, receiver colours

## SDR

- **LNB frequency error fixed.** When two SDR receivers locked at the same moment, both added their offset to the saved LNB error (one user's went from -239 to +766 kHz in a tenth of a second), and the SDR spectrum and tuning were then a long way from the QO-100 spectrum. Each receiver now works the error out from where its own channel was placed, only from a real lock (MER 2 dB or more), and never beyond ±600 kHz; a larger saved value is reset to 0 at start.
- **Measured from the QO-100 beacon.** The SDR now finds the beacon (1.5 MS at 10491.500 MHz) in its spectrum and corrects the LNB error from its edges, so the SDR spectrum, the BATC spectrum and click-tune agree without waiting for a lock. Look for "LNB error now ... (from the QO-100 beacon ...)" in the log.

## Receivers

- **● A to ● H**: each receiver's header shows its coloured dot and letter in every layout (no "RX"), as the tiles.
- **OK / TS err** sits in the receiver's header (at the right; on tiles at the end of the data line), never on the picture, in every layout. It now shows in 1 and 2 receiver layouts too.
- **Tiles**: the receiver chosen for SIGNAL / INFO has a frame round its tile in its colour, and the volume slider no longer covers the start of the data line.

## BATC Chat

- **Report buttons** show ● A to ● H with the dot and letter in the receiver's colour.
- **Top bar**: AUTO LOG ON and STAY ON TOP are latching buttons (green when on); STAY ON TOP, SETTINGS and a CONNECTED box like the main window's are at the right.

## Installation

Run `DATV-OT-2.0.4-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
