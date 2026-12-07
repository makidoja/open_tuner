## OpenTuner (M0CKE) for Linux 1.0.5

### New

- **Fuller signal report (BATC chat)**: the report now includes the MODCOD, the video type and the TS errors since tuning, for example:
  `SigReport: DL9DAC/DATV-TX - D3.0 - (7.7 dB) - QPSK 2/3 - H.266 - 250 - 10497.220 - TS err: 0 - Dish: 1.2m`
  TS errors are lost or corrupted TS packets since the receiver was last tuned (0 = a clean stream). If you use the standard report you get the new one automatically.

### Also since 1.0.3

- Drop-down lists on RX C / D open at their own box on KDE / Kubuntu (1.0.4).
- H.266 with the built-in MPV on any distribution (1.0.3).

**Install:** download `OpenTuner-M0CKE-1.0.5-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.5-Linux-Install.run` (no sudo). Installed copies update with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
