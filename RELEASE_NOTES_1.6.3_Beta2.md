# OpenTuner M0CKE v1.6.3 Beta 2 — 4K video fix, send TS to this PC (testing)

**This is a beta for testing.** The latest stable release is v1.6.2. It includes everything in v1.6.3 Beta (Longmynd status in the modern UI).

## Video on high-resolution screens

- Fixed: on 3840 × 2160 screens (200% scaling) the video only filled the top-left quarter of each receiver panel. This came in with v1.6.0; v1.5.0 and HD screens were not affected. Text on 4K screens is now scaled the same way as in v1.5.0.

## Winter Hill / PicoTuner over IP: send the TS to this PC

- When connected, **SOURCE SETTINGS ▼** now has:
  - **Send RX A (B, C, D) TS to this PC** — ticked when that receiver already sends to this PC, otherwise it shows where the stream is going now.
  - **Send all receivers' TS to this PC.**
  - **This PC's address for the TS** — shown when the PC has more than one network address (e.g. Wi-Fi and cable, or a VPN). The choice is remembered.
- The default address is now the one on the same network as the Winter Hill, instead of the first one found.
- TS Info shows **TS → x.x.x.x (not here)** when a receiver's stream is going to another PC.

No need to open another copy of OpenTuner to move the stream to a laptop any more.

## Installation

Run `OpenTuner-M0CKE-1.6.3-Beta2-Setup.exe` on Windows. It installs over v1.6.2 or v1.6.3 Beta and keeps your settings. To go back, install v1.6.2 again.

**73 de M0CKE**
