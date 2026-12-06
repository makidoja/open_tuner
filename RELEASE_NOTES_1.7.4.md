# OpenTuner M0CKE v1.7.4 — MiniTiouner fixes

## Fixes

- **Frequency below the LO** (MiniTiouner): entering, for example, 1310 MHz with an LO of 9750 gave an invalid frequency (4286527 MHz) and nothing tuned. A frequency at or below the LO is now tuned directly as the IF, and an out-of-range frequency gives a clearer message.
- **Dual-TS MiniTiouner boards** (two FTDI chips, such as the BATC V2 or Pro 2): if the second chip has an unexpected name, OpenTuner now finds it anyway, so RX B gets its own picture.

## Installation

Run `OpenTuner-M0CKE-1.7.4-Setup.exe`. It installs over earlier versions and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
