## OpenTuner (M0CKE) for Linux 1.0.7 beta

**This is a beta for testers.** Please send reports to jim@m0cke.co.uk.

### Fixed in this beta update (9 December)

- **Stream chats now connect.** Choosing a BATC stream's chat (for example G8KOE) gave *Cannot connect to server*. The stream chats run an older chat server, and OpenTuner now talks to it in its own protocol. The QO-100 wideband chat is unchanged.
- **Playing a stream from STREAMS while a tuner is selected.** Clicking a stream did nothing unless the receiver was already set to Network streams. The button now reads **SWITCH TO STREAMS + PLAY**: it stops the tuner, changes the receiver to Network streams and plays. **SETTINGS → Receiver** changes it back. A double-click only tells you this, so it never stops a tuner by accident.
- **FAVOURITE closed OpenTuner**, and so would playing a stream: saving the stream settings went round in a loop until the program crashed. Fixed.

Installed copies get these through **UPDATE**; or download the beta again.

- **Chat: QO-100 Wideband could disappear from the CHAT list.** With many live streams the list ran off the screen. QO-100 Wideband is now always first, and the live streams are in a submenu.
- **Back to the tuner from STREAMS.** **BACK TO TUNER** in the stream browser returns to the receiver you used before switching to streams, and connects it.

### New

- **Streams and live receivers together.** **SETTINGS → Stream windows**: add 1 or 2 windows for streams beside your receivers, for example RX A/B live off air and RX C/D BATC streams. Any receiver window can also show a stream: **STREAMS → PLAY** in that window; **STOP** gives it back to the receiver. Before CONNECT, **CHOOSE** sets what each stream window plays.

- **AV1 reception.** AV1 video in the transport stream (DVB-S2 / S2X AV1 transmissions) now shows a picture with MPV or VLC. OpenTuner spots AV1 from the PMT and hands it to the player in a form it can play; H.264, H.265 and H.266 are passed on unchanged. The bundled MPV now includes the dav1d AV1 decoder. Based on the AV1 work in DH1RK's OpenTuner.

- **Network streams: BATC streams and any URL.** In **SETTINGS → Receiver** choose **Network streams** (1, 2 or 4 windows, network buffer, reconnect) and press **CONNECT**. Each window plays a BATC stream or a stream you type in (SRT, UDP, HTTP / HLS, RTSP, RTMP or a file). No tuner needed. A stream that drops is retried, and each window's stream comes back when OpenTuner starts again.
- **STREAMS button**: BATC's live stream list with search, *live now only*, repeaters / members / events, **favourites**, recently played and a box for any URL. Pick the window (RX A to D) and press **PLAY**. You can browse at any time; it plays in Network streams mode.
- **Chat channels.** The **CHAT** button in the chat window switches between the QO-100 wideband chat and any BATC stream's own chat: pick a stream that's live now, or type a stream name (for example *gb3fv*). Remembered.
- **Higher symbol rates.** 3000 and 4000 kS are in the symbol-rate list, and any rate can now be typed in the box (Enter tunes). For terrestrial DATV and repeaters such as 4000 kS.

### Not yet

- Streams and tuners in the same layout is planned for a later version.

**Install:** download `OpenTuner-M0CKE-1.0.7-beta-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.7-beta-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
