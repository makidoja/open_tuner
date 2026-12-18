# DATV-OT v1.9.8

## SDR receiver

- **LimeSDR and HackRF now work.** The radio libraries for the LimeSDR, RTL-SDR, Airspy, Airspy HF+, BladeRF and PlutoSDR now come with DATV-OT, so nothing else has to be installed for them. HackRF support is new (the HackRF needs the WinUSB driver; if it is not found, install it with Zadig).
- **On QO-100, the beacon is at the left of the SDR spectrum**: the spectrum starts at the beacon's left edge and the narrowband transponder runs to its right. Stations elsewhere are centred.

## Streams

- **PLAY works with nothing connected.** In STREAMS, choose a BATC stream (or type a URL) and press PLAY: DATV-OT starts the stream player and plays it, with the Streams window still open for the next one. No more choose, close, CONNECT, choose again.
- The Streams window follows the DATV-OT colour scheme and has the DATV-OT icon (so does Last heard).

## Fixed

- "Object reference not set to an instance of an object" when connecting an SDR or Winter Hill (UDP) with 2 receivers while Mute at startup was on.
- A connect that failed left the receiver half started (playing, but shown as not connected), so the next CONNECT failed with "port already in use". A failed connect is now undone.
- **Nothing left running after closing DATV-OT.** On exit the receiver is disconnected (the SDR is released) and DATV-OT ends completely; the SDR program ends with DATV-OT, even after a crash; and a hidden DATV-OT or SDR program left from an earlier session is ended at start.

## Installation

Run `DATV-OT-1.9.8-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
