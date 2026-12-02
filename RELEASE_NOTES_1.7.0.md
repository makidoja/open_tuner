# OpenTuner M0CKE v1.7.0 — rounded look, Longmynd, WinterHill TS

A new look to match the Linux version, much better Longmynd support, and fixes for WinterHill users.

## New look

- **Rounded controls everywhere**: buttons, FREQ / LO fields, selectors (with a chevron on the right), CONNECT, the lock badges, and the tabs panel and tune box frames — in the main window and in BATC Chat, Source Settings and Media Settings.
- **QO-100 SPECTRUM** is now a button in the top bar: green when the spectrum is open, red when it is closed.
- **RECORD** has a bigger red dot, centred with the text.
- **No more LO tick box**: enter **0** in LO for no offset. FREQ, LO and TUNE now line up in one row; in the four-receiver layout TUNE sits on the bottom row beside RF INPUT.
- The **♥ DONATE** button shows the heart and the word on one line again.

## Longmynd

Checked against longmynd (Phil Crump, M0DNY), ZR6TG's Longmynd client and DH1RK's OpenTuner fork:

- The **LO** box shows and sets the Longmynd *Tuner 1 Freq Offset*.
- **RF INPUT** and **LNB A** switch Longmynd's RF port and LNB supply (web socket interface).
- A frequency below the LO is sent as an IF instead of a wrong, wrapped-round value.
- From DH1RK's fork, under **Advanced** in the Longmynd settings:
  - **TS address**: blank for this PC; a multicast address lets several PCs watch at once.
  - **Frequency correction (ppm)** for a tuner whose reference is slightly off.
  - **Test mode**: only receive the TS, no Longmynd control.
- If Longmynd stops sending status for 5 s, OpenTuner reconnects it.

## WinterHill / PicoTuner

- **Send RX TS to this PC** is now available in Winter Hill UDP and PicoTuner Ethernet modes, even while still CONNECTING (when the receiver is reporting to another PC).
- WinterHill Settings: the interface selector shows in full, with a hint that two PicoTuners (four receivers) use **PicoTuner Ethernet (G4EWJ)**.

## Installation

Run `OpenTuner-M0CKE-1.7.0-Setup.exe`. It installs over earlier versions and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
