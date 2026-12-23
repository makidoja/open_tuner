## DATV-OT for Linux 2.0.2 — recording, SDR tools, audio follows, scan groups, bigger pictures

### New

- **RECORD** in each receiver's header (and **R** over the video): the transport stream to a .ts file ("RXA_callsign_date.ts") in the snapshots folder, with the time on the button.
- **INFO** in each receiver's header (1, 2 and 4 receivers): hide its info panel (tabs and tune box) for a bigger picture, the top bar and spectrum still there. Each receiver on its own, remembered.
- **AUDIO FOLLOWS** (5-8 receivers, on the top tab row, on by default): clicking a tile's header gives it the sound and mutes the others.
- **SCAN FOR** in the Auto Scan strip: each receiver scans for ALL, WIDE (1 MS and above) or NARROW (500 kS and below) signals, remembered; receivers still never pick a station another one has.

### SDR

- **LNB error and RESET** by the spectrum switch, e.g. "LNB −260 kHz (beacon)", and RESET to measure it again from the QO-100 beacon.
- **Warning on the SDR's tiles** when this PC is not keeping up (samples lost): try fewer SDR receivers.
- **Lighter on a dual-core PC**: the channel splitter (ddc) now runs each channel on its own thread, and the DVB-S2 decoders run at nearly the videos' priority (was well below), so a busy PC no longer starves them.

### Streams

- **PLAY connects**: with Network streams chosen and nothing connected, PLAY in the stream browser connects, plays in the chosen window and closes the browser.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.2-Linux-Install.run` and run `sh DATV-OT-2.0.2-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
