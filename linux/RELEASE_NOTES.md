## OpenTuner (M0CKE) for Linux 1.0.3

### New

- **H.266 on any distribution**: OpenTuner now comes with its own MPV library (libmpv 0.40 with FFmpeg 7.1.1 and its H.266 / VVC decoder). Choose **MPV** in **SETTINGS → Player** and H.264, H.265 and H.266 all play, including on Ubuntu 24.04 / Mint 22 and Debian 12, whose own FFmpeg has no H.266 decoder. There's no need to install `libmpv2` any more.
  - If the bundled library can't load on your system, OpenTuner uses the system MPV instead and the log says why. Start OpenTuner with `OPENTUNER_SYSTEM_MPV=1` to use the system MPV on purpose.
  - If MPV can't decode H.266, OpenTuner says so next to *Video: H.266* in the receiver's info and in the log.

Also in this version (from 1.0.2): two receivers at once (USB for RX A / B, and a network receiver or a second USB device such as a second PicoTuner for RX C / D), dual-TS MiniTiouner fix, and a frequency below the LO tuned directly as the IF.

**Install:** download `OpenTuner-M0CKE-1.0.3-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.3-Linux-Install.run` (no sudo). Installed copies update with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
