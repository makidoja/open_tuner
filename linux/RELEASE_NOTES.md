## OpenTuner (M0CKE) for Linux 1.0.8

A fix for 1.0.7.

### Fixed

- **Receiver windows stayed on a stream.** A receiver window switched to a stream (STREAMS → PLAY in that window) stayed a stream window after DISCONNECT and CONNECT, so it showed the receiver's lock and MER but no picture. Now every CONNECT puts all receiver windows back on the receiver; extra stream windows beside the receivers keep their streams.
- Picking a stream in STREAMS fills in the URL box.

**Install:** download `OpenTuner-M0CKE-1.0.8-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.8-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
