## DATV-OT for Linux 1.8.5

### New: an SDR as your receiver

- **SDR on this PC:** a new receiver type in Settings. An RTL-SDR, SDRplay RSP, HackRF, PlutoSDR or LimeSDR becomes up to **four receivers at once**: one SDR captures a slice of the band (2.4 MHz with an RTL-SDR, 6 MHz with the others) and each receiver decodes a station inside it. CONNECT starts it, every receiver gets its last station, and you tune as usual. The LNB's frequency error is found once and remembered.
- **A sensitive decoder:** DVB-S2 is decoded by OnAir's receiver, about 4 dB more sensitive than leandvb (QPSK 2/3 decodes down to MER ≈ 4), finding the symbol rate, MODCOD, frame size and pilots itself. Each receiver uses about 10–15 % of one CPU core; a CPU with AVX2 is needed.
- Everything comes with DATV-OT. Each SDR needs its driver once (HELP, section 12). From an LNB, put a DC block and about 10 dB of attenuation in front of the SDR.

Thanks to Daniel HB9IIU, whose SDR-Tiouner showed the way and carries the decoder sources. The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md

**Install:** download `DATV-OT-1.8.5-Linux-Install.run` and run `sh DATV-OT-1.8.5-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
