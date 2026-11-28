# OpenTuner M0CKE v1.5.3 — Service Release

## Fixed

- **"Could not load file or assembly Vortice.Mathematics" when connecting.** Three libraries (Vortice.Mathematics, System.Numerics.Vectors and Microsoft.Bcl.HashCode) were missing from the installer. Receivers set to the **FFmpeg** player could not connect, and the only workaround was deleting the settings. They are now installed, and the build checks they are present.
- **BATC chat stuck on "Connecting…".** The chat's JSON library needs one of the missing libraries. Connection errors are now also written to the log.
- **Retrying CONNECT after a failure.** A connection that fails part-way now releases the MiniTiouner's USB ports, so CONNECT can be pressed again without restarting OpenTuner.
- **Player fallback.** If the FFmpeg or MPV player cannot start, that receiver uses VLC and a warning is shown, instead of the whole connection failing.
- **High-DPI screens (for example 3000×2000 at 200%).** Text no longer grows while buttons and boxes stay small. OpenTuner now tells Windows to scale the whole window evenly, with sharp text. The DPI mode is written to the log at start-up.

## Improved

- **Narrow windows** (high display scaling on smaller screens):
  - The top bar hides the hardware label, then uses short labels (RECORDS, CHAT, MEDIA, SOURCE, QO-100), then hides the OpenTuner name, so the LNB buttons stay visible.
  - Receiver headers use compact sizes so the lock status and callsign stay on screen.
  - The Current tab hides the constellation where there is no room for it, instead of overlapping the Margin reading.

## Notes

- A MiniTiouner with two FTDI transport-stream ports (BATC V2) gives two receivers.

## Installation

Run `OpenTuner-M0CKE-1.5.3-Setup.exe` on Windows. Existing settings are retained.

**73 de M0CKE**
