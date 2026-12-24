## DATV-OT for Linux 2.0.5 — follows a changed symbol rate, quieter chat

- **A changed symbol rate is followed** (Auto Scan and Rotate): when a station changes its symbol rate on the same frequency, the receiver takes the new rate after about 5 seconds without a lock, instead of moving on or waiting unlocked. The status shows "NEW SR 500 kS". A locked receiver is never retuned, and WIDE / NARROW still apply.
- **HIDE REPORTS** in BATC Chat: leaves messages with a signal report ("SigReport:") out of the chat, for easier reading. Nothing is deleted: switch it off and they are back.

Both ideas are from DH1RK's OpenReceiver. Thanks, Rudy.

Also in 2.0.4: stream details back in stream windows, click a window's letter to choose receiver or stream, and the stream browser opens on the window you picked.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.5-Linux-Install.run` and run `sh DATV-OT-2.0.5-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
