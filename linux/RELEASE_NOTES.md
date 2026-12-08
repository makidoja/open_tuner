## OpenTuner (M0CKE) for Linux 1.0.6

### New

- **Two PicoTuners on the same base port are sorted out automatically**: both units start on base port 9900 at power-up. When OpenTuner hears both broadcasting the same base port, it sends the second one the base-port change, so it moves to its own ports and comes up as RX C / D without using PicoTuner tools.
  - The second PicoTuner moves to the **Second UDP base port** in **SETTINGS** (10000 by default).
  - A new tick box under the second PicoTuner settings turns this on or off (on by default).

### Also in 1.0.5

- Fuller BATC chat signal report: MODCOD, video type and TS errors.

**Install:** download `OpenTuner-M0CKE-1.0.6-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.6-Linux-Install.run` (no sudo). Installed copies update with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
