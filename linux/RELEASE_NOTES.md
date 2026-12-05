## OpenTuner (M0CKE) for Linux 1.0.2

### New

- **Two receivers at once (4 RX)**: a new receiver type in **SETTINGS → Receiver**, "Two receivers: USB (RX A/B) + network or second USB (RX C/D)". RX A / B come from a MiniTiouner or PicoTuner on USB, and RX C / D come from one of:
  - a PicoTuner in WinterHill mode on the network,
  - a BATC WinterHill (Raspberry Pi) on the network,
  - a second MiniTiouner or PicoTuner on USB (e.g. two PicoTuners on USB). RX C / D automatically use the device RX A / B are not using.
  Each side has its own LO, RF input and LNB supply (USB / NET or USB1 / USB2 LNB A and B). If one side doesn't start, the other carries on.
- **Dual-TS MiniTiouner boards** (two FTDI chips, e.g. BATC V2 / Pro 2) whose second chip has an unexpected name now get their second receiver.

### Fixed

- MiniTiouner: a frequency entered below the LO (e.g. 1310 MHz with an LO of 9750) is now tuned directly as the IF, instead of giving an invalid frequency.

**Install:** download `OpenTuner-M0CKE-1.0.2-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.2-Linux-Install.run` (no sudo). Installed copies update with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
