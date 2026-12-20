# DATV-OT v2.0.0 — up to 8 receivers

## Up to 8 receivers

- **Two PicoTuners plus a third unit**: in SOURCE SETTINGS (PicoTuner Ethernet mode), the new **Receivers 5-8** section adds a **BATC Winter Hill** on the network (4 receivers) or the **SDR on this PC** (1-4 receivers) as RX E-H. Give it its own UDP base port, 100 or more from the PicoTuners' (e.g. 10100). Each unit keeps its own address, ports and status.
- **Tiles**: with 5-8 receivers, four to a row. Each tile has the RX letter in its colour, mute, volume, RECORD, SNAPSHOT, lock, callsign and full screen, and a data line: MER, margin, frequency, symbol rate, MODCOD and codecs.
- **Tabs on the top panel**: SPECTRUM (click-tune), **SIGNAL** (tuner data and the signal meters side by side) and **INFO** (Current, TS info and PIDs) for the receiver you choose by clicking its tile's header, with its callsign large in the receiver's colour.
- **Auto scan, rotate and auto record** for RX1-RX8, with new colours for RX 5-8 (cyan, pink, blue, white) on the spectrum, the strip and HEARD.
- **Streams in any window A-H**, **BATC Chat signal reports** for RX E-H, **FULL SCREEN** shows all 8, and **Shift+R** over a video starts or stops recording.

Thanks to Rudy DH1RK: several ideas here come from his OpenReceiver.

## Also new

- **Stream state on each video**: **OK** in green while the stream is clean, **TS err** and the count in amber for 10 s after new TS errors.
- **Shorter signal reports**: `{CODEC}` gives "H.265/AAC" instead of the decoder's long name; `{VCODEC}` and `{ACODEC}` give each on its own.
- **Media settings**: one player for all receivers, or a player (and own window) for each of A-H.
- **SDR spectrum** works when the SDR is receivers 5-8.

## Installation

Run `DATV-OT-2.0.0-Setup.exe`. It installs over earlier versions and keeps your settings (receiver settings saved for 4 receivers are carried over to all 8).

Linux: 2.0.0 for Linux follows.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
