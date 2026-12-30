#!/usr/bin/env python3
"""
soapy_rx.py - any SoapySDR receiver as a drop-in for rtl_sdr: writes interleaved signed 16-bit
I/Q to stdout until stopped. Used by sdr-winterhill.py with --sdr sdrplay / hackrf / pluto / lime.

Needs SoapySDR for Python (sudo apt install python3-soapysdr python3-numpy soapysdr-tools) and
the device's SoapySDR module:
  SDRplay RSP: the SDRplay API 3.15 (https://www.sdrplay.com/api/) and SoapySDRPlay3 (built from
               https://github.com/pothosware/SoapySDRPlay3)
  HackRF:      sudo apt install soapysdr-module-hackrf
  PlutoSDR:    sudo apt install soapysdr-module-plutosdr
  LimeSDR:     sudo apt install soapysdr-module-lms7

  soapy_rx.py --driver sdrplay -f 748000000 -s 6000000 [--lna-state 2] [--if-gr 40 | AGC]
  soapy_rx.py --driver hackrf|plutosdr|lime -f 748000000 -s 6000000 [--gain 40]

Part of DATV-OT (M0CKE). GPL v3.
"""
import argparse
import collections
import fcntl
import os
import signal
import sys
import threading


def release(dev):
    """Release the device now (not at interpreter exit, when SoapySDR may already be unloaded
    and the SDRplay service would keep the RSP "in use"). close() makes the later __del__ a no-op."""
    if dev is None:
        return
    try:
        dev.close()
    except AttributeError:
        try:
            SoapySDR.Device.unmake(dev)
        except Exception:
            pass
    except Exception:
        pass

try:
    import numpy as np
    import SoapySDR
    from SoapySDR import SOAPY_SDR_RX, SOAPY_SDR_CS16
except ImportError as e:
    sys.exit("soapy_rx: %s\n  sudo apt install python3-numpy python3-soapysdr soapysdr-tools" % e)

# RSP analogue bandwidths (Hz); the widest that is no wider than the sample rate.
BANDWIDTHS = [200e3, 300e3, 600e3, 1.536e6, 5e6, 6e6, 7e6, 8e6]

stop = False


def on_signal(signum, frame):
    global stop
    stop = True


def main():
    ap = argparse.ArgumentParser(description="SoapySDR receiver -> s16 I/Q on stdout")
    ap.add_argument("--driver", default="sdrplay", help="SoapySDR driver: sdrplay, hackrf, plutosdr, lime")
    ap.add_argument("--gain", type=float, default=None,
                    help="overall gain in dB for HackRF / Pluto / Lime (default 40)")
    ap.add_argument("-f", type=float, required=True, help="centre frequency, Hz")
    ap.add_argument("-s", type=float, default=6e6, help="sample rate, Hz (default 6000000)")
    ap.add_argument("--lna-state", type=int, default=2,
                    help="RF gain reduction step (0 = most gain; RSP1 0-3, RSP1A at L-band 0-9; default 2)")
    ap.add_argument("--if-gr", type=int, default=None,
                    help="IF gain reduction in dB, 20-59 (default: AGC)")
    ap.add_argument("-d", default=None, help="device serial number (the first one if not given)")
    ap.add_argument("--index", type=int, default=0,
                    help="without -d: the Nth device of this driver (0 = the first), for two of the same make")
    ap.add_argument("--bias-t", action="store_true", help="RSP's bias-T on (off by default)")
    a = ap.parse_args()

    signal.signal(signal.SIGTERM, on_signal)
    signal.signal(signal.SIGINT, on_signal)

    args = {"driver": a.driver}
    rsp = a.driver == "sdrplay"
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
            found = list(SoapySDR.Device.enumerate("driver=" + a.driver))
            if not a.d and a.index > 0:
                # The Nth of this make only: never fall back to the first (another program has it).
                return [found[a.index]] if a.index < len(found) else []
            for d in found:
                kw = dict(d)
                if a.d and kw.get("serial") != a.d:
                    continue
                out.append(d)
        except Exception:
            pass
        out.append("driver=" + a.driver + (",serial=" + a.d if a.d else ""))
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
            raise RuntimeError("could not open the %s (%s)" % (a.driver, err))
        try:
            dev.setSampleRate(SOAPY_SDR_RX, 0, a.s)
            if rsp:
                bw = max([b for b in BANDWIDTHS if b <= a.s * 0.9] or [BANDWIDTHS[0]])
            else:
                bw = a.s * 0.8                   # the device picks its nearest filter
            try:
                dev.setBandwidth(SOAPY_SDR_RX, 0, bw)
            except Exception:
                pass
            dev.setFrequency(SOAPY_SDR_RX, 0, a.f)
            if rsp:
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
            else:
                # HackRF / Pluto / Lime: fixed gain (their AGCs are slow or absent), split by the
                # driver over the stages; antenna power stays off (the LNB is powered elsewhere).
                try:
                    dev.setGainMode(SOAPY_SDR_RX, 0, False)
                except Exception:
                    pass
                dev.setGain(SOAPY_SDR_RX, 0, 40.0 if a.gain is None else a.gain)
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
            release(dev)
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
            found = [dict(d) for d in SoapySDR.Device.enumerate("driver=" + a.driver)]
        except Exception as e:
            found = "enumerate failed: %s" % e
        sys.exit("soapy_rx: %s; SoapySDR sees: %s%s" % (err, found,
                 "\n  if this keeps happening: sudo systemctl restart sdrplay" if rsp else ""))
    if attempt:
        sys.stderr.write("soapy_rx: %s started after %d tries\n" % (a.driver, attempt + 1))

    mtu = dev.getStreamMTU(st)
    n = max(mtu, 16384)
    buf = np.empty(2 * n, dtype=np.int16)
    out = sys.stdout.buffer
    if rsp:
        g = "LNA state %d, IF %s" % (a.lna_state, "AGC" if a.if_gr is None else "%d dB reduction" % a.if_gr)
    else:
        try:
            g = "gain %.0f dB" % dev.getGain(SOAPY_SDR_RX, 0)
        except Exception:
            g = "gain set"
    sys.stderr.write("soapy_rx: %s %.4f MHz, %.3f MS/s, bandwidth %.3f MHz, %s\n" %
                     (a.driver, a.f / 1e6, a.s / 1e6, bw / 1e6, g))
    # The SDR must be read without pause (the RSP's own buffer is short): samples go into a
    # queue that a second thread writes on to ddc, so a moment when ddc or the pipe is busy
    # costs nothing here. Up to ~2 s waits in the queue before anything is dropped.
    try:
        fcntl.fcntl(out.fileno(), 1031, 1 << 20)        # F_SETPIPE_SZ: 1 MB pipe to ddc
    except Exception:
        pass
    queue = collections.deque()
    have = threading.Condition()
    max_chunks = max(8, int(2.0 * a.s / n))
    gone = [False]

    def writer():
        try:
            while True:
                with have:
                    while not queue and not stop:
                        have.wait(0.5)
                    if not queue:
                        return
                    chunk = queue.popleft()
                out.write(chunk)
        except (BrokenPipeError, OSError):
            gone[0] = True

    wt = threading.Thread(target=writer, daemon=True)
    wt.start()
    overflows, queued_drops, last = 0, 0, time.time()
    try:
        while not stop and not gone[0]:
            sr = dev.readStream(st, [buf], n, timeoutUs=200000)
            if sr.ret > 0:
                chunk = buf[:2 * sr.ret].tobytes()
                with have:
                    if len(queue) < max_chunks:
                        queue.append(chunk)
                        have.notify()
                    else:
                        queued_drops += 1
            elif sr.ret == -4:                    # SOAPY_SDR_OVERFLOW: samples lost before us
                overflows += 1
            now = time.time()
            if now - last >= 5:
                if overflows:
                    sys.stderr.write("soapy_rx: %d overflows in 5 s (samples lost: this PC is "
                                     "not reading fast enough)\n" % overflows)
                if queued_drops:
                    sys.stderr.write("soapy_rx: %d blocks dropped in 5 s (ddc not keeping up)\n" % queued_drops)
                overflows, queued_drops, last = 0, 0, now
    except (BrokenPipeError, OSError):
        pass
    finally:
        try:
            dev.deactivateStream(st)
            dev.closeStream(st)
        except Exception:
            pass
        release(dev)
        sys.stderr.write("soapy_rx: %s released\n" % a.driver)
        sys.stderr.flush()


if __name__ == "__main__":
    main()
