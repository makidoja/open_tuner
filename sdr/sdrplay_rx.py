#!/usr/bin/env python3
"""
sdrplay_rx.py - an SDRplay RSP (RSP1A and others) as a drop-in for rtl_sdr: writes interleaved
signed 16-bit I/Q to stdout until stopped. Used by sdr-winterhill.py with --sdr sdrplay.

Needs the SDRplay API 3.15 (https://www.sdrplay.com/api/, its service must be running),
SoapySDR for Python (sudo apt install python3-soapysdr python3-numpy soapysdr-tools) and the
SoapySDRPlay3 module (https://github.com/pothosware/SoapySDRPlay3, built from source).

  sdrplay_rx.py -f 748000000 -s 6000000 [--lna-state 4] [--if-gr 40 | AGC by default] [-d serial]

Part of DATV-OT (M0CKE). GPL v3.
"""
import argparse
import signal
import sys

try:
    import numpy as np
    import SoapySDR
    from SoapySDR import SOAPY_SDR_RX, SOAPY_SDR_CS16
except ImportError as e:
    sys.exit("sdrplay_rx: %s\n  sudo apt install python3-numpy python3-soapysdr soapysdr-tools" % e)

# RSP analogue bandwidths (Hz); the widest that is no wider than the sample rate.
BANDWIDTHS = [200e3, 300e3, 600e3, 1.536e6, 5e6, 6e6, 7e6, 8e6]

stop = False


def on_signal(signum, frame):
    global stop
    stop = True


def main():
    ap = argparse.ArgumentParser(description="SDRplay RSP -> s16 I/Q on stdout")
    ap.add_argument("-f", type=float, required=True, help="centre frequency, Hz")
    ap.add_argument("-s", type=float, default=6e6, help="sample rate, Hz (default 6000000)")
    ap.add_argument("--lna-state", type=int, default=2,
                    help="RF gain reduction step (0 = most gain; RSP1 0-3, RSP1A at L-band 0-9; default 2)")
    ap.add_argument("--if-gr", type=int, default=None,
                    help="IF gain reduction in dB, 20-59 (default: AGC)")
    ap.add_argument("-d", default=None, help="device serial number (first RSP if not given)")
    ap.add_argument("--bias-t", action="store_true", help="RSP's bias-T on (off by default)")
    a = ap.parse_args()

    signal.signal(signal.SIGTERM, on_signal)
    signal.signal(signal.SIGINT, on_signal)

    args = {"driver": "sdrplay"}
    if a.d:
        args["serial"] = a.d
    # The SDRplay service can take a few seconds to release the RSP after the last user closed
    # it (each retune restarts this program): try for up to 10 s.
    import time
    dev, err, attempt = None, None, 0

    def candidates():
        """What to open: each RSP exactly as SoapySDR lists it (some versions will not open
        from just driver=sdrplay), then the plain driver string."""
        out = []
        try:
            for d in SoapySDR.Device.enumerate("driver=sdrplay"):
                kw = dict(d)
                if a.d and kw.get("serial") != a.d:
                    continue
                out.append(d)
        except Exception:
            pass
        out.append("driver=sdrplay" + (",serial=" + a.d if a.d else ""))
        out.append(args)
        return out

    def open_rsp():
        """Open, configure and start the RSP: (dev, st, bw), or raise."""
        dev, err = None, None
        for c in candidates():
            try:
                dev = SoapySDR.Device(c)
                break
            except Exception as e:
                err = e
        if dev is None:
            raise RuntimeError("could not open the RSP (%s)" % err)
        try:
            dev.setSampleRate(SOAPY_SDR_RX, 0, a.s)
            bw = max([b for b in BANDWIDTHS if b <= a.s * 0.9] or [BANDWIDTHS[0]])
            try:
                dev.setBandwidth(SOAPY_SDR_RX, 0, bw)
            except Exception:
                pass
            dev.setFrequency(SOAPY_SDR_RX, 0, a.f)
            try:
                dev.writeSetting("biasT_ctrl", "true" if a.bias_t else "false")
            except Exception:
                pass
            try:
                dev.setGain(SOAPY_SDR_RX, 0, "RFGR", a.lna_state)
            except Exception:
                pass
            if a.if_gr is None:
                dev.setGainMode(SOAPY_SDR_RX, 0, True)
            else:
                dev.setGainMode(SOAPY_SDR_RX, 0, False)
                dev.setGain(SOAPY_SDR_RX, 0, "IFGR", max(20, min(59, a.if_gr)))
            st = dev.setupStream(SOAPY_SDR_RX, SOAPY_SDR_CS16)
            r = dev.activateStream(st)
            if r not in (0, None):
                try:
                    dev.closeStream(st)
                except Exception:
                    pass
                raise RuntimeError("starting the stream failed (%s)" % r)
            return dev, st, bw
        except Exception:
            try:
                SoapySDR.Device.unmake(dev)
            except Exception:
                pass
            raise

    # The SDRplay service needs a moment after the last user (this program, before a retune)
    # let go of the RSP: opening or Init() can fail meanwhile. Keep trying for up to 20 s.
    dev = st = None
    for attempt in range(10):
        try:
            dev, st, bw = open_rsp()
            break
        except Exception as e:
            err = e
        if stop:
            return
        time.sleep(2)
    if dev is None:
        try:
            found = [dict(d) for d in SoapySDR.Device.enumerate("driver=sdrplay")]
        except Exception as e:
            found = "enumerate failed: %s" % e
        sys.exit("sdrplay_rx: %s; SoapySDR sees: %s\n"
                 "  if this keeps happening: sudo systemctl restart sdrplay" % (err, found))
    if attempt:
        sys.stderr.write("sdrplay_rx: RSP started after %d tries\n" % (attempt + 1))

    mtu = dev.getStreamMTU(st)
    n = max(mtu, 16384)
    buf = np.empty(2 * n, dtype=np.int16)
    out = sys.stdout.buffer
    sys.stderr.write("sdrplay_rx: %.4f MHz, %.3f MS/s, bandwidth %.3f MHz, LNA state %d, IF %s\n" %
                     (a.f / 1e6, a.s / 1e6, bw / 1e6, a.lna_state,
                      "AGC" if a.if_gr is None else "%d dB reduction" % a.if_gr))
    overflows, last = 0, time.time()
    try:
        while not stop:
            sr = dev.readStream(st, [buf], n, timeoutUs=1000000)
            if sr.ret > 0:
                out.write(buf[:2 * sr.ret].tobytes())
            elif sr.ret == -4:                    # SOAPY_SDR_OVERFLOW: samples lost before us
                overflows += 1
            now = time.time()
            if now - last >= 5:
                if overflows:
                    sys.stderr.write("sdrplay_rx: %d overflows in 5 s (samples lost: this PC is "
                                     "not reading fast enough)\n" % overflows)
                overflows, last = 0, now
    except (BrokenPipeError, OSError):
        pass
    finally:
        try:
            dev.deactivateStream(st)
            dev.closeStream(st)
        except Exception:
            pass
        try:
            SoapySDR.Device.unmake(dev)          # release the RSP for the next start
        except Exception:
            pass


if __name__ == "__main__":
    main()
