# DATV-OT v2.0.20 — Signal tab meters for USB SDRs

- **SR Lock and RF Power with a USB SDR** (SDRplay, RTL-SDR, HackRF, Pluto, Lime): the Signal tab's SR Lock and RF Power dials now work for SDR receivers instead of reading "n/a".
  - **SR Lock** is estimated from the SDR decoder: 0% searching, 50% header found, 75–100% locked as the decode margin rises to 5 dB.
  - **RF Power** is the channel's power over its bandwidth with the SDR's gain taken off. An SDR has no calibrated level, so it shows with "≈": good for comparing signals, not an exact dBm.
- **C/N** from the SDR's spectrum (the channel's level over the noise floor) is shown under the dials.

PicoTuner, MiniTiouner and Winter Hill are unchanged.

## Installation

Run `DATV-OT-2.0.20-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
