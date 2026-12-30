## DATV-OT for Linux 2.0.12 — saved default setup, up to 4 SDRs

- **Saved default setup** (as Windows 2.0.21): click the HW label → **Save this setup as the default**. DATV-OT then starts with that receiver type, connects (if it was connected when you saved), tunes each receiver and starts the stream in each stream window. **Clear the saved default** goes back to the old start.
- **Up to 4 SDRs on this PC, each on its own band**: SETTINGS → SDR, tick **SDR 2, 3, 4** and choose each one's make, which one (1st, 2nd … of that make, e.g. two RTL-SDRs), receivers (1-4) and gain. Any mix of makes, up to 8 receivers in all. RX A onwards are SDR 1's receivers, then SDR 2's, and so on; each SDR uses its own UDP ports (base + 100, + 200, + 300). The SDR spectrum and the LNB readout come from SDR 1.

Also in 2.0.11: SR Lock, RF Power and C/N on the Signal tab for USB SDRs.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.12-Linux-Install.run` and run `sh DATV-OT-2.0.12-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
