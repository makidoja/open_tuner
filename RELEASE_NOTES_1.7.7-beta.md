# OpenTuner M0CKE v1.7.7 beta

**This is a beta for testers.** Version 1.7.6 stays the normal download, and the update check does not offer this beta. Please send reports to jim@m0cke.co.uk.

## New

- **Streams and live receivers together.** New **STREAMS** button in the toolbar. In the stream browser, *Stream windows beside the receivers* adds 1 or 2 windows for streams next to your tuner (2 receivers + 2 = RX A/B live off air, RX C/D BATC streams) from the next CONNECT. Any receiver window can also show a stream: pick the window and press **PLAY**; **STOP** gives it back to the receiver.
- **AV1 reception.** AV1 video in the transport stream (DVB-S2 / S2X AV1 transmissions) now shows a picture with MPV, VLC or FFmpeg. OpenTuner spots AV1 from the PMT and hands it to the player in a form it can play; H.264, H.265 and H.266 pass through unchanged. Based on the AV1 work in DH1RK's OpenTuner.
- **Network streams: BATC streams and any URL.** Choose the source **Network streams (BATC, URL)** and press **CONNECT**: up to four windows, each playing a BATC stream or a stream you type in (SRT, UDP, HTTP / HLS, RTSP, RTMP or a file). No tuner needed. A stream that drops is retried every 10 s, and each window's stream comes back when OpenTuner starts again. Use the **VLC** or **MPV** player.
- **BATC stream browser** (**Source settings** with the Network streams source): BATC's live stream list with search, *live now only*, repeaters / members / events, **favourites**, recently played and a box for any URL. Pick the window (RX A to D) and press **PLAY**.
- **Chat channels.** The **CHAT** button in the chat window switches between the QO-100 wideband chat and any BATC stream's own chat: pick a stream that's live now, or type a stream name (for example *gb3fv*). Your choice is remembered.
- **Higher symbol rates.** 3000 and 4000 kS are in the symbol-rate list, and any rate up to 5000 kS can now be typed in the box (press Enter). For terrestrial DATV and repeaters such as 4000 kS.

## Fixed in this beta update (9 December)

- **Stream chats now connect.** Choosing a BATC stream's chat (for example G8KOE) gave *Cannot connect to server*. The stream chats run an older chat server, and OpenTuner now talks to it in its own protocol. The QO-100 wideband chat is unchanged.
- **Stream browser before CONNECT.** PLAY did nothing until the Network streams source was connected. Now picking a stream fills in the URL box, and before CONNECT the button reads **CHOOSE**: it sets what each window plays, and the streams start when you press CONNECT. Once connected it plays at once. If you installed the beta before 9 December, download and install it again.

## Also changed

- **LongMynd:** reconnects with a fresh connection after a LongMynd reboot or network drop; "Locked, no TS" is shown and recovered when the TS stops while locked; test mode shows **TS ONLY** with no made-up RF values. (Not yet tested on LongMynd hardware.)
- MER shows "—" where there is no measurement (streams, test mode).

## Not yet

- Streams and tuners in the same layout (a tuner in RX A, a stream in RX C) is planned for a later version: for now a window shows either the tuner source or streams.
- Recording and UDP output of stream windows.

## Installation

Run `OpenTuner-M0CKE-1.7.7-Setup.exe`. It installs over earlier versions and keeps your settings. To go back, install 1.7.6 again.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
