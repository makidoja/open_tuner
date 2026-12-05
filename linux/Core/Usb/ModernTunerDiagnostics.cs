using System;
using System.Threading;

namespace opentuner
{
    /// <summary>
    /// Linux side of the hook the shared NimThread.cs calls (on Windows this
    /// feeds the modern Signal tab). Keeps the latest lock-detector readings
    /// per demodulator for the MiniTiouner USB source.
    /// </summary>
    public static class ModernTunerDiagnostics
    {
        public sealed class Meters
        {
            public int Dstatus = -1, Carrier, Timing, RfDbm, MerTenths;
            public DateTime UpdatedUtc;
        }

        private static readonly object Sync = new object();
        // Two USB receivers can run at once (RX A/B and RX C/D): each runs the shared NIM code on
        // its own thread and sets Unit there, so their meters are kept apart (index = unit * 2 + tuner).
        private static readonly Meters[] Latest = { new Meters(), new Meters(), new Meters(), new Meters() };
        [ThreadStatic] public static int Unit;
        private static long _fastRequestedTicks;

        /// <summary>Raised from the NIM thread after each meter read, with the index (unit * 2 + tuner).</summary>
        public static event Action<int> MetersUpdated;

        public static void UpdateSignalMeters(int tuner, byte dstatus, int carrierLevel, int timingLevel, int rfDbm, int merTenths)
        {
            if (tuner < 0 || tuner > 1) return;
            int index = Unit * 2 + tuner;
            if (index < 0 || index >= Latest.Length) return;
            lock (Sync)
            {
                var m = Latest[index];
                m.Dstatus = dstatus; m.Carrier = carrierLevel; m.Timing = timingLevel;
                m.RfDbm = rfDbm; m.MerTenths = merTenths; m.UpdatedUtc = DateTime.UtcNow;
            }
            MetersUpdated?.Invoke(index);
        }

        /// <summary>Meters for index unit * 2 + tuner.</summary>
        public static Meters Get(int index)
        {
            if (index < 0 || index >= Latest.Length) return new Meters();
            lock (Sync) return Copy(Latest[index]);
        }

        private static Meters Copy(Meters m)
        {
            return new Meters { Dstatus = m.Dstatus, Carrier = m.Carrier, Timing = m.Timing, RfDbm = m.RfDbm, MerTenths = m.MerTenths, UpdatedUtc = m.UpdatedUtc };
        }

        public static void Reset(int unit = 0)
        {
            lock (Sync) { Latest[unit * 2] = new Meters(); Latest[unit * 2 + 1] = new Meters(); }
        }

        // Called by the shared TunerStatus setters (NimStatus.cs); the Linux source reads TunerStatus directly.
        public static void UpdateDemodStatus(int tuner, byte value) { }
        public static void UpdateModcode(int tuner, uint value) { }
        public static void UpdateConstellation(int tuner, byte[,] value) { }

        /// <summary>The Signal tab is on screen: the NIM thread adds fast (~40 ms) meter reads for a second.</summary>
        public static void RequestFastMeters()
        {
            Interlocked.Exchange(ref _fastRequestedTicks, DateTime.UtcNow.Ticks);
        }

        public static bool FastMetersRequested
        {
            get
            {
                long ticks = Interlocked.Read(ref _fastRequestedTicks);
                return ticks != 0 && DateTime.UtcNow.Ticks - ticks < TimeSpan.TicksPerSecond;
            }
        }
    }
}
