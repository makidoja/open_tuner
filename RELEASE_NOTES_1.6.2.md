# OpenTuner M0CKE v1.6.2 — Longmynd and BATC Chat

## Longmynd

Fixes adapted from **DH1RK's OpenTuner fork** (https://github.com/DH1RK/open_tuner); thanks to Rüdiger, DH1RK.

- **Video now reaches OpenTuner.** Longmynd sends its transport stream to the address that was set last (by another client, or its default). When it reports a different address, OpenTuner now points it at this PC, once per connection, over WebSocket or MQTT. To turn this off, set `SetTsOnConnect` to `false` in `longmynd_settings.json`.
- **Right network address.** On a PC with a VPN or a second network adapter, OpenTuner picks the address on the same network as the Longmynd host.
- **No hang on exit or reconnect loop.** A dropped connection is retried in the background every 3 seconds, and closing OpenTuner no longer waits for a reconnect.
- **More robust.** OpenTuner connects once its panels are ready; a malformed status message is logged instead of breaking the connection; damaged packets no longer crash the service-name parser.

## BATC Chat

- **Tidier side panel.** The Signal Report buttons (now **RX A–D**, matching the main window) fit the column instead of spilling into the chat.
- **Dish size in signal reports.** Enter your dish in the new **Dish** field (for example `1.2`) and reports end with "Dish: 1.2m". Leave it empty to leave it out, or use `{DISH}` in a custom template.
- **Clear LOGIN button** (CHANGE NICK once logged in) with **Stay on top** beside it.

## Branding

- The title bar and installer now read **OpenTuner (M0CKE) V1.6.2**.

## Also included

Everything in v1.6.1, and the M0CKE PicoTuner firmware (`Firmware` folder and release assets), based on PicoTuneWH 0v3e by G4EWJ (GPL v3).

## Installation

Run `OpenTuner-M0CKE-1.6.2-Setup.exe` on Windows. It installs over earlier versions, including the 1.6.2 Beta, and keeps your settings.

**73 de M0CKE**
