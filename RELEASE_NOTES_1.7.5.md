# OpenTuner M0CKE v1.7.5 — Two USB receivers and a fuller signal report

## New

- **Two USB receivers at once (4 RX)**: a new source, **Two USB receivers (MiniTiouner + PicoTuner)**, runs a MiniTiouner (FTDI) and a PicoTuner on USB together. RX A / B come from one device and RX C / D from the other; choose which in the source's **Settings**, which also opens each device's own settings (start-up LO, LNB supply, RF input). Each device has its own LO, RF input, LNB supply (LNB A / B and 2 LNB A / B) and signal meters. If the second device isn't found, OpenTuner says so and runs RX A / B only. One of each kind is supported; two of the same kind on one PC is not.
- **Fuller signal report (BATC chat)**: the report now includes the MODCOD, the video type and the TS errors since tuning, for example:
  `SigReport: DL9DAC/DATV-TX - D3.0 - (7.7 dB) - QPSK 2/3 - H.266 - 250 - 10497.220 - TS err: 0 - Dish: 1.2m`
  - New template codes: `{MODCOD}`, `{CODEC}` and `{TSERR}` (lost or corrupted TS packets since the receiver was last tuned; works with every source).
  - If you use the standard report you get the new one automatically; a custom template is kept as you set it.

## Installation

Run `OpenTuner-M0CKE-1.7.5-Setup.exe`. It installs over earlier versions and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
