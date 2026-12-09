# OpenTuner M0CKE v1.7.7

## New

- **AV1 reception.** AV1 video in the transport stream (DVB-S2 / S2X AV1 transmissions) now shows a picture with MPV, VLC or FFmpeg. OpenTuner spots AV1 from the PMT and hands it to the player in a form it can play; H.264, H.265 and H.266 pass through unchanged. Based on the AV1 work in DH1RK's OpenTuner.
- **BATC streams and network streams.** The new **STREAMS** button opens BATC's live stream list: search, *live now only*, repeaters / members / events, **favourites**, recently played, and a box for any URL (SRT, UDP, HTTP / HLS, RTSP, RTMP or a file). Pick a window and press **PLAY**. Use the **VLC** or **MPV** player. A stream that drops is retried every 10 s, and each window's stream comes back when OpenTuner starts again.
- **Streams and live receivers together.** *Stream windows beside the receivers* (in the stream browser) adds 1 or 2 windows for streams next to your tuner: for example RX A/B live off air and RX C/D BATC streams. Any receiver window can also show a stream: pick the window and press **PLAY**; **STOP** gives it back to the receiver. Or choose the source **Network streams (BATC, URL)** for up to four stream windows and no tuner.
- **Chat channels.** The **CHAT** button in the chat window switches between the QO-100 wideband chat and any BATC stream's own chat: pick a stream that's live now, or type a stream name (for example *gb3fv*). Your choice is remembered.
- **Higher symbol rates.** 3000 and 4000 kS are in the symbol-rate list, and any rate up to 5000 kS can be typed in the box (press Enter). For terrestrial DATV and repeaters.

## Also changed

- **LongMynd:** reconnects with a fresh connection after a LongMynd reboot or network drop; "Locked, no TS" is shown and recovered when the TS stops while locked; test mode shows **TS ONLY** with no made-up RF values.
- MER shows "—" where there is no measurement (streams, test mode).

## Not yet

- Recording and UDP output of stream windows.

## Installation

Run `OpenTuner-M0CKE-1.7.7-Setup.exe`. It installs over earlier versions and keeps your settings.

Thanks to everyone who tested the beta, to Rob VK3TRX for the ideas, and to DH1RK for the AV1 work.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
