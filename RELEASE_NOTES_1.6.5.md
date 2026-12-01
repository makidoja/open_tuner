# OpenTuner M0CKE v1.6.5 — info bar fix, chat paste, donate

A maintenance release with fixes reported by users.

## Fixes

- **Video info bar empty after reconnecting.** After DISCONNECT and CONNECT (without closing OpenTuner), the information bar above the video stayed empty until the program was restarted. The new connection's info bar now shows the station, MER, frequency, mode and MODCOD again. The previous connection's players and overlays are also released properly on disconnect. Reported with Windows 11 and a PicoTuner on USB; it affected every source.
- **BATC chat: right-click Paste** now inserts the text where the cursor is (replacing only highlighted text), as Ctrl+V does. It used to replace the whole message.

## New

- **♥ DONATE** button next to HELP. If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

## Installation

Run `OpenTuner-M0CKE-1.6.5-Setup.exe` on Windows. It installs over v1.6.4 and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

**73 de M0CKE**
