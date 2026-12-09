## OpenTuner (M0CKE) for Linux 1.0.7

### New

- **AV1 reception.** AV1 video in the transport stream (DVB-S2 / S2X AV1 transmissions) now shows a picture with MPV or VLC. OpenTuner spots AV1 from the PMT and hands it to the player in a form it can play; H.264, H.265 and H.266 pass through unchanged. The bundled MPV now includes the dav1d AV1 decoder. Based on the AV1 work in DH1RK's OpenTuner.
- **BATC streams and network streams.** The **STREAMS** button opens BATC's live stream list: search, *live now only*, repeaters / members / events, **favourites**, recently played, and a box for any URL (SRT, UDP, HTTP / HLS, RTSP, RTMP or a file). Pick a window and press **PLAY**. A stream that drops is retried, and each window's stream comes back when OpenTuner starts again.
- **Streams and live receivers together.** **SETTINGS → Stream windows**: add 1 or 2 windows for streams beside your receivers, for example RX A/B live off air and RX C/D BATC streams. Any receiver window can also show a stream: **STREAMS → PLAY** in that window; **STOP** gives it back to the receiver. Before CONNECT, **CHOOSE** sets what each stream window plays. Or choose **Network streams** in **SETTINGS → Receiver** for up to four stream windows and no tuner (**BACK TO TUNER** in STREAMS returns to your receiver).
- **Chat channels.** The **CHAT** button in the chat window switches between the QO-100 wideband chat (always at the top) and any BATC stream's own chat: pick a stream that's live now, or type a stream name (for example *gb3fv*). Remembered.
- **Higher symbol rates.** 3000 and 4000 kS are in the symbol-rate list, and any rate can be typed in the box (Enter tunes). For terrestrial DATV and repeaters.

### Not yet

- Recording and UDP output of stream windows.

**Install:** download `OpenTuner-M0CKE-1.0.7-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.7-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Thanks to everyone who tested the beta, to Rob VK3TRX for the ideas, and to DH1RK for the AV1 work.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
