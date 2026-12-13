## DATV-OT for Linux 1.9.0

Windows and Linux are both version 1.9.0 from this release. Windows now has SDR on this PC too.

### New

- **SDR spectrum.** **QO-100** and **SDR** buttons in the spectrum's top bar choose between the BATC wideband spectrum and the spectrum of the SDR on this PC. The SDR spectrum also works away from QO-100. Click a station to tune a receiver.
- **UDP stream output.** A **UDP** button on each receiver sends its transport stream to an address and port, as the original OpenTuner's U button did. They are set in Settings → *Stream output (UDP)*, and default to 127.0.0.1, ports 5000 to 5003.

### Changed

- **The QO-100 SPECTRUM button is now SPECTRUM.**

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-1.9.0-Linux-Install.run` and run `sh DATV-OT-1.9.0-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
