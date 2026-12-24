## DATV-OT for Linux 2.0.6 — channel scan

Thanks to Rob for asking (and testing).

- **Channel scan**: each receiver has its own scan list, for terrestrial and other fixed channels. **SCAN** beside **TUNE** starts and stops it; right-click SCAN to edit the list.
  - Each channel: frequency, LO, SR, RF input (A/B), a **settle** period (how long to look for a lock before the next channel) and a **tail** period (how long to wait after a signal drops before scanning on). ADD CURRENT adds what the tune box shows.
  - It holds on a lock (HOLD 2/5, green) and steps on without one (SCAN 2/5, amber); the tune box shows each channel's frequency, LO, SR and RF input as it goes.
  - **TUNE stops the scan.** "Start scanning when this receiver connects" starts it after CONNECT, so it can scan from boot.

Also in 2.0.5: Auto Scan and Rotate follow a station's changed symbol rate; HIDE REPORTS in BATC Chat.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.6-Linux-Install.run` and run `sh DATV-OT-2.0.6-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
