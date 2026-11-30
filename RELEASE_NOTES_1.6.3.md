# OpenTuner M0CKE v1.6.3 — Longmynd, Winter Hill TS, band plan, sticky settings

Everything tested in v1.6.3 Beta, Beta 2 and Beta 3, plus fixes from testers' reports.

## Longmynd in the modern window

- Lock, service name and D margin in the receiver header; frequency, MER and margin on **Current**; TS bitrate, null packets and codecs on **TS Info**; RF level, BER and LDPC errors on **Tuner Data**.
- **Signal** tab: lock LEDs, D margin, MER, RF power and the live constellation (WebSocket). Over MQTT, Longmynd does not send AGC, constellation or MODCOD, so those are not available there.
- The window can be made smaller: the minimum now follows the number of receivers shown.

## Winter Hill / PicoTuner over IP

- **SOURCE SETTINGS ▼ → Send RX A (B, C, D) TS to this PC**, **Send all receivers' TS to this PC**, and **This PC's address for the TS** when the PC has several network addresses (remembered).
- TS Info shows **TS → x.x.x.x (not here)** when a stream is going to another PC.
- **BATC Winter Hill over WebSocket: the Signal tab now shows** lock, MER, margin and stream details (previously empty). The Winter Hill does not send RF level, lock-detector levels or the constellation in this mode.
- The log now records exactly what happens when the TS is moved to this PC.

## Spectrum and controls

- **QO-100 band plan** along the bottom of the BATC spectrum: Beacon, Wide & Narrow DATV (1 MS – 500 kS) and Narrow DATV (333 kS and below).
- **The QO-100 spectrum stays on** if you leave it on when closing OpenTuner.
- **Mute and volume per receiver are remembered** (MEDIA SETTINGS → *Remember mute and volume per receiver*, on by default).
- **CONNECT glows** while a receiver is ready but not connected, so it is obvious it still needs pressing.

## Fixes

- Video filled only the top-left quarter of each panel on 3840 × 2160 screens at 200%.
- BATC chat: your chat name now keeps its capitalisation (it was saved in capitals). If yours was changed, set it once more.
- A receiver could re-mute or un-mute itself when its video restarted.

## Installation

Run `OpenTuner-M0CKE-1.6.3-Setup.exe` on Windows. It installs over v1.6.2 or any 1.6.3 beta and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

**73 de M0CKE**
