# DATV-OT v1.9.9

## Fixed

- **SDR: "sdrwh.exe - Entry Point Not Found ... clock_gettime64 ... libbladeRF.dll".** 1.9.8 brought the radio libraries with it, but not one file the BladeRF and Airspy libraries need (libwinpthread-1.dll), so Windows used an older copy from elsewhere on the PC and stopped the SDR receiver with that message, whatever the radio (HackRF, SDRplay, ...). The right copy now comes with DATV-OT.
- A radio library that cannot load no longer stops the SDR receiver with a Windows error box: it is noted in the log and the other radios still work.

Everything new in 1.9.8 (LimeSDR and HackRF, the QO-100 beacon at the left of the SDR spectrum, streams in one click, nothing left running after closing) is in this version.

## Installation

Run `DATV-OT-1.9.9-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
