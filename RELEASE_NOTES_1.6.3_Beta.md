# OpenTuner M0CKE v1.6.3 Beta — Longmynd in the modern UI (testing)

**This is a beta for testing with Longmynd.** The latest stable release is v1.6.2. Please report how it works, and whether you connect by WebSocket or MQTT.

## Longmynd

- **Status now shows in the modern UI.** Previously only the video played: the header stayed on "NO LOCK / Waiting" and the tabs were empty. Now:
  - **Header:** LOCKED, service name and D margin.
  - **Current:** frequency, MER and margin.
  - **TS Info:** TS bitrate (measured), null packets, video and audio codecs.
  - **Tuner Data:** RF level (from Longmynd's AGC, same calibration as the MiniTiouner), BER and LDPC errors. Carrier offset shows "—" as Longmynd does not report it.
  - **Signal:** lock LEDs, D margin, MER, RF power and the live constellation.
- Over **MQTT**, lock, MER, BER and stream details are shown; Longmynd does not send AGC, constellation or the MODCOD index over MQTT, so RF level, constellation and margin are not available there.

## Window size

- The window can now be made smaller. The minimum follows the receivers shown: about 960 × 660 for one receiver (Longmynd), 1240 × 720 for two and 1380 × 760 for four, instead of a fixed 1500 × 800.

## Also

- Tuner Data shows RF level in dBm.
- Everything in v1.6.2, including the M0CKE PicoTuner firmware.

## Installation

Run `OpenTuner-M0CKE-1.6.3-Beta-Setup.exe` on Windows. It installs over v1.6.2 and keeps your settings. To go back, install v1.6.2 again.

**73 de M0CKE**
