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
        private static readonly Meters[] Latest = { new Meters(), new Meters() };
        private static long _fastRequestedTicks;

        /// <summary>Raised from the NIM thread after each meter read (tuner 0 = RX A).</summary>
        public static event Action<int> MetersUpdated;

        public static void UpdateSignalMeters(int tuner, byte dstatus, int carrierLevel, int timingLevel, int rfDbm, int merTenths)
        {
            if (tuner < 0 || tuner >= Latest.Length) return;
            lock (Sync)
            {
                var m = Latest[tuner];
                m.Dstatus = dstatus; m.Carrier = carrierLevel; m.Timing = timingLevel;
                m.RfDbm = rfDbm; m.MerTenths = merTenths; m.UpdatedUtc = DateTime.UtcNow;
            }
            MetersUpdated?.Invoke(tuner);
        }

        public static Meters Get(int tuner)
        {
            lock (Sync) return Copy(Latest[tuner]);
        }

        private static Meters Copy(Meters m)
        {
            return new Meters { Dstatus = m.Dstatus, Carrier = m.Carrier, Timing = m.Timing, RfDbm = m.RfDbm, MerTenths = m.MerTenths, UpdatedUtc = m.UpdatedUtc };
        }

        public static void Reset()
        {
            lock (Sync) { Latest[0] = new Meters(); Latest[1] = new Meters(); }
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
