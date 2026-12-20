# DATV-OT v1.9.10

## Fixed

- **Two PicoTuners (WinterHill mode) now connect first time.** Both units start on base port 9900, so at CONNECT DATV-OT moves PicoTuner 2 to its own base port; the PicoTuner restarts to do that, which takes 10-20 s. DATV-OT only waited 6 s, so the first CONNECTs failed with "Error Connecting MediaSource" (and reset the settings to the old port). Now:
  - DATV-OT waits up to 30 s for PicoTuner 2 to come back on its new port, with a "please wait" notice, and sends the change again if it was missed.
  - If PicoTuner 2 is still starting up, CONNECT waits up to 15 s for it ("Waiting for PicoTuner 2 to start…") instead of failing.
  - If a move doesn't complete, the settings stay on the new port.
- An unknown scan state from a WinterHill / PicoTuner no longer causes an error in the log.

## Installation

Run `DATV-OT-1.9.10-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
