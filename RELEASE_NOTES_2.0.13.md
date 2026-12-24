# DATV-OT v2.0.13 — channel scan

Thanks to Rob for asking (and testing).

- **Channel scan**: each receiver has its own scan list, for terrestrial and other fixed channels. **SCAN** beside **TUNE** starts and stops it; right-click SCAN to edit the list.
  - Each channel: frequency, LO, SR, RF input (A/B), a **settle** period (how long to look for a lock before the next channel) and a **tail** period (how long to wait after a signal drops before scanning on). ADD CURRENT adds what the tune box shows.
  - It holds on a lock (the button shows HOLD 2/5, green) and steps on without one (SCAN 2/5, amber); the tune box shows each channel's frequency, LO, SR and RF input as it goes.
  - **TUNE stops the scan.** "Start scanning when this receiver connects" starts it after CONNECT, so it can scan from boot.

Also in 2.0.12: Auto Scan and Rotate follow a station's changed symbol rate; HIDE REPORTS in BATC Chat.

## Installation

Run `DATV-OT-2.0.13-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
