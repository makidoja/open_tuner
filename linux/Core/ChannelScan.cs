using System;
using System.Collections.Generic;

namespace OpenTuner.Linux.Core
{
    /// <summary>One channel in a receiver's scan list.</summary>
    public class ScanChannel
    {
        public decimal FreqMHz { get; set; }      // the downlink (as the FREQ box)
        public decimal LoMHz { get; set; }        // 0 = no LNB
        public int SrKs { get; set; } = 333;
        public int Rf { get; set; }               // 0 = RF A, 1 = RF B
        public int SettleS { get; set; } = 5;     // how long to look for a lock before the next channel
        public int TailS { get; set; } = 10;      // how long after a signal drops before scanning on

        public ScanChannel Copy()
        {
            return new ScanChannel { FreqMHz = FreqMHz, LoMHz = LoMHz, SrKs = SrKs, Rf = Rf, SettleS = SettleS, TailS = TailS };
        }

        public override string ToString()
        {
            return FreqMHz.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " MHz, " + SrKs + " kS, RF " + (Rf == 1 ? "B" : "A");
        }
    }

    /// <summary>Each receiver's own scan list, and whether it starts scanning when connected.</summary>
    public class ChannelScanSettings
    {
        public const int Receivers = 8;
        public List<ScanChannel>[] Lists { get; set; } = NewLists();
        public bool[] AtStart { get; set; } = new bool[Receivers];

        private static List<ScanChannel>[] NewLists()
        {
            var l = new List<ScanChannel>[Receivers];
            for (int i = 0; i < Receivers; i++) l[i] = new List<ScanChannel>();
            return l;
        }

        /// <summary>After loading: always 8 lists and 8 flags, sane times.</summary>
        public void Fit()
        {
            if (Lists == null || Lists.Length != Receivers)
            {
                var old = Lists;
                Lists = NewLists();
                if (old != null) for (int i = 0; i < Math.Min(old.Length, Receivers); i++) if (old[i] != null) Lists[i] = old[i];
            }
            for (int i = 0; i < Receivers; i++)
            {
                if (Lists[i] == null) Lists[i] = new List<ScanChannel>();
                Lists[i].RemoveAll(c => c == null || c.FreqMHz <= 0 || c.SrKs <= 0);
                foreach (var c in Lists[i])
                {
                    c.SettleS = Math.Max(1, Math.Min(600, c.SettleS));
                    c.TailS = Math.Max(0, Math.Min(3600, c.TailS));
                    c.Rf = c.Rf == 1 ? 1 : 0;
                    if (c.LoMHz < 0) c.LoMHz = 0;
                }
            }
            if (AtStart == null || AtStart.Length != Receivers)
            {
                var old = AtStart;
                AtStart = new bool[Receivers];
                if (old != null) Array.Copy(old, AtStart, Math.Min(old.Length, Receivers));
            }
        }
    }

    /// <summary>
    /// Steps each receiver through its scan list: tune a channel, wait its settle time for a lock,
    /// move on if none. On a lock it stays; when the signal drops it waits the channel's tail time
    /// (staying if the signal comes back) and then scans on from the next channel.
    /// Tick it a few times a second with each receiver's lock.
    /// </summary>
    public sealed class ChannelScanner
    {
        private sealed class Rx
        {
            public List<ScanChannel> List;
            public int Index;
            public DateTime TunedAt, LastLock;
            public bool Holding;
        }

        private readonly Rx[] _rx;
        /// <summary>(rx, channel): tune this receiver to the channel and show it.</summary>
        public event Action<int, ScanChannel> TuneRequested;
        /// <summary>(rx, state): "" when stopped, else e.g. "SCAN 2/5" or "HOLD 2/5".</summary>
        public event Action<int, string> StateChanged;

        public ChannelScanner(int receivers) { _rx = new Rx[receivers]; }

        public bool IsScanning(int rx) { return rx >= 0 && rx < _rx.Length && _rx[rx] != null; }

        public string State(int rx)
        {
            if (!IsScanning(rx)) return "";
            var r = _rx[rx];
            return (r.Holding ? "HOLD " : "SCAN ") + (r.Index + 1) + "/" + r.List.Count;
        }

        public bool Start(int rx, List<ScanChannel> list, DateTime now)
        {
            if (rx < 0 || rx >= _rx.Length || list == null || list.Count == 0) return false;
            var copy = new List<ScanChannel>();
            foreach (var c in list) copy.Add(c.Copy());
            _rx[rx] = new Rx { List = copy, Index = 0 };
            Serilog.Log.Information("Channel scan RX {Rx}: started, {Count} channels", (char)('A' + rx), copy.Count);
            TuneTo(rx, 0, now);
            return true;
        }

        public void Stop(int rx, string why)
        {
            if (!IsScanning(rx)) return;
            _rx[rx] = null;
            Serilog.Log.Information("Channel scan RX {Rx}: stopped ({Why})", (char)('A' + rx), why);
            StateChanged?.Invoke(rx, "");
        }

        public void StopAll(string why)
        {
            for (int i = 0; i < _rx.Length; i++) Stop(i, why);
        }

        private void TuneTo(int rx, int index, DateTime now)
        {
            var r = _rx[rx];
            r.Index = index % r.List.Count;
            r.TunedAt = now;
            r.Holding = false;
            TuneRequested?.Invoke(rx, r.List[r.Index]);
            StateChanged?.Invoke(rx, State(rx));
        }

        /// <summary>locked(rx): the receiver's demodulator is locked now.</summary>
        public void Tick(DateTime now, Func<int, bool> locked)
        {
            for (int rx = 0; rx < _rx.Length; rx++)
            {
                var r = _rx[rx];
                if (r == null) continue;
                var ch = r.List[r.Index];
                // Just after tuning the status can still be the last channel's: don't trust a lock yet.
                bool settling = (now - r.TunedAt).TotalSeconds < 1.5;
                bool isLocked = !settling && locked(rx);
                if (isLocked)
                {
                    r.LastLock = now;
                    if (!r.Holding)
                    {
                        r.Holding = true;
                        Serilog.Log.Information("Channel scan RX {Rx}: lock on {Channel}, holding", (char)('A' + rx), ch);
                        StateChanged?.Invoke(rx, State(rx));
                    }
                    continue;
                }
                if (r.Holding)
                {
                    if ((now - r.LastLock).TotalSeconds >= ch.TailS)
                    {
                        Serilog.Log.Information("Channel scan RX {Rx}: signal gone from {Channel} for {Tail} s, scanning on", (char)('A' + rx), ch, ch.TailS);
                        TuneTo(rx, r.Index + 1, now);
                    }
                }
                else if ((now - r.TunedAt).TotalSeconds >= ch.SettleS)
                    TuneTo(rx, r.Index + 1, now);
            }
        }
    }
}
