using System;
using System.Collections.Generic;
using System.Text;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Finds 188-byte TS packet alignment in a raw byte stream (USB delivers
    /// it unaligned) and reads the service name / provider (SDT) and the
    /// video / audio stream types (PAT, PMT). The Winter Hill and PicoTuner
    /// IP firmware send these in their status; USB tuners do not.
    /// </summary>
    public sealed class TsInspector
    {
        private readonly byte[] _carry = new byte[188 * 2];
        private int _carryLength;
        private byte[] _aligned = new byte[188 * 128];
        private readonly HashSet<int> _pmtPids = new HashSet<int>();

        public string Service = "", Provider = "", Video = "", Audio = "";

        public void Reset()
        {
            _carryLength = 0;
            _pmtPids.Clear();
            Service = Provider = Video = Audio = "";
        }

        /// <summary>Feed raw bytes; whole packets are inspected and passed to <paramref name="stats"/>.</summary>
        public void Feed(byte[] data, int length, TsStats stats)
        {
            int total = _carryLength + length;
            if (_aligned.Length < total) _aligned = new byte[total * 2];
            Buffer.BlockCopy(_carry, 0, _aligned, 0, _carryLength);
            Buffer.BlockCopy(data, 0, _aligned, _carryLength, length);

            int start = FindSync(_aligned, total);
            if (start < 0)
            {
                // Keep the tail in case a packet straddles the next read.
                int keep = Math.Min(total, 187);
                Buffer.BlockCopy(_aligned, total - keep, _carry, 0, keep);
                _carryLength = keep;
                return;
            }
            int p = start;
            int whole = 0;
            while (p + 188 <= total)
            {
                if (_aligned[p] != 0x47)
                {
                    int next = FindSync(_aligned, total, p + 1);
                    if (next < 0) break;
                    p = next;
                    continue;
                }
                Inspect(_aligned, p);
                if (p != start + whole * 188) Buffer.BlockCopy(_aligned, p, _aligned, start + whole * 188, 188);
                whole++;
                p += 188;
            }
            if (whole > 0) stats.AddPackets(_aligned, start, whole);
            _carryLength = Math.Min(total - p, _carry.Length);
            if (_carryLength > 0) Buffer.BlockCopy(_aligned, p, _carry, 0, _carryLength);
        }

        /// <summary>A sync byte that repeats 188 bytes later (or is the last whole packet).</summary>
        private static int FindSync(byte[] b, int length, int from = 0)
        {
            for (int i = from; i + 188 <= length; i++)
                if (b[i] == 0x47 && (i + 188 >= length || b[i + 188] == 0x47)) return i;
            return -1;
        }

        private void Inspect(byte[] b, int p)
        {
            int pid = ((b[p + 1] & 0x1F) << 8) | b[p + 2];
            bool unitStart = (b[p + 1] & 0x40) != 0;
            if (!unitStart || (pid != 0x0000 && pid != 0x0011 && !_pmtPids.Contains(pid))) return;
            int afc = (b[p + 3] >> 4) & 0x03;
            int payload = p + 4;
            if (afc == 2) return;
            if (afc == 3) payload += 1 + b[p + 4];
            if (payload >= p + 188) return;
            int section = payload + 1 + b[payload];   // pointer field
            int end = p + 188;
            if (section + 3 > end) return;
            int table = b[section];
            int length = ((b[section + 1] & 0x0F) << 8) | b[section + 2];
            int sectionEnd = Math.Min(end, section + 3 + length - 4);   // without CRC
            try
            {
                if (pid == 0x0000 && table == 0x00) ParsePat(b, section, sectionEnd);
                else if (pid == 0x0011 && table == 0x42) ParseSdt(b, section, sectionEnd);
                else if (table == 0x02) ParsePmt(b, section, sectionEnd);
            }
            catch (IndexOutOfRangeException) { }
        }

        private void ParsePat(byte[] b, int s, int end)
        {
            for (int i = s + 8; i + 4 <= end; i += 4)
            {
                int program = (b[i] << 8) | b[i + 1];
                int pid = ((b[i + 2] & 0x1F) << 8) | b[i + 3];
                if (program != 0 && _pmtPids.Count < 16) _pmtPids.Add(pid);
            }
        }

        private void ParsePmt(byte[] b, int s, int end)
        {
            int infoLength = ((b[s + 10] & 0x0F) << 8) | b[s + 11];
            string video = "", audio = "";
            for (int i = s + 12 + infoLength; i + 5 <= end;)
            {
                int type = b[i];
                int esInfo = ((b[i + 3] & 0x0F) << 8) | b[i + 4];
                string v = VideoName(type), a = AudioName(type, b, i + 5, esInfo);
                if (v.Length > 0 && video.Length == 0) video = v;
                if (a.Length > 0 && audio.Length == 0) audio = a;
                i += 5 + esInfo;
            }
            if (video.Length > 0) Video = video;
            if (audio.Length > 0) Audio = audio;
        }

        private static string VideoName(int type)
        {
            switch (type)
            {
                case 0x01: case 0x02: return "MPEG-2";
                case 0x10: return "MPEG-4";
                case 0x1B: return "H.264";
                case 0x24: return "H.265";
                case 0x33: return "H.266";
                default: return "";
            }
        }

        private static string AudioName(int type, byte[] b, int desc, int descLength)
        {
            switch (type)
            {
                case 0x03: case 0x04: return "MPA";
                case 0x0F: return "AAC";
                case 0x11: return "AAC LATM";
                case 0x81: return "AC-3";
                case 0x06:
                    // Private data: look for AC-3 / E-AC-3 / Opus descriptors.
                    for (int i = desc; i + 2 <= desc + descLength; i += 2 + b[i + 1])
                    {
                        if (b[i] == 0x6A) return "AC-3";
                        if (b[i] == 0x7A) return "E-AC-3";
                        if (b[i] == 0x05 && b[i + 1] >= 4 && b[i + 2] == 'O' && b[i + 3] == 'p') return "Opus";
                    }
                    return "";
                default: return "";
            }
        }

        private void ParseSdt(byte[] b, int s, int end)
        {
            for (int i = s + 11; i + 5 <= end;)
            {
                int loop = ((b[i + 3] & 0x0F) << 8) | b[i + 4];
                for (int d = i + 5; d + 2 <= i + 5 + loop && d + 2 <= end; d += 2 + b[d + 1])
                {
                    if (b[d] != 0x48) continue;
                    int q = d + 3;
                    int providerLength = b[q];
                    string provider = Text(b, q + 1, providerLength);
                    q += 1 + providerLength;
                    string name = Text(b, q + 1, b[q]);
                    if (name.Length > 0) Service = name;
                    if (provider.Length > 0) Provider = provider;
                    return;
                }
                i += 5 + loop;
            }
        }

        private static string Text(byte[] b, int start, int length)
        {
            if (length <= 0) return "";
            if (b[start] < 0x20) { start++; length--; }   // character table byte
            var sb = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                char c = (char)b[start + i];
                if (c >= 0x20 && c < 0x7F) sb.Append(c);
                else if (c >= 0xA0) sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}
