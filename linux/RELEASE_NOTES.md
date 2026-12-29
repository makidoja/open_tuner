## DATV-OT for Linux 2.0.10 — FFmpeg player, smoother MPV start

- **FFmpeg player** (as Windows): SETTINGS → Video player → **FFmpeg**. It uses the system's ffmpeg (`sudo apt install ffmpeg` if it isn't there); the sound plays through PulseAudio / PipeWire or ALSA (paplay, pw-play or aplay), with DATV-OT's volume and mute. Without ffmpeg it falls back to MPV.
- **MPV**: no more sound drop a few seconds after a station starts. MPV now gathers half a second of the receiver's stream before playing (as Windows 2.0.17).

Also in 2.0.9: the programme guide on the picture (TXT and a scrolling line).

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.10-Linux-Install.run` and run `sh DATV-OT-2.0.10-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
