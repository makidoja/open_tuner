using System;
using System.Collections.Generic;
using System.Linq;

namespace opentuner
{
    /// <summary>
    /// The SDR's spectrum (frames from sdrwh / sdr-winterhill: levels scaled like BATC's, about 1267 per dB),
    /// made steady for display and click-to-tune: frames averaged over about a second, the trace scaled so the
    /// noise sits near the bottom and the strongest station near the top, and stations held from frame to frame,
    /// each with its -3 dB width snapped to a DATV symbol rate. The same file is used on Windows and Linux.
    /// </summary>
    internal sealed class SdrSpectrum
    {
        public const double LevelsPerDb = 38000.0 / 30.0;
        private const double BeaconMHz = 10491.5, BeaconSrMs = 1.5;
        private static readonly double[] StandardSrMs = { 0.025, 0.033, 0.066, 0.125, 0.25, 0.333, 0.5, 0.75, 1.0, 1.5, 2.0, 3.0, 4.0 };

        private sealed class Station
        {
            public double FreqMHz, SrMs, Db;
            public int Lo, Hi, Peak, Hits;
            public double CandidateSr; public int CandidateCount;
            public DateTime Seen;
        }

        private double[] _avg;
        private double _start = double.NaN, _span = double.NaN;
        private double _range = 15 * LevelsPerDb;
        private readonly List<Station> _stations = new List<Station>();

        public void Reset()
        {
            _avg = null;
            _stations.Clear();
            _start = _span = double.NaN;
        }

        /// <summary>One frame in; out: the trace to draw (BATC-like levels: 65535/1.55 is the top) and the stations.</summary>
        public void Process(ushort[] data, double startMHz, double spanMHz, out ushort[] shown, out List<signal.Sig> stations)
        {
            int n = data.Length;
            bool moved = double.IsNaN(_start) || Math.Abs(startMHz - _start) > 0.001 || Math.Abs(spanMHz - _span) > 0.001;
            if (_avg == null || _avg.Length != n || moved)
            {
                _avg = new double[n];
                for (int i = 0; i < n; i++) _avg[i] = data[i];
                _stations.Clear();
            }
            else
            {
                for (int i = 0; i < n; i++) _avg[i] = 0.8 * _avg[i] + 0.2 * data[i];
            }
            _start = startMHz; _span = spanMHz;

            // Smoothed across frequency (5 bins) for finding stations.
            double[] smooth = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sum = 0; int c = 0;
                for (int k = Math.Max(0, i - 2); k <= Math.Min(n - 1, i + 2); k++) { sum += _avg[k]; c++; }
                smooth[i] = sum / c;
            }
            double[] sorted = (double[])smooth.Clone();
            Array.Sort(sorted);
            double floor = sorted[n / 3];
            double peak = sorted[n - 1 - n / 200];

            Track(Detect(smooth, floor, startMHz, spanMHz), DateTime.UtcNow);

            // Display: noise near the bottom, the strongest station near the top; the range follows slowly.
            double want = Math.Max(10 * LevelsPerDb, (peak - floor) * 1.15);
            _range = want > _range ? want : 0.97 * _range + 0.03 * want;
            shown = new ushort[n];
            for (int i = 0; i < n; i++)
            {
                double v = 0.06 + 0.9 * (_avg[i] - floor) / _range;
                shown[i] = (ushort)Math.Max(0, Math.Min(65535, v * 65535.0 / 1.55));
            }

            stations = _stations.Where(s => s.Hits >= 2).OrderBy(s => s.FreqMHz)
                .Select(s => new signal.Sig(s.Lo, s.Hi, (s.Lo + s.Hi) / 2, s.Peak / 255, s.FreqMHz, (float)s.SrMs, false, (float)s.Db))
                .ToList();
        }

        // Runs more than 3 dB above the noise (the trace is averaged in time and frequency). A station's width
        // is measured from its plateau (the typical level across it), not its highest point: a weak wide station
        // often has a narrow spike on top, which made a 500 kS station look like 33 kS.
        private static List<Station> Detect(double[] d, double floor, double startMHz, double spanMHz)
        {
            var list = new List<Station>();
            double threshold = floor + 3 * LevelsPerDb;
            double binMHz = spanMHz / d.Length;
            int i = 0;
            while (i < d.Length)
            {
                if (d[i] < threshold) { i++; continue; }
                int a = i;
                while (i < d.Length && d[i] >= threshold) i++;
                int b = i - 1;
                if (b - a + 1 < 2) continue;
                double[] run = new double[b - a + 1];
                Array.Copy(d, a, run, 0, run.Length);
                Array.Sort(run);
                double plateau = run[(int)(run.Length * 0.7)];
                double peakLevel = run[run.Length - 1];
                if (plateau - floor < 4 * LevelsPerDb) continue;   // a box only for a station 4 dB or more above the noise
                double edge = Math.Max(threshold, plateau - 3 * LevelsPerDb);
                int lo = a, hi = b;
                while (lo < hi && d[lo] < edge) lo++;
                while (hi > lo && d[hi] < edge) hi--;
                double width = (hi - lo + 1) * binMHz;
                double sr = StandardSrMs[0];
                foreach (double c in StandardSrMs)
                    if (Math.Abs(Math.Log(c / width)) < Math.Abs(Math.Log(sr / width))) sr = c;
                double freq = startMHz + (lo + hi + 1) / 2.0 * binMHz;
                double loMHz = startMHz + lo * binMHz, hiMHz = startMHz + (hi + 1) * binMHz;
                // QO-100's beacon (10491.5 MHz, 1500 kS) sits at the low edge of an SDR's capture, where the
                // SDR's own filter cuts part of it: it looked like 1000 kS at 10491.7. Shown, and tuned, as it is.
                if (loMHz < BeaconMHz + 0.3 && hiMHz > BeaconMHz - 0.3 && hiMHz < BeaconMHz + 1.2 && width > 0.4)
                {
                    freq = BeaconMHz; sr = BeaconSrMs;
                }
                list.Add(new Station
                {
                    FreqMHz = freq,
                    SrMs = sr, Lo = lo, Hi = hi, Peak = (int)peakLevel,
                    Db = (plateau - floor) / LevelsPerDb
                });
            }
            return list;
        }

        // Each station keeps its box: its frequency moves only a little each frame, its symbol rate changes after
        // three frames that agree on a new one, it shows after two frames and goes after 2 s unseen.
        private void Track(List<Station> found, DateTime now)
        {
            foreach (Station f in found)
            {
                Station m = null;
                foreach (Station s in _stations)
                    if (Math.Abs(s.FreqMHz - f.FreqMHz) < Math.Max(0.02, Math.Max(s.SrMs, f.SrMs) / 2) &&
                        (m == null || Math.Abs(s.FreqMHz - f.FreqMHz) < Math.Abs(m.FreqMHz - f.FreqMHz)))
                        m = s;
                if (m == null)
                {
                    f.Hits = 1; f.Seen = now; f.CandidateSr = f.SrMs;
                    _stations.Add(f);
                    continue;
                }
                m.FreqMHz = 0.8 * m.FreqMHz + 0.2 * f.FreqMHz;
                m.Lo = f.Lo; m.Hi = f.Hi; m.Peak = f.Peak;
                m.Db = 0.8 * m.Db + 0.2 * f.Db;
                m.Hits = Math.Min(m.Hits + 1, 100);
                m.Seen = now;
                if (Math.Abs(f.SrMs - m.SrMs) < 1e-6) m.CandidateCount = 0;
                else if (Math.Abs(f.SrMs - m.CandidateSr) < 1e-6)
                {
                    if (++m.CandidateCount >= 3 || m.Hits <= 3) { m.SrMs = f.SrMs; m.CandidateCount = 0; }
                }
                else { m.CandidateSr = f.SrMs; m.CandidateCount = 1; }
            }
            _stations.RemoveAll(s => (now - s.Seen).TotalSeconds > 2);
            // Two boxes that grew into each other: keep the stronger.
            _stations.Sort((x, y) => x.FreqMHz.CompareTo(y.FreqMHz));
            for (int i = _stations.Count - 1; i > 0; i--)
            {
                Station a = _stations[i - 1], b = _stations[i];
                if (b.FreqMHz - a.FreqMHz < Math.Max(a.SrMs, b.SrMs) / 2)
                    _stations.RemoveAt(a.Db >= b.Db ? i : i - 1);
            }
        }
    }
}
