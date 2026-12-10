# OpenTuner M0CKE v1.7.10

## New

- **PIDs tab.** Each receiver has a fifth tab, **PIDs**, read from the received transport stream: video PID and type (H.264, H.265, H.266, AV1, …), audio PID and type, PMT PID, PCR PID, TS ID, original network ID, network ID and service ID. Handy for checking a transmitter's settings, for example DATV TX Expert Mode.
- **FULL SCREEN.** A new toolbar button shows every receiver's video full screen: 1, 2 or a 2 × 2 quad. **ESC** or **right-click** to go back; **← →** move it to another screen.

## Fixed

- **RX C / RX D picture shrinking or missing after reconnecting.** A disconnect cleared the old video player and info bar from RX A and B only, so RX C and D gathered another one at each reconnect and the picture got smaller or disappeared. All four windows are cleared now.

## Installation

Run `OpenTuner-M0CKE-1.7.10-Setup.exe`. It installs over earlier versions and keeps your settings.

Thanks to Rob VK3TRX for the suggestions. If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
