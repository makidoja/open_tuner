using System;
using System.Linq;
using System.Threading;
using opentuner.MediaSources;
using opentuner.Utilities;
using Serilog;

namespace opentuner
{
    /// <summary>
    /// Counts transport-stream errors per receiver for the signal report: continuity-counter
    /// jumps (lost packets) and packets flagged with the transport error indicator. Works for
    /// every source, as an extra TS consumer. The count starts again at each tune.
    /// </summary>
    public static class TsErrorMonitor
    {
        private const int Receivers = GlobalDefines.MaxReceivers;
        private static readonly long[] _errors = new long[Receivers];
        private static readonly int[] _resets = new int[Receivers];
        private static int _generation;

        /// <summary>PAT / PMT / SDT / NIT details per receiver (the PIDs tab).</summary>
        public static readonly TsPsi[] Psi = System.Linq.Enumerable.Range(0, GlobalDefines.MaxReceivers).Select(i => new TsPsi()).ToArray();

        public static long Errors(int rx) { return rx >= 0 && rx < Receivers ? Interlocked.Read(ref _errors[rx]) : 0; }

        public static void Reset(int rx)
        {
            if (rx < 0 || rx >= Receivers) return;
            Interlocked.Exchange(ref _errors[rx], 0);
            Psi[rx].Reset();
            Interlocked.Increment(ref _resets[rx]);
        }

        /// <summary>Start counting for the receivers of a newly connected source.</summary>
        public static void Attach(OTSource source)
        {
            int generation = Interlocked.Increment(ref _generation);
            if (source == null) return;
            int count = Math.Min(Receivers, Math.Max(0, source.GetVideoSourceCount()));
            for (int rx = 0; rx < count; rx++)
            {
                Reset(rx);
                var buffer = new CircularBuffer(GlobalDefines.CircularBufferStartingCapacity);
                try { source.RegisterTSConsumer(rx, buffer); }
                catch (Exception ex) { Log.Warning("TS error counter for RX {Rx} not attached: {Err}", rx, ex.Message); continue; }
                int r = rx;
                new Thread(() => Run(r, buffer, generation)) { IsBackground = true, Name = "TS errors RX " + (char)('A' + r) }.Start();
            }
        }

        /// <summary>Stop the counters (on disconnect).</summary>
        public static void Detach() { Interlocked.Increment(ref _generation); }

        private static void Run(int rx, CircularBuffer buffer, int generation)
        {
            byte[] work = new byte[188 * 256];
            int have = 0;
            int[] lastCc = new int[8192];
            for (int i = 0; i < lastCc.Length; i++) lastCc[i] = -1;
            int seenReset = Volatile.Read(ref _resets[rx]);

            while (Volatile.Read(ref _generation) == generation)
            {
                int n = buffer.Dequeue(work, have, work.Length - have);
                if (n == 0) { Thread.Sleep(20); continue; }
                have += n;

                int reset = Volatile.Read(ref _resets[rx]);
                if (reset != seenReset)
                {
                    seenReset = reset;
                    for (int i = 0; i < lastCc.Length; i++) lastCc[i] = -1;
                }

                int pos = 0;
                while (have - pos >= 188)
                {
                    if (work[pos] != 0x47) { pos++; continue; }   // find packet sync
                    Count(rx, work, pos, lastCc);
                    Psi[rx].Feed(work, pos);
                    pos += 188;
                }
                if (pos > 0)
                {
                    Buffer.BlockCopy(work, pos, work, 0, have - pos);
                    have -= pos;
                }
            }
        }

        private static void Count(int rx, byte[] p, int i, int[] lastCc)
        {
            if ((p[i + 1] & 0x80) != 0) { Interlocked.Increment(ref _errors[rx]); return; }   // transport error indicator
            int pid = ((p[i + 1] & 0x1F) << 8) | p[i + 2];
            if (pid == 0x1FFF) return;                                                       // null packets
            int afc = (p[i + 3] >> 4) & 3;
            int cc = p[i + 3] & 0x0F;
            if ((afc & 1) == 0) return;                                                      // no payload: CC does not count
            bool discontinuity = (afc & 2) != 0 && p[i + 4] > 0 && (p[i + 5] & 0x80) != 0;
            int last = lastCc[pid];
            lastCc[pid] = cc;
            if (last < 0 || discontinuity || cc == last) return;                             // first, signalled, or duplicate
            if (cc != ((last + 1) & 0x0F)) Interlocked.Increment(ref _errors[rx]);
        }
    }

    /// <summary>Latest video type and MODCOD per receiver, for the signal report.</summary>
    public static class SigReportExtras
    {
        public const string OldDefaultTemplate = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {SR} - {FREQ}";
        public const string DefaultTemplate = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}";

        private static readonly string[] _codec = new string[GlobalDefines.MaxReceivers];
        private static readonly string[] _modcod = new string[GlobalDefines.MaxReceivers];
        private static readonly string[] _audio = new string[GlobalDefines.MaxReceivers];

        /// <summary>A codec's short name for a report ("H.265", "AAC"), from the decoder's long one
        /// ("H.265 / HEVC (High Efficiency Video Coding)"), after DH1RK's OpenReceiver.</summary>
        public static string ShortCodec(string name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return "";
            string u = n.ToUpperInvariant();
            if (u.Contains("H.266") || u.Contains("VVC")) return "H.266";
            if (u.Contains("H.265") || u.Contains("HEVC")) return "H.265";
            if (u.Contains("H.264") || u.Contains("AVC")) return "H.264";
            if (u.Contains("AV1")) return "AV1";
            if (u.Contains("MPEG-2 VIDEO") || u.Contains("MPEG2VIDEO") || u == "MPEG-2") return "MPEG-2";
            if (u.Contains("E-AC-3") || u.Contains("EAC3")) return "E-AC3";
            if (u.Contains("AC-3") || u.Contains("AC3") || u.Contains("A/52")) return "AC3";
            if (u.Contains("AAC")) return "AAC";
            if (u.Contains("LAYER 2") || u == "MP2" || u.StartsWith("MP2 ")) return "MP2";
            if (u.Contains("LAYER 3") || u == "MP3" || u.StartsWith("MP3 ")) return "MP3";
            if (u.Contains("OPUS")) return "Opus";
            int cut = n.IndexOf(" (", StringComparison.Ordinal);
            if (cut > 0) n = n.Substring(0, cut);
            cut = n.IndexOf(" / ", StringComparison.Ordinal);
            if (cut > 0) n = n.Substring(0, cut);
            return n.Trim();
        }

        public static void Update(int rx, OTSourceData data)
        {
            if (rx < 0 || rx >= GlobalDefines.MaxReceivers || data == null) return;
            if (!string.IsNullOrWhiteSpace(data.video_codec)) _codec[rx] = data.video_codec.Trim();
            if (!string.IsNullOrWhiteSpace(data.audio_codec)) _audio[rx] = data.audio_codec.Trim();
            string mod = (data.modcode ?? "").Trim();
            if (mod.Length == 0 && string.Equals((data.delivery_system ?? "").Trim(), "DVB-S", StringComparison.OrdinalIgnoreCase))
                mod = "QPSK";
            if (mod.Length > 0) _modcod[rx] = mod;
        }

        public static void Clear(int rx)
        {
            if (rx < 0 || rx >= GlobalDefines.MaxReceivers) return;
            _codec[rx] = null; _modcod[rx] = null; _audio[rx] = null;
        }

        public static string Apply(string template, int rx)
        {
            if (string.IsNullOrWhiteSpace(template) || template.Trim() == OldDefaultTemplate) template = DefaultTemplate;
            bool ok = rx >= 0 && rx < GlobalDefines.MaxReceivers;
            string video = ok ? ShortCodec(_codec[rx]) : "";
            string audio = ok ? ShortCodec(_audio[rx]) : "";
            // {CODEC}: "H.265/AAC" (was the decoder's long name); {VCODEC} and {ACODEC} each alone.
            string codec = video.Length > 0 ? (audio.Length > 0 ? video + "/" + audio : video) : "—";
            string modcod = rx >= 0 && rx < GlobalDefines.MaxReceivers && !string.IsNullOrWhiteSpace(_modcod[rx]) ? _modcod[rx] : "—";
            return template
                .Replace("{CODEC}", codec)
                .Replace("{VCODEC}", video.Length > 0 ? video : "—")
                .Replace("{ACODEC}", audio.Length > 0 ? audio : "—")
                .Replace("{MODCOD}", modcod)
                .Replace("{TSERR}", TsErrorMonitor.Errors(rx).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
