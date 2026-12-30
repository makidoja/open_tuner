using System;

namespace opentuner
{
    internal sealed class ModernTunerDiagnosticSnapshot
    {
        public byte DemodStatus;
        public uint Modcode;
        public byte[,] Constellation;

        // Signal tab meters (MiniTiouner / PicoTuner USB only).
        public bool MetersValid;
        public bool CarrierLock;
        public bool TimingLock;
        public bool FullLock;
        public int CarrierLevel;   // LDI, signed 8-bit
        public int TimingLevel;    // TMGLOCK level, signed 16-bit
        public int RfDbm;
        public int MerTenths;
        public long MeterSequence;
        public DateTime MeterUpdatedUtc;

        // Signal tab values for PicoTuner / WinterHill over IP. The UDP status
        // only carries demod state, MER, D margin and stream details: there is
        // no LNA/AGC/RF power or constellation data in that protocol.
        public bool IpValid;
        public int IpState = -1;          // 0 search, 1 header, 2 DVB-S2, 3 DVB-S
        public double IpMer = double.NaN;
        public double IpDMargin = double.NaN;
        public string IpModcod, IpFrame, IpPilots, IpVideo, IpAudio, IpLnb;
        // Optional extras for IP-style sources that do report them (Longmynd).
        public double IpRfDbm = double.NaN;
        // The SDR on this PC: SR lock (%, from its decoder's state and margin) and C/N from its
        // spectrum (dB); its RF power is approximate (IpRfApprox).
        public double IpSrLock = double.NaN, IpCn = double.NaN;
        public bool IpRfApprox;
        public long IpSequence;
        public DateTime IpUpdatedUtc;

        public ModernTunerDiagnosticSnapshot Copy()
        {
            ModernTunerDiagnosticSnapshot c = (ModernTunerDiagnosticSnapshot)MemberwiseClone();
            if (Constellation != null) c.Constellation = (byte[,])Constellation.Clone();
            return c;
        }
    }

    internal static class ModernTunerDiagnostics
    {
        private static readonly object Sync = new object();
        private static readonly ModernTunerDiagnosticSnapshot[] Snapshots =
            System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(
                System.Linq.Enumerable.Range(0, GlobalDefines.MaxReceivers), i => new ModernTunerDiagnosticSnapshot()));

        // Set on a NIM thread: its tuners 0 / 1 are stored as Unit * 2 + tuner (two USB receivers).
        [ThreadStatic] public static int Unit;

        public static void UpdateDemodStatus(int tuner, byte value)
        {
            tuner += Unit * 2;
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync) Snapshots[tuner].DemodStatus = value;
        }

        public static void UpdateModcode(int tuner, uint value)
        {
            tuner += Unit * 2;
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync) Snapshots[tuner].Modcode = value;
        }

        public static void UpdateConstellation(int tuner, byte[,] value)
        {
            tuner += Unit * 2;
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync) Snapshots[tuner].Constellation = Clone(value);
        }

        private static long meterSequence;
        private static long fastMetersRequestedTicks;

        // Called from the NIM thread at every meter read (fast loop and full status poll).
        public static void UpdateSignalMeters(int tuner, byte dstatus, int carrierLevel,
            int timingLevel, int rfDbm, int merTenths)
        {
            tuner += Unit * 2;
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync)
            {
                ModernTunerDiagnosticSnapshot s = Snapshots[tuner];
                s.MetersValid = true;
                s.CarrierLock = (dstatus & 0x80) != 0;
                s.TimingLock = ((dstatus >> 5) & 0x03) >= 2;
                s.FullLock = (dstatus & 0x08) != 0;
                s.CarrierLevel = carrierLevel;
                s.TimingLevel = timingLevel;
                s.RfDbm = rfDbm;
                s.MerTenths = merTenths;
                s.MeterSequence = ++meterSequence;
                s.MeterUpdatedUtc = DateTime.UtcNow;
            }
        }

        // The Signal tab calls this while it is on screen. The NIM thread only
        // runs its extra fast meter reads while a request is recent, so there is
        // no added USB/I2C traffic when nobody is looking at the meters.
        public static void RequestFastMeters()
        {
            System.Threading.Interlocked.Exchange(ref fastMetersRequestedTicks, DateTime.UtcNow.Ticks);
        }

        public static bool FastMetersRequested
        {
            get
            {
                long ticks = System.Threading.Interlocked.Read(ref fastMetersRequestedTicks);
                return ticks != 0 && (DateTime.UtcNow.Ticks - ticks) < TimeSpan.TicksPerSecond;
            }
        }

        public static ModernTunerDiagnosticSnapshot GetSnapshot(int tuner)
        {
            if (tuner < 0 || tuner >= Snapshots.Length) return null;
            lock (Sync) return Snapshots[tuner].Copy();
        }

        // Called from the WinterHill/PicoTuner UDP status parser for each
        // receiver section. Null arguments mean "not in this packet": keep the
        // previous value, because the firmware can send partial batches.
        public static void UpdateIpStatus(int tuner, int state, string mer, string dMargin, string modcod,
            string frame, string pilots, string video, string audio, string lnb)
        {
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync)
            {
                ModernTunerDiagnosticSnapshot s = Snapshots[tuner];
                bool locked = state == 2 || state == 3;
                s.IpValid = true;
                s.IpState = state;
                if (mer != null) s.IpMer = ParseNumber(mer);
                if (dMargin != null) s.IpDMargin = ParseNumber(dMargin);
                if (modcod != null) s.IpModcod = modcod.Trim();
                if (frame != null) s.IpFrame = frame.Trim();
                if (pilots != null) s.IpPilots = pilots.Trim();
                if (video != null) s.IpVideo = video.Trim();
                if (audio != null) s.IpAudio = audio.Trim();
                if (lnb != null) s.IpLnb = lnb.Trim();
                if (!locked)
                {
                    // Stale stream details from the previous signal are misleading.
                    s.IpMer = double.NaN;
                    s.IpDMargin = double.NaN;
                    s.IpModcod = s.IpFrame = s.IpPilots = s.IpVideo = s.IpAudio = null;
                }
                s.IpSequence = ++meterSequence;
                s.IpUpdatedUtc = DateTime.UtcNow;
            }
        }

        // RF level and constellation for an IP-style source (Longmynd). NaN / null
        // when not available; the Signal tab then shows them as not sent.
        public static void UpdateIpSdrMeters(int tuner, string rfDbm, string srLock, string cn)
        {
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync)
            {
                ModernTunerDiagnosticSnapshot s = Snapshots[tuner];
                s.IpRfDbm = ParseNumber(rfDbm);
                s.IpSrLock = ParseNumber(srLock);
                s.IpCn = ParseNumber(cn);
                s.IpRfApprox = true;
            }
        }

        public static void UpdateIpExtras(int tuner, double rfDbm, byte[,] constellation)
        {
            if (tuner < 0 || tuner >= Snapshots.Length) return;
            lock (Sync)
            {
                ModernTunerDiagnosticSnapshot s = Snapshots[tuner];
                s.IpRfDbm = rfDbm;
                if (constellation != null) s.Constellation = (byte[,])constellation.Clone();
                else if (!s.MetersValid) s.Constellation = null;
            }
        }

        // WinterHill values can carry prefixes or units ("D2.3", "5.3dB").
        private static double ParseNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return double.NaN;
            System.Text.StringBuilder b = new System.Text.StringBuilder();
            foreach (char ch in text.Trim())
            {
                if (char.IsDigit(ch) || ch == '.' || (ch == '-' && b.Length == 0)) b.Append(ch);
                else if (b.Length > 0) break;
            }
            double v;
            return double.TryParse(b.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        public static void Clear()
        {
            lock (Sync)
            {
                for (int i = 0; i < Snapshots.Length; i++)
                {
                    Snapshots[i].DemodStatus = 0;
                    Snapshots[i].Modcode = 0;
                    Snapshots[i].Constellation = null;
                    Snapshots[i].MetersValid = false;
                    Snapshots[i].MeterUpdatedUtc = DateTime.MinValue;
                    Snapshots[i].IpValid = false;
                    Snapshots[i].IpUpdatedUtc = DateTime.MinValue;
                }
            }
        }

        private static byte[,] Clone(byte[,] value)
        {
            if (value == null) return null;
            return (byte[,])value.Clone();
        }
    }
}
