# DATV-OT v2.0.21 — saved default setup, up to 4 SDRs

- **Saved default setup**: SOURCE SETTINGS ▼ → **Save this setup as the default**. DATV-OT then starts with that source, connects (if it was connected when you saved), tunes each receiver to its frequency / LO / SR / RF input, and starts the stream in each stream window. **Clear the saved default** goes back to the old start (last source, no streams).
- **Up to 4 SDRs on this PC, each on its own band**: in the SDR on this PC settings, tick **SDR 2, 3, 4** and choose each one's make, which one (1st, 2nd … of that make, e.g. two RTL-SDRs), receivers (1-4) and gain. Any mix of makes, up to 8 receivers in all. Example: QO-100 on an SDRplay and 70 cm on an RTL-SDR at the same time.
  - RX A onwards are SDR 1's receivers, then SDR 2's, and so on. Each SDR uses its own UDP ports (base + 100, + 200, + 300).
  - The SDR spectrum and the LNB readout come from SDR 1. Every SDR receiver uses a good part of a CPU core.

## Installation

Run `DATV-OT-2.0.21-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
