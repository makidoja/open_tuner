## DATV-OT for Linux 2.0.1 — SDR LNB fix, receiver colours

### SDR

- **LNB frequency error fixed.** When two SDR receivers locked at the same moment, both added their offset to the saved LNB error (it went from -239 to +766 kHz in a tenth of a second), and the SDR spectrum and tuning were then a long way from the QO-100 spectrum. Each receiver now works the error out from where its own channel was placed, only from a real lock (MER 2 dB or more), never beyond ±600 kHz; a larger saved value is reset to 0 at start.
- **Measured from the QO-100 beacon.** The SDR finds the beacon (1.5 MS at 10491.500 MHz) in its spectrum and corrects the LNB error from its edges, so the SDR spectrum, the BATC spectrum and click-tune agree without waiting for a lock.
- Receivers added later (RX E-H) take RX A's LNB offset, not 9750000.
- A note on 8 receivers with the SDR as RX E-H: four PicoTuner videos plus four software DVB-S2 decoders need a strong PC. On a dual-core laptop use 1-2 SDR receivers.

### Receivers and BATC Chat

- **● A to ● H**: each receiver's header shows its dot and letter in its colour, in every layout.
- **BATC Chat**: report buttons ● A to ● H in the receivers' colours; AUTO LOG ON and STAY ON TOP are latching buttons (green when on); STAY ON TOP, SETTINGS and a CONNECTED box like the main window's at the right.

The DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md. Thanks to Daniel HB9IIU (SDR-Tiouner).

**Install:** download `DATV-OT-2.0.1-Linux-Install.run` and run `sh DATV-OT-2.0.1-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If DATV-OT is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
