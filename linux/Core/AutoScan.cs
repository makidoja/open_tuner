using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>A QO-100 signal from the BATC detector: centre MHz and symbol rate in MS/s.</summary>
    public struct ScanSignal
    {
        public double MHz;
        public double SrMs;
        public ScanSignal(double mhz, double srMs) { MHz = mhz; SrMs = srMs; }
    }

    /// <summary>
    /// Quick Tune AUTO SCAN and ROTATE 30s, per receiver. Same rules as the
    /// Windows version (ModernConceptForm.CheckQuickTuneAutoScan):
    ///  - Auto Scan: when a receiver has no lock for 8 s, tune it to the next
    ///    free signal (never the beacon, never a signal another RX is on);
    ///    keep a lock while that signal is still in the spectrum.
    ///  - Both: a station that changes its symbol rate is followed (SrFollow).
    ///  - Rotate 30s: move to the next station every 30 s, or straight away
    ///    if the current one disappears from the spectrum.
    /// Tick it every second; it acts at most every 2 s.
    /// </summary>
    public sealed class AutoScan
    {
        public const double BeaconMHz = 10491.5;
        public const int Receivers = LinuxSettings.MaxReceivers;

        public readonly bool[] Enabled = new bool[Receivers];
        public readonly bool[] Rotate = new bool[Receivers];
        /// <summary>Per receiver: 0 ALL, 1 WIDE (1 MS and above), 2 NARROW (500 kS and below).</summary>
        public int[] Band = new int[Receivers];
        /// <summary>Rotate period per receiver, seconds (30, 60 or 120).</summary>
        public int[] RotateSeconds = new[] { 30, 30, 30, 30, 30, 30, 30, 30 };
        public static readonly string[] BandNames = { "ALL", "WIDE", "NARROW" };

        private bool BandAllows(int rx, ScanSignal s)
        {
            int b = rx >= 0 && rx < Band.Length ? Band[rx] : 0;
            return b == 1 ? s.SrMs >= 0.9 : b == 2 ? s.SrMs <= 0.6 : true;
        }
        public readonly string[] State = System.Linq.Enumerable.Repeat("OFF", Receivers).ToArray();

        /// <summary>(rx, downlink kHz, detected kS) — the window snaps the SR and tunes.</summary>
        public event Action<int, long, int> TuneRequested;
        public event Action<int, string> StateChanged;

        private readonly DateTime[] _noLockSince = new DateTime[Receivers];
        private readonly DateTime[] _missingSince = new DateTime[Receivers];
        private readonly DateTime[] _rotationStarted = new DateTime[Receivers];
        private readonly double[] _rotationMHz = new double[Receivers];
        private readonly DateTime[] _lastAutoTune = new DateTime[Receivers];
        private readonly double[] _lastAutoMHz = new double[Receivers];
        private readonly int[] _lastAutoSr = new int[Receivers];
        private readonly opentuner.SrFollow _srFollow = new opentuner.SrFollow(Receivers);
        private int[] _tunedSr;
        private DateTime _lastCheck = DateTime.MinValue;

        public void SetEnabled(int rx, bool on)
        {
            if (rx < 0 || rx >= Receivers) return;
            Enabled[rx] = on;
            if (!on) Rotate[rx] = false;
            ResetReceiver(rx);
            State[rx] = "";
            SetState(rx, on ? "ARMED" : "OFF");
            if (on) _lastCheck = DateTime.MinValue;
            Log.Information("QO100 Auto Scan RX{Rx} {On}", (char)('A' + rx), on);
        }

        /// <summary>Rotate needs Auto Scan, so turning it on turns Auto Scan on too (as Windows).</summary>
        public void SetRotate(int rx, bool on)
        {
            if (rx < 0 || rx >= Receivers) return;
            Rotate[rx] = on;
            _rotationStarted[rx] = DateTime.MinValue;
            if (on && !Enabled[rx]) SetEnabled(rx, true);
            else _lastCheck = DateTime.MinValue;
            Log.Information("QO100 RX{Rx} 30-second rotation {On}", (char)('A' + rx), on);
        }

        private void ResetReceiver(int rx)
        {
            _noLockSince[rx] = _missingSince[rx] = _rotationStarted[rx] = _lastAutoTune[rx] = DateTime.MinValue;
            _rotationMHz[rx] = _lastAutoMHz[rx] = 0;
            _lastAutoSr[rx] = 0;
            _srFollow.Reset(rx);
        }

        /// <param name="signals">Detected signals, or null when there is no recent BATC data.</param>
        /// <param name="status">Latest status per receiver (null if none yet).</param>
        /// <param name="tunedKHz">Frequency each receiver was last asked for (used when no status).</param>
        /// <param name="tunedSr">Symbol rate (kS) each receiver was last asked for.</param>
        public void Tick(DateTime now, bool connected, int receivers, IList<ScanSignal> signals, ReceiverStatus[] status, long[] tunedKHz, int[] tunedSr = null)
        {
            if ((now - _lastCheck).TotalSeconds < 2) return;
            _lastCheck = now;
            _tunedSr = tunedSr;
            receivers = Math.Max(1, Math.Min(Receivers, receivers));
            for (int rx = receivers; rx < Receivers; rx++) if (Enabled[rx]) SetEnabled(rx, false);

            bool any = false;
            for (int rx = 0; rx < receivers; rx++) any |= Enabled[rx];
            if (!any) { for (int rx = 0; rx < Receivers; rx++) SetState(rx, "OFF"); return; }
            if (!connected) { ForEnabled(receivers, "WAITING FOR RX"); return; }
            if (signals == null) { ForEnabled(receivers, "NO BATC DATA"); return; }

            var candidates = signals
                .Where(s => s.MHz > 10490.5 && s.MHz < 10500.0 && Math.Abs(s.MHz - BeaconMHz) > 0.10 && s.SrMs >= 0.065)
                .OrderBy(s => s.MHz).ToList();

            for (int rx = 0; rx < receivers; rx++)
            {
                if (!Enabled[rx]) { SetState(rx, "OFF"); continue; }
                var st = status[rx];
                double currentMHz = st != null && st.FrequencyKHz > 0 ? st.FrequencyKHz / 1000.0 : tunedKHz[rx] / 1000.0;
                bool onBeacon = Math.Abs(currentMHz - BeaconMHz) < 0.15;
                if (candidates.Count == 0)
                {
                    SetState(rx, onBeacon ? "BEACON STANDBY" : "NO SIGNALS");
                    continue;
                }
                if (Rotate[rx]) { RotateTick(rx, now, candidates, receivers, status, currentMHz); continue; }

                // Keep a real lock while its signal is still in the spectrum (the beacon is only standby).
                if (st != null && st.Locked && !onBeacon)
                {
                    bool present = signals.Any(s => Math.Abs(s.MHz - currentMHz) < Math.Max(0.10, s.SrMs / 2.0 + 0.045));
                    if (present || currentMHz < 10490.5 || currentMHz > 10499.5)
                    {
                        _missingSince[rx] = _noLockSince[rx] = DateTime.MinValue;
                        _srFollow.Reset(rx);
                        SetState(rx, "LOCKED");
                        continue;
                    }
                    if (_missingSince[rx] == DateTime.MinValue) _missingSince[rx] = now;
                    if ((now - _missingSince[rx]).TotalSeconds < 12) { SetState(rx, "CHECK SIGNAL"); continue; }
                }
                else _missingSince[rx] = DateTime.MinValue;

                if (!onBeacon && FollowSymbolRate(rx, now, currentMHz, candidates, receivers, status)) continue;
                if (_noLockSince[rx] == DateTime.MinValue) { _noLockSince[rx] = now; SetState(rx, "WAIT"); continue; }
                if ((now - _noLockSince[rx]).TotalSeconds < 8 || (now - _lastAutoTune[rx]).TotalSeconds < 10)
                {
                    SetState(rx, "WAIT");
                    continue;
                }

                var available = candidates.Where(s =>
                    Math.Abs(s.MHz - BeaconMHz) > 0.10 + s.SrMs / 2.0 && !OccupiedByOther(rx, s, receivers, status) && BandAllows(rx, s)).ToList();
                if (available.Count == 0) { SetState(rx, "NO FREE SIGNAL"); continue; }
                var pick = available.FirstOrDefault(s => s.MHz > _lastAutoMHz[rx] + 0.05);
                if (pick.MHz <= 0) pick = available[0];
                Log.Information("QO100 Auto Scan RX{Rx}: trying {MHz:F3} MHz / {Sr} kS", (char)('A' + rx), pick.MHz, Ks(pick));
                _lastAutoMHz[rx] = pick.MHz;
                _lastAutoSr[rx] = Ks(pick);
                _lastAutoTune[rx] = now;
                _srFollow.Reset(rx);
                SetState(rx, "TUNING " + pick.MHz.ToString("0.000", CultureInfo.InvariantCulture));
                Request(rx, pick);
            }
        }

        private void RotateTick(int rx, DateTime now, List<ScanSignal> candidates, int receivers, ReceiverStatus[] status, double tunedMHz)
        {
            // A fresh enable gives the current station a full 30 s first.
            if (_rotationStarted[rx] == DateTime.MinValue)
            {
                _rotationStarted[rx] = now;
                _rotationMHz[rx] = tunedMHz;
            }
            double currentMHz = _rotationMHz[rx];
            bool present = candidates.Any(s => Math.Abs(s.MHz - currentMHz) < Math.Max(0.10, s.SrMs / 2.0 + 0.045));
            if (present) _missingSince[rx] = DateTime.MinValue;
            else if (_missingSince[rx] == DateTime.MinValue) _missingSince[rx] = now;
            bool gone = !present && _missingSince[rx] != DateTime.MinValue && (now - _missingSince[rx]).TotalSeconds >= 2;
            int period = rx < RotateSeconds.Length && (RotateSeconds[rx] == 60 || RotateSeconds[rx] == 120) ? RotateSeconds[rx] : 30;
            int remaining = (int)Math.Ceiling(period - (now - _rotationStarted[rx]).TotalSeconds);
            if (!gone && remaining > 0)
            {
                if (present && FollowSymbolRate(rx, now, currentMHz, candidates, receivers, status)) return;
                SetState(rx, present ? "ROTATE " + remaining + "s" : "CHECK SIGNAL");
                return;
            }
            if (gone) Log.Information("QO100 RX{Rx}: {MHz:F3} MHz has gone; moving on", (char)('A' + rx), currentMHz);

            var available = candidates.Where(s =>
                Math.Abs(s.MHz - BeaconMHz) > 0.10 + s.SrMs / 2.0 &&
                !OccupiedByOther(rx, s, receivers, status) && BandAllows(rx, s) &&
                Math.Abs(s.MHz - currentMHz) > Math.Max(0.10, s.SrMs / 2.0 + 0.05)).ToList();
            if (available.Count == 0) { SetState(rx, gone ? "SIGNAL GONE - SEARCHING" : "NO OTHER STATION"); return; }
            var pick = available.FirstOrDefault(s => s.MHz > currentMHz + 0.05);
            if (pick.MHz <= 0) pick = available[0];
            _rotationMHz[rx] = pick.MHz;
            _rotationStarted[rx] = now;
            _lastAutoMHz[rx] = pick.MHz;
            _lastAutoSr[rx] = Ks(pick);
            _lastAutoTune[rx] = now;
            _srFollow.Reset(rx);
            Log.Information("QO100 RX{Rx} rotating to {MHz:F3} MHz / {Sr} kS for 30 s", (char)('A' + rx), pick.MHz, Ks(pick));
            SetState(rx, "ROTATE TUNING");
            Request(rx, pick);
        }

        /// <summary>
        /// The station on this receiver's frequency came back with another symbol rate, so it never
        /// locks. True = handled here (waiting for the new rate, or tuned to it).
        /// </summary>
        private bool FollowSymbolRate(int rx, DateTime now, double tunedMHz, List<ScanSignal> candidates, int receivers, ReceiverStatus[] status)
        {
            var st = status[rx];
            int old = _tunedSr != null && rx < _tunedSr.Length ? _tunedSr[rx] : 0;
            var on = candidates.Where(s => opentuner.SrFollow.SameStation(s.MHz, s.SrMs, tunedMHz) &&
                                           BandAllows(rx, s) && !OccupiedByOther(rx, s, receivers, status))
                .OrderBy(s => Math.Abs(s.MHz - tunedMHz)).FirstOrDefault();
            var step = _srFollow.Check(rx, now, st != null && st.Locked, old / 1000.0, on.SrMs);
            if (step == opentuner.SrFollow.Step.None) return false;
            if (step == opentuner.SrFollow.Step.Wait) { SetState(rx, "SR CHANGED?"); return true; }
            Log.Information("QO100 RX{Rx}: {MHz:F3} MHz now has {Sr} kS (was {Old}), following", (char)('A' + rx), on.MHz, Ks(on), old);
            _lastAutoMHz[rx] = on.MHz;
            _lastAutoSr[rx] = Ks(on);
            _lastAutoTune[rx] = now;
            _noLockSince[rx] = DateTime.MinValue;      // the new rate gets its time to lock
            SetState(rx, "NEW SR " + Ks(on) + " kS");
            Request(rx, on);
            return true;
        }

        /// <summary>Another receiver is locked on, or Auto Scan has just sent it to, this signal.</summary>
        private bool OccupiedByOther(int rx, ScanSignal c, int receivers, ReceiverStatus[] status)
        {
            for (int other = 0; other < receivers; other++)
            {
                if (other == rx) continue;
                var st = status[other];
                if (st != null && st.Locked && st.FrequencyKHz > 0)
                {
                    double guard = Math.Max(0.10, (c.SrMs + st.SymbolRate / 1000.0) / 2.0 + 0.05);
                    if (Math.Abs(c.MHz - st.FrequencyKHz / 1000.0) < guard) return true;
                }
                if (Enabled[other] && _lastAutoTune[other] != DateTime.MinValue && _lastAutoMHz[other] > 0)
                {
                    double guard = Math.Max(0.10, (c.SrMs + _lastAutoSr[other] / 1000.0) / 2.0 + 0.05);
                    if (Math.Abs(c.MHz - _lastAutoMHz[other]) < guard) return true;
                }
            }
            return false;
        }

        private static int Ks(ScanSignal s) { return (int)Math.Round(s.SrMs * 1000.0); }

        private void Request(int rx, ScanSignal s)
        {
            TuneRequested?.Invoke(rx, (long)Math.Round(s.MHz * 1000.0), Ks(s));
        }

        private void ForEnabled(int receivers, string state)
        {
            for (int rx = 0; rx < Receivers; rx++) SetState(rx, rx < receivers && Enabled[rx] ? state : "OFF");
        }

        private void SetState(int rx, string state)
        {
            if (State[rx] == state) return;
            State[rx] = state;
            StateChanged?.Invoke(rx, state);
        }
    }
}
