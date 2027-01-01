## DATV-OT for Linux 2.1.2 — FFmpeg 9.1

- **FFmpeg 9.1**: the MPV player that comes with DATV-OT now uses FFmpeg 9.1 and mpv 0.42 (before: FFmpeg 7.1 and mpv 0.40). H.264, H.265, H.266 and AV1 as before.
- **H.265 on weak signals**: FFmpeg 9 on its own holds the picture for longer after lost packets; DATV-OT sets MPV to carry on showing the picture, as before.
- **SDR**: when the SDR program stops with an error, the reason is shown.

The FFmpeg player still uses the ffmpeg installed on your system.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.1.2-Linux-Install.run` and run `sh DATV-OT-2.1.2-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
