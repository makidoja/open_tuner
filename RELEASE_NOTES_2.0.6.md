# DATV-OT v2.0.6 — SDR tools, audio follows, scan groups, bigger pictures

## Receivers

- **INFO** in each receiver's header (1, 2 and 4 receivers): hide that receiver's info panel (tabs and tune box) and the picture fills the space under its header, with the top bar and spectrum still there. Each receiver on its own, remembered.
- **AUDIO FOLLOWS** (5-8 receivers, on the top tab row, on by default): clicking a tile's header gives that receiver the sound and mutes the others.

## Auto Scan

- **SCAN FOR** column: each receiver scans for ALL signals, WIDE ones (1 MS and above) or NARROW ones (500 kS and below), click to change, remembered. Auto Scan and Rotate both use it, so e.g. E-H can take the wide stations while A-D take the narrow ones. Receivers still never pick a station another receiver has.

## SDR

- **LNB error and RESET** by the spectrum buttons, e.g. "LNB −260 kHz (beacon)": what the SDR has measured, and RESET to measure it again from the QO-100 beacon.
- **"SDR: PC TOO SLOW"** on the SDR's receivers when it loses samples (this PC is not keeping up: try fewer SDR receivers), instead of them silently failing.
- The SDR receiver now runs above normal priority, so a busy PC stutters a picture rather than losing the SDR.

## Streams

- **PLAY connects**: with Network streams chosen and nothing connected, PLAY in the stream browser (STREAMS or SOURCE SETTINGS) connects, plays in the chosen window and closes the browser. No more close, CONNECT, STREAMS, PLAY again.

## Installation

Run `DATV-OT-2.0.6-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
