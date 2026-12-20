using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Last heard and MER history (after DH1RK's OpenReceiver; as the Windows app): every receiver's MER and margin
    /// once a second for the last 10 minutes, and the stations heard (callsign from the service name, frequency,
    /// symbol rate, receiver, best MER, first and last heard), kept in ~/.config/opentuner-m0cke/last_heard.json.
    /// </summary>
    public static class LastHeard
    {
        public const int HistorySeconds = 600;
        private const int MaxStations = 300;

        public struct Sample { public DateTime At; public bool Locked; public float Mer, Margin; }

        public sealed class Station
        {
            public string Callsign { get; set; } = "";
            public double FrequencyMHz { get; set; }
            public int SymbolRateKs { get; set; }
            public int Receiver { get; set; }          // 1..4
            public double BestMer { get; set; }
            public DateTime FirstHeard { get; set; }   // UTC
            public DateTime LastHeard { get; set; }    // UTC
        }

        private static readonly object Sync = new object();
        private static readonly List<Sample>[] History = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(i => new List<Sample>()).ToArray();
        private static readonly DateTime[] LastSample = new DateTime[LinuxSettings.MaxReceivers];
        private static List<Station> _stations;
        private static bool _dirty;
        private static DateTime _lastSave = DateTime.UtcNow;

        private static string FilePath => Path.Combine(LinuxSettings.Folder, "last_heard.json");

        private static void Load()
        {
            if (_stations != null) return;
            try
            {
                _stations = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<List<Station>>(File.ReadAllText(FilePath)) ?? new List<Station>()
                    : new List<Station>();
            }
            catch { _stations = new List<Station>(); }
        }

        private static double Num(string s)
        {
            return double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        }

        /// <summary>From each receiver's status.</summary>
        public static void Record(int rx, ReceiverStatus st)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers || st == null || st.StreamState != null) return;
            DateTime now = DateTime.UtcNow;
            double mer = Num(st.Mer), margin = Num(st.Margin);
            lock (Sync)
            {
                Load();
                if ((now - LastSample[rx]).TotalSeconds >= 1)
                {
                    LastSample[rx] = now;
                    var h = History[rx];
                    h.Add(new Sample { At = now, Locked = st.Locked && !double.IsNaN(mer), Mer = (float)(double.IsNaN(mer) ? 0 : mer), Margin = (float)(double.IsNaN(margin) ? 0 : margin) });
                    int old = 0;
                    while (old < h.Count && (now - h[old].At).TotalSeconds > HistorySeconds) old++;
                    if (old > 0) h.RemoveRange(0, old);
                }

                string call = (st.Service ?? "").Trim();
                if (st.Locked && call.Length > 0 && st.FrequencyKHz > 0)
                {
                    double mhz = st.FrequencyKHz / 1000.0;
                    Station s = _stations.FirstOrDefault(x =>
                        string.Equals(x.Callsign, call, StringComparison.OrdinalIgnoreCase) && Math.Abs(x.FrequencyMHz - mhz) < 0.25);
                    if (s == null)
                    {
                        s = new Station { Callsign = call, FirstHeard = now };
                        _stations.Add(s);
                        if (_stations.Count > MaxStations) _stations.Remove(_stations.OrderBy(x => x.LastHeard).First());
                    }
                    s.FrequencyMHz = mhz;
                    s.SymbolRateKs = st.SymbolRate;
                    s.Receiver = rx + 1;
                    if (!double.IsNaN(mer)) s.BestMer = Math.Max(s.BestMer, mer);
                    s.LastHeard = now;
                    _dirty = true;
                }
                if (_dirty && (now - _lastSave).TotalSeconds > 30) SaveLocked();
            }
        }

        private static void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(LinuxSettings.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_stations, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
            _dirty = false;
            _lastSave = DateTime.UtcNow;
        }

        /// <summary>On closing DATV-OT.</summary>
        public static void Save() { lock (Sync) { if (_dirty) SaveLocked(); } }

        public static Sample[] HistoryOf(int rx) { lock (Sync) return rx >= 0 && rx < LinuxSettings.MaxReceivers ? History[rx].ToArray() : new Sample[0]; }

        public static Station[] Stations() { lock (Sync) { Load(); return _stations.OrderByDescending(s => s.LastHeard).ToArray(); } }

        public static void Clear() { lock (Sync) { Load(); _stations.Clear(); SaveLocked(); } }
    }
}
