# OpenTuner M0CKE v1.7.8

A fix for 1.7.7.

## Fixed

- **Receiver windows stayed on a stream.** A receiver window switched to a stream (STREAMS → PLAY in RX A to D) stayed a stream window after DISCONNECT and CONNECT, so it showed the receiver's lock and MER but no picture. Now every CONNECT puts all receiver windows back on the receiver; extra stream windows beside the receivers keep their streams. In 1.7.7, STREAMS → pick the window → STOP gives it back.

## Installation

Run `OpenTuner-M0CKE-1.7.8-Setup.exe`. It installs over earlier versions and keeps your settings.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
