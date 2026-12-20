## DATV-OT for Linux 2.0.0 — up to 8 receivers

### Up to 8 receivers

- **Two PicoTuners plus a third unit**: in SETTINGS (PicoTuner receiver type), the new **Receivers 5-8** section adds a **BATC Winter Hill** on the network (4 receivers) or the **SDR on this PC** (1-4 receivers) as RX E-H. Give it its own UDP base port, 100 or more from the PicoTuners' (default 10100). The SDR uses the device, gain and kit set in the SDR section.
- **Tiles**: with 5-8 receivers, four to a row. Each tile has the RX letter in its colour, mute, volume, SNAPSHOT, full screen, lock and callsign, and a data line: MER, margin, frequency, symbol rate, MODCOD and codecs.
- **Tabs on the top panel**: SPECTRUM (click-tune), **SIGNAL** (tuner data and the signal meters) and **INFO** (Current, TS info, PIDs and the tune box) for the receiver you pick by clicking its tile's header, with its callsign large in its colour.
- **Auto scan and rotate** for RX A-H, with colours for RX E-H on the spectrum and the strip; **streams in any window A-H** (STREAMS, or 8 stream windows); BATC Chat signal reports for RX E-H.

Thanks to Rudy DH1RK: several ideas come from his OpenReceiver.

### Also new

- **OK / TS err** on each receiver: OK while the stream is clean, TS err and the count for 10 s after new TS errors.
- **BATC Chat SETTINGS**: edit the signal report text with its placeholders ({SN}, {SP}, {DBM}, {MER}, {MODCOD}, {SR}, {FREQ}, {TSERR}, {CODEC} e.g. H.265/AAC, {VCODEC}, {ACODEC}), with an example as you type and DEFAULT TEXT; and the chat's text size. Narrower chat buttons, and the report buttons move to their own line on a narrow window.
- **Top bar** steps down until it fits on one line (HW label, short LNB labels, short buttons, then ♥ and ?).

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.0-Linux-Install.run` and run `sh DATV-OT-2.0.0-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
