## DATV-OT for Linux 1.9.1

Windows and Linux are both version 1.9.1.

### SDR

- **10 MS/s on an SDRplay, as on Windows.** About 9 MHz is shown and received at once: 10491–10499 MHz on QO-100. This uses about two-thirds more CPU than 6 MS/s.
- **A wider channel for the beacon.** Each receiver's channel widens with the symbol rate, so the 1500 kS beacon gets a channel wide enough to decode.

### SDR spectrum

- **Steady stations.** The spectrum is averaged over about a second, and each station keeps its box from one frame to the next instead of jumping about.
- **Correct widths.** A station's width is measured from its typical level, not from its highest point. A weak 500 kS station with a spike on top had shown as 33 kS. A box appears once a station stands 4 dB or more above the noise.
- **Uses the full height.** The trace is scaled so the noise sits near the bottom and the strongest station near the top.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-1.9.1-Linux-Install.run` and run `sh DATV-OT-1.9.1-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
