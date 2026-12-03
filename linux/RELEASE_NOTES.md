## OpenTuner (M0CKE) for Linux 1.0.1

### New

- **BATC WinterHill (Raspberry Pi, 4 receivers)** is now its own receiver type in **SETTINGS → Receiver**, with its own address and base port (kept separately from the PicoTuner settings, so you can switch between them without retyping). RX A–D in the 2 × 2 layout, LNB A and B.
- **Mute with the speaker icon**: click the speaker in a receiver's header to mute / unmute. Muted, it turns red with a line through it. The MUTE button has gone.

Tested with a MiniTiouner (FTDI), one and two PicoTuners in WinterHill mode, and a BATC WinterHill on a Raspberry Pi, including switching between them.

### OpenTuner for Linux

- PicoTuner / WinterHill over IP (up to 4 receivers with two PicoTuners), BATC WinterHill (4 receivers), MiniTiouner over USB.
- BATC Wideband Quick Tune with Auto Scan / Rotate 30s, BATC Chat, Current / TS Info / Tuner Data / Signal tabs, LNB supplies.
- Installs for your user with a menu entry (no sudo), updates itself from GitHub (UPDATE button), user manual under HELP.

**Install:** download `OpenTuner-M0CKE-1.0.1-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.1-Linux-Install.run` (no sudo). Installed copies update with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
