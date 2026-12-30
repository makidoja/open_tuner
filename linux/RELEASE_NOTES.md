## DATV-OT for Linux 2.0.11 — Signal tab meters for USB SDRs

- **SR Lock and RF Power with a USB SDR** (as Windows 2.0.20): the Signal tab's SR Lock and RF Power dials now work for SDR receivers instead of reading "n/a".
  - **SR Lock** is estimated from the SDR decoder: 0% searching, 50% header found, 75–100% locked as the decode margin rises to 5 dB.
  - **RF Power** is the channel's power over its bandwidth with the SDR's gain taken off. An SDR has no calibrated level, so it shows with "≈": good for comparing signals, not an exact dBm.
- **C/N** from the SDR's spectrum is shown under the dials.

Also in 2.0.10: the FFmpeg player and a smoother MPV start.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.11-Linux-Install.run` and run `sh DATV-OT-2.0.11-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
