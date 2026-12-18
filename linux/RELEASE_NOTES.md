## DATV-OT for Linux 1.9.7

Windows and Linux are both version 1.9.7. (There were no Linux 1.9.5 and 1.9.6: those were Windows-only fixes.)

### New

- **Last heard and MER history** (after DH1RK's OpenReceiver). Click **HEARD** beside the spectrum's QO-100 / SDR switch, or click a receiver's MER reading. The window shows each receiver's MER over the last 10 minutes in its own colour, and the stations received: callsign, frequency, symbol rate, receiver, best MER, first and last heard. The list is kept in `~/.config/opentuner-m0cke/last_heard.json` (up to 300 stations); CLEAR LIST empties it.
- **Volume in dB.** The volume control now follows the ear: equal steps sound equal over a 40 dB range, the same in VLC and mpv.
- **SDR overload warning.** When too many of the SDR's samples sit at full scale, the hardware label shows **SDR · OVERLOAD** in amber and the status bar says so: lower the SDR gain in SETTINGS (SDRplay: a higher LNA state) or add an attenuator (about 10 dB). It clears by itself once the level is fine again.

### SDR spectrum

- The SDR now starts with the spectrum beginning at 10490.2 MHz, so the beacon is at its left, whenever the tuned stations fit there.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-1.9.7-Linux-Install.run` and run `sh DATV-OT-1.9.7-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
