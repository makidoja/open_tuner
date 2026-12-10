using System;
using System.Text;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Reads the PSI tables of a received transport stream (PAT, PMT, SDT, NIT) for the
    /// "PIDs" display: transport stream ID, network IDs, service, PMT / PCR / video / audio
    /// PIDs and stream types. Useful to check a transmitter's settings (e.g. DATV TX Expert
    /// Mode). Feed() takes whole 188-byte packets; sections longer than one packet are
    /// gathered. Reset() at each tune.
    /// </summary>
    public sealed class TsPsi
    {
        private readonly object _lock = new object();
        private int _pmtPid = -1;
        private readonly byte[][] _sec = new byte[8192][];
        private readonly int[] _secLen = new int[8192];

        public int TransportStreamId { get; private set; } = -1;
        public int OriginalNetworkId { get; private set; } = -1;
        public int NetworkId { get; private set; } = -1;
        public int ProgramNumber { get; private set; } = -1;
        public int PmtPid { get; private set; } = -1;
        public int PcrPid { get; private set; } = -1;
        public int VideoPid { get; private set; } = -1;
        public string VideoType { get; private set; } = "";
        public int AudioPid { get; private set; } = -1;
        public string AudioType { get; private set; } = "";
        public string ServiceName { get; private set; } = "";
        public string Provider { get; private set; } = "";
        public int Programs { get; private set; }

        public bool HasPat => TransportStreamId >= 0;

        public void Reset()
        {
            lock (_lock)
            {
                TransportStreamId = OriginalNetworkId = NetworkId = ProgramNumber = -1;
                PmtPid = PcrPid = VideoPid = AudioPid = -1;
                VideoType = AudioType = ServiceName = Provider = "";
                Programs = 0;
                _pmtPid = -1;
                Array.Clear(_sec, 0, _sec.Length);
                Array.Clear(_secLen, 0, _secLen.Length);
            }
        }

        /// <summary>One TS packet starting at p[i] (0x47).</summary>
        public void Feed(byte[] p, int i)
        {
            int pid = ((p[i + 1] & 0x1F) << 8) | p[i + 2];
            if (pid != 0 && pid != 0x10 && pid != 0x11 && pid != _pmtPid) return;
            if ((p[i + 1] & 0x80) != 0) return;                 // transport error
            int afc = (p[i + 3] >> 4) & 3;
            if ((afc & 1) == 0) return;
            int pos = i + 4;
            if ((afc & 2) != 0) pos += 1 + p[i + 4];
            int end = i + 188;
            if (pos >= end) return;
            bool start = (p[i + 1] & 0x40) != 0;
            lock (_lock)
            {
                if (start)
                {
                    int pointer = p[pos];
                    pos++;
                    // finish a section that was waiting for this packet
                    if (_sec[pid] != null && pointer > 0) Append(pid, p, pos, Math.Min(pointer, end - pos));
                    pos += pointer;
                    if (pos >= end) return;
                    _sec[pid] = new byte[4096];
                    _secLen[pid] = 0;
                    Append(pid, p, pos, end - pos);
                }
                else if (_sec[pid] != null) Append(pid, p, pos, end - pos);
            }
        }

        private void Append(int pid, byte[] p, int pos, int count)
        {
            byte[] s = _sec[pid];
            int n = Math.Min(count, s.Length - _secLen[pid]);
            if (n <= 0) { _sec[pid] = null; return; }
            Buffer.BlockCopy(p, pos, s, _secLen[pid], n);
            _secLen[pid] += n;
            if (_secLen[pid] < 3) return;
            if (s[0] == 0xFF) { _sec[pid] = null; return; }    // stuffing
            int len = 3 + (((s[1] & 0x0F) << 8) | s[2]);
            if (_secLen[pid] < len) return;
            _sec[pid] = null;
            try { Parse(pid, s, len); } catch { }
        }

        private void Parse(int pid, byte[] s, int len)
        {
            int table = s[0];
            if (len < 12) return;
            int body = len - 4;                                // CRC at the end
            if (pid == 0 && table == 0x00)
            {
                TransportStreamId = (s[3] << 8) | s[4];
                int programs = 0, firstPmt = -1, firstProg = -1;
                for (int j = 8; j + 4 <= body; j += 4)
                {
                    int prog = (s[j] << 8) | s[j + 1];
                    int ppid = ((s[j + 2] & 0x1F) << 8) | s[j + 3];
                    if (prog == 0) continue;                   // NIT
                    programs++;
                    if (firstPmt < 0) { firstPmt = ppid; firstProg = prog; }
                }
                Programs = programs;
                if (firstPmt >= 0 && firstPmt != _pmtPid)
                {
                    _pmtPid = firstPmt; PmtPid = firstPmt; ProgramNumber = firstProg;
                    PcrPid = VideoPid = AudioPid = -1; VideoType = AudioType = "";
                }
            }
            else if (pid == _pmtPid && table == 0x02)
            {
                PcrPid = ((s[8] & 0x1F) << 8) | s[9];
                int infoLen = ((s[10] & 0x0F) << 8) | s[11];
                int j = 12 + infoLen;
                int vPid = -1, aPid = -1, privPid = -1; string vType = "", aType = "";
                while (j + 5 <= body)
                {
                    int type = s[j];
                    int epid = ((s[j + 1] & 0x1F) << 8) | s[j + 2];
                    int esLen = ((s[j + 3] & 0x0F) << 8) | s[j + 4];
                    string name = StreamName(type, s, j + 5, Math.Min(esLen, body - j - 5), out bool video, out bool audio);
                    if (video && vPid < 0) { vPid = epid; vType = name; }
                    if (audio && aPid < 0) { aPid = epid; aType = name; }
                    if (!video && !audio && type == 0x06 && privPid < 0) privPid = epid;
                    j += 5 + esLen;
                }
                // Some encoders send AV1 as private data (0x06) with no AV01 descriptor: with no
                // other video, show that PID as the video.
                if (vPid < 0 && privPid >= 0) { vPid = privPid; vType = "0x06 private (AV1?)"; }
                VideoPid = vPid; VideoType = vType; AudioPid = aPid; AudioType = aType;
            }
            else if (pid == 0x11 && table == 0x42)
            {
                OriginalNetworkId = (s[8] << 8) | s[9];
                int j = 11;
                while (j + 5 <= body)
                {
                    int sid = (s[j] << 8) | s[j + 1];
                    int dLen = ((s[j + 3] & 0x0F) << 8) | s[j + 4];
                    int d = j + 5, dEnd = Math.Min(body, d + dLen);
                    if (ProgramNumber < 0 || sid == ProgramNumber)
                    {
                        while (d + 2 <= dEnd)
                        {
                            int tag = s[d], l = s[d + 1];
                            if (tag == 0x48 && d + 2 + l <= dEnd && l >= 3)
                            {
                                int pl = s[d + 3];
                                Provider = Text(s, d + 4, Math.Min(pl, l - 2));
                                int nPos = d + 4 + pl;
                                if (nPos < d + 2 + l) ServiceName = Text(s, nPos + 1, Math.Min(s[nPos], d + 2 + l - nPos - 1));
                            }
                            d += 2 + l;
                        }
                        break;
                    }
                    j += 5 + dLen;
                }
            }
            else if (pid == 0x10 && table == 0x40)
            {
                NetworkId = (s[3] << 8) | s[4];
            }
        }

        private static string Text(byte[] s, int pos, int len)
        {
            if (len <= 0 || pos < 0 || pos + len > s.Length) return "";
            if (s[pos] < 0x20) { pos++; len--; }               // character table byte
            if (len <= 0) return "";
            return Encoding.GetEncoding(28591).GetString(s, pos, len).Trim();
        }

        private static string StreamName(int type, byte[] s, int d, int len, out bool video, out bool audio)
        {
            video = audio = false;
            switch (type)
            {
                case 0x01: video = true; return "MPEG-1";
                case 0x02: video = true; return "MPEG-2";
                case 0x10: video = true; return "MPEG-4";
                case 0x1B: video = true; return "H.264";
                case 0x24: video = true; return "H.265";
                case 0x33: video = true; return "H.266";
                case 0x03: audio = true; return "MP1/2";
                case 0x04: audio = true; return "MP2";
                case 0x0F: audio = true; return "AAC";
                case 0x11: audio = true; return "AAC-LATM";
                case 0x81: audio = true; return "AC-3";
                case 0x87: audio = true; return "E-AC-3";
            }
            // Private data (0x06): look at the descriptors.
            int end = d + Math.Max(0, len);
            while (d + 2 <= end && d + 2 + s[d + 1] <= end)
            {
                int tag = s[d], l = s[d + 1];
                if (tag == 0x6A) { audio = true; return "AC-3"; }
                if (tag == 0x7A) { audio = true; return "E-AC-3"; }
                if (tag == 0x7C) { audio = true; return "AAC"; }
                if (tag == 0x05 && l >= 4)
                {
                    string id = Encoding.ASCII.GetString(s, d + 2, 4);
                    if (id == "AV01") { video = true; return "AV1"; }
                    if (id == "Opus") { audio = true; return "Opus"; }
                    if (id == "AC-3") { audio = true; return "AC-3"; }
                }
                if (tag == 0x80 && l >= 4 && Encoding.ASCII.GetString(s, d + 2, 4) == "AV01") { video = true; return "AV1"; }
                d += 2 + l;
            }
            return "0x" + type.ToString("X2");
        }

        /// <summary>"256 (0x0100)" or "—".</summary>
        public static string Pid(int pid)
        {
            return pid < 0 ? "—" : pid + " (0x" + pid.ToString("X4") + ")";
        }

        public static string Id(int id)
        {
            return id < 0 ? "—" : id + " (0x" + id.ToString("X4") + ")";
        }
    }
}
