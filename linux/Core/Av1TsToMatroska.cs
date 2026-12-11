// Ported from DH1RK's OpenTuner (https://github.com/DH1RK/open_tuner, branch R01.02, issues #305/#306/#310/#312), GPL-3.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Serilog;

namespace OpenTuner.Linux.Core
{
    // AV1 in a transport stream for the FFMPEG player (issue #306). FFmpeg's mpegts demuxer does not know the AV1 private
    // stream (PES stream type 0x06 with the registration descriptor "AV01"), it reports the PID as data and the player has
    // sound but no picture. This class reads the transport stream, finds the AV1 video and the audio and writes them
    // as a Matroska stream that FFmpeg reads (live: segment and clusters of unknown size).
    //
    //   Push(TS bytes)  ->  Decision (Undecided -> Av1 or Other)  ->  Output (Matroska chunks)
    //
    // Only the form of FFmpeg's muxer is converted: every video PES is one temporal unit of OBUs with size fields (the
    // start code form of the AOM draft is not supported). Audio (#312): AAC as ADTS (stream type 0x0F), MPEG audio MP2 / MP3
    // (0x03 / 0x04), AC-3 (0x81, or private data with the AC-3 descriptor) and Opus (private data with the "Opus"
    // registration descriptor). One PES holds several frames.
    public class Av1TsToMatroska
    {
        public enum DecisionKind { Undecided, Av1, Other }

        public DecisionKind Decision { get; private set; } = DecisionKind.Undecided;

        // Matroska chunks, in order. Empty until the first key frame with a sequence header (and the audio format) is seen.
        public readonly ConcurrentQueue<byte[]> Output = new ConcurrentQueue<byte[]>();

        public int VideoPid { get; private set; } = -1;
        public int AudioPid { get; private set; } = -1;

        private const int TsSize = 188;
        private const long PtsRange = 1L << 33;

        // TS packets are cut at 188 bytes, the input may be any size
        private readonly byte[] _carry = new byte[TsSize];
        private int _carry_len = 0;

        private int _pmt_pid = -1;

        private enum AudioKind { None, Aac, Mpeg, Ac3, Opus }

        // Some encoders send the AV1 as private data (stream type 0x06) without the "AV01" registration descriptor. Such a PID
        // (no descriptor at all) is a candidate: the first PES decides, AV1 if it starts with a temporal delimiter and a valid OBU
        private int _candidate_pid = -1;

        private class PesAssembler
        {
            public readonly MemoryStream Data = new MemoryStream();
            public bool Active;
            public int ExpectedLength;      // PES packet length + 6, 0 = unbounded
        }

        private readonly PesAssembler _video = new PesAssembler();
        private readonly PesAssembler _audio = new PesAssembler();

        // Matroska output state
        private bool _header_written = false;
        private bool _stopped = false;
        private byte[] _sequence_header;                // the OBU, complete with header and size field
        private int _width, _height;
        private bool _have_audio_config = false;
        private bool _audio_in_header = false;
        private byte[] _audio_codec_private;           // AAC: AudioSpecificConfig, Opus: OpusHead, else null
        private string _audio_codec_id;                // Matroska codec id
        private AudioKind _audio_kind = AudioKind.None;
        private int _opus_channels = 2;
        private byte[] _audio_carry = new byte[0];      // start of a frame that continues in the next PES
        private long _audio_next_time;                  // time of the frame in _audio_carry
        private int _audio_rate, _audio_channels;
        private long _first_seq_header_time_ms = -1;
        private long _last_video_pts = -1;
        private long _last_audio_pts = -1;
        private long _video_pts_unwrapped = 0;
        private long _audio_pts_unwrapped = 0;
        private long _base_pts = -1;                    // 90 kHz, unwrapped, time zero of the output
        private long _cluster_time_ms = -1;
        private bool _waiting_for_key = true;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        // a video TU waits here until the header can be written (the audio format must be known as well)
        private byte[] _pending_key_tu;
        private long _pending_key_pts;

        public long VideoUnits { get; private set; }
        public long AudioFrames { get; private set; }
        public long DroppedUnits { get; private set; }

        public void Push(byte[] data, int offset, int count)
        {
            if (_stopped)
                return;

            int end = offset + count;
            int p = offset;

            while (p < end)
            {
                if (_carry_len > 0)
                {
                    int take = Math.Min(TsSize - _carry_len, end - p);
                    Buffer.BlockCopy(data, p, _carry, _carry_len, take);
                    _carry_len += take;
                    p += take;
                    if (_carry_len == TsSize)
                    {
                        if (_carry[0] == 0x47)
                            HandlePacket(_carry, 0);
                        // no sync: the packet is dropped, the search for the next 0x47 goes on in the new bytes
                        _carry_len = 0;
                    }
                    continue;
                }

                if (data[p] != 0x47)
                {
                    p++;
                    continue;
                }

                if (end - p >= TsSize)
                {
                    HandlePacket(data, p);
                    p += TsSize;
                }
                else
                {
                    _carry_len = end - p;
                    Buffer.BlockCopy(data, p, _carry, 0, _carry_len);
                    p = end;
                }
            }
        }

        private void HandlePacket(byte[] d, int o)
        {
            if ((d[o + 1] & 0x80) != 0)          // transport error indicator
                return;

            int pid = ((d[o + 1] & 0x1F) << 8) | d[o + 2];
            bool pusi = (d[o + 1] & 0x40) != 0;
            int afc = (d[o + 3] >> 4) & 3;
            int payload = o + 4;
            if ((afc & 2) != 0)
                payload += 1 + d[o + 4];
            if ((afc & 1) == 0 || payload >= o + TsSize)
                return;

            int payload_len = o + TsSize - payload;

            if (pid == 0)
            {
                if (_pmt_pid < 0)
                    ReadPat(d, payload, payload_len, pusi);
                return;
            }

            if (pid == _pmt_pid && Decision == DecisionKind.Undecided)
            {
                ReadPmt(d, payload, payload_len, pusi);
                return;
            }

            if (Decision == DecisionKind.Undecided && pid == _candidate_pid && pusi)
            {
                CheckCandidate(d, payload, payload_len);
                return;
            }

            if (Decision != DecisionKind.Av1)
                return;

            if (pid == VideoPid)
                HandlePes(_video, d, payload, payload_len, pusi, true);
            else if (pid == AudioPid)
                HandlePes(_audio, d, payload, payload_len, pusi, false);
        }

        // ---- tables

        private void ReadPat(byte[] d, int p, int len, bool pusi)
        {
            if (!pusi || len < 1)
                return;
            p += 1 + d[p];                      // pointer field
            if (p + 8 > d.Length)
                return;
            if (d[p] != 0x00)
                return;
            int section_length = ((d[p + 1] & 0x0F) << 8) | d[p + 2];
            int pos = p + 8;
            int end = Math.Min(p + 3 + section_length - 4, d.Length);
            while (pos + 4 <= end)
            {
                int program = (d[pos] << 8) | d[pos + 1];
                int pid = ((d[pos + 2] & 0x1F) << 8) | d[pos + 3];
                if (program != 0)
                {
                    _pmt_pid = pid;
                    return;
                }
                pos += 4;
            }
        }

        private void ReadPmt(byte[] d, int p, int len, bool pusi)
        {
            // a PMT of up to one TS packet (a service with video and audio)
            if (!pusi || len < 1)
                return;
            int limit = p + len;
            p += 1 + d[p];
            if (p + 12 > limit || d[p] != 0x02)
                return;

            int section_length = ((d[p + 1] & 0x0F) << 8) | d[p + 2];
            int section_end = p + 3 + section_length - 4;     // without the CRC
            if (section_end > limit)
                return;                                       // the PMT continues in the next packet: not handled, the next repetition is no better

            int program_info = ((d[p + 10] & 0x0F) << 8) | d[p + 11];
            int pos = p + 12 + program_info;

            int video = -1, audio = -1, candidate = -1;
            string unsupported_audio = null;
            while (pos + 5 <= section_end)
            {
                int stream_type = d[pos];
                int es_pid = ((d[pos + 1] & 0x1F) << 8) | d[pos + 2];
                int es_info = ((d[pos + 3] & 0x0F) << 8) | d[pos + 4];
                int desc = pos + 5;
                int desc_end = Math.Min(desc + es_info, section_end);

                bool av01 = TsAudioTypes.HasRegistration(d, desc, desc_end, "AV01");

                if (stream_type == 0x06 && av01 && video < 0)
                    video = es_pid;
                else if (stream_type == 0x06 && es_info == 0 && candidate < 0)
                    candidate = es_pid;
                else if (audio < 0)
                {
                    int type = TsAudioTypes.AudioStreamType((byte)stream_type, d, desc, desc_end);
                    AudioKind kind = AudioKind.None;
                    switch (type)
                    {
                        case 0x0F: kind = AudioKind.Aac; break;
                        case 0x03: case 0x04: kind = AudioKind.Mpeg; break;
                        case 0x81: kind = AudioKind.Ac3; break;
                        case TsAudioTypes.StreamTypeOpus:
                            int channels = OpusChannels(d, desc, desc_end);
                            if (channels <= 2)
                            {
                                kind = AudioKind.Opus;
                                _opus_channels = channels;
                            }
                            break;
                    }

                    if (kind != AudioKind.None)
                    {
                        audio = es_pid;
                        _audio_kind = kind;
                    }
                    else if (TsAudioTypes.AudioTypeName(type) != null)
                    {
                        unsupported_audio = TsAudioTypes.AudioTypeName(type) + " on PID 0x" + es_pid.ToString("X4");
                    }
                }

                pos += 5 + es_info;
            }

            if (audio < 0 && unsupported_audio != null && (video >= 0 || candidate >= 0))
                Log.Information("AV1 converter: audio " + unsupported_audio + " is not supported, picture only");

            if (video >= 0)
            {
                VideoPid = video;
                AudioPid = audio;
                Decision = DecisionKind.Av1;
                Log.Information("AV1 converter: AV1 on PID 0x" + video.ToString("X4") + ", " + AudioLogText() + ", converting to Matroska");
            }
            else if (candidate >= 0)
            {
                _candidate_pid = candidate;
                AudioPid = audio;               // kept for CheckCandidate
            }
            else
            {
                Decision = DecisionKind.Other;
            }
        }

        private string AudioLogText()
        {
            return AudioPid >= 0 ? _audio_kind + " audio on PID 0x" + AudioPid.ToString("X4") : "no audio";
        }

        // channels of an Opus stream from the DVB extension descriptor (0x7F, extension 0x80), 2 if there is none
        private static int OpusChannels(byte[] d, int desc, int desc_end)
        {
            for (int i = desc; i + 4 <= desc_end; i += 2 + d[i + 1])
            {
                if (d[i] == 0x7F && d[i + 1] >= 2 && d[i + 2] == 0x80)
                    return d[i + 3] == 0 ? 2 : d[i + 3];      // 0 = dual mono
            }
            return 2;
        }

        // first bytes of a PES of the candidate PID: header, then "12 00" (temporal delimiter with size 0) and an OBU header
        private void CheckCandidate(byte[] d, int p, int len)
        {
            if (len < 16 || d[p] != 0 || d[p + 1] != 0 || d[p + 2] != 1)
                return;
            int start = p + 9 + d[p + 8];
            if (start + 3 > p + len)
                return;

            bool av1 = false;
            if (d[start] == 0x12 && d[start + 1] == 0x00)
            {
                int header = d[start + 2];
                int type = (header >> 3) & 0x0F;
                // forbidden bit 0, size field present, a type that can follow a temporal delimiter
                av1 = (header & 0x80) == 0 && (header & 0x02) != 0 && (type == 1 || type == 3 || type == 6 || type == 7);
            }

            if (av1)
            {
                VideoPid = _candidate_pid;
                Decision = DecisionKind.Av1;
                Log.Information("AV1 converter: AV1 on PID 0x" + VideoPid.ToString("X4") + " without AV01 descriptor (private data, OBUs after a temporal delimiter), "
                                + AudioLogText() + ", converting to Matroska");
            }
            else
            {
                Decision = DecisionKind.Other;
            }
        }

        // ---- PES

        private void HandlePes(PesAssembler pes, byte[] d, int p, int len, bool pusi, bool is_video)
        {
            if (pusi)
            {
                Flush(pes, is_video);       // an unbounded PES ends with the next one
                pes.Data.SetLength(0);
                pes.Active = false;

                if (len < 9 || d[p] != 0 || d[p + 1] != 0 || d[p + 2] != 1)
                    return;

                int pes_length = (d[p + 4] << 8) | d[p + 5];
                pes.ExpectedLength = pes_length == 0 ? 0 : pes_length + 6;
                pes.Active = true;
            }
            else if (!pes.Active)
            {
                return;                     // the start of this PES was not seen
            }

            pes.Data.Write(d, p, len);

            if (pes.ExpectedLength > 0 && pes.Data.Length >= pes.ExpectedLength)
            {
                Flush(pes, is_video);
                pes.Data.SetLength(0);
                pes.Active = false;
            }
        }

        private void Flush(PesAssembler pes, bool is_video)
        {
            if (!pes.Active || pes.Data.Length < 9)
                return;

            byte[] buffer = pes.Data.GetBuffer();
            int length = (int)pes.Data.Length;
            if (pes.ExpectedLength > 0 && length > pes.ExpectedLength)
                length = pes.ExpectedLength;

            int flags = buffer[7];
            int header_len = buffer[8];
            int payload_start = 9 + header_len;
            if (payload_start > length)
                return;

            long pts = -1;
            if ((flags & 0x80) != 0 && header_len >= 5)
            {
                pts = ((long)(buffer[9] & 0x0E) << 29) | ((long)buffer[10] << 22) | ((long)(buffer[11] & 0xFE) << 14)
                      | ((long)buffer[12] << 7) | ((long)buffer[13] >> 1);
            }

            if (pts < 0)
                return;

            try
            {
                if (is_video)
                    HandleVideoUnit(buffer, payload_start, length, pts);
                else
                    HandleAudioPes(buffer, payload_start, length, pts);
            }
            catch (Exception ex)
            {
                Log.Warning("AV1 converter: " + (is_video ? "video" : "audio") + " unit dropped: " + ex.Message);
            }
        }

        private static long Unwrap(long pts, ref long last, ref long unwrapped)
        {
            if (last < 0)
            {
                unwrapped = pts;
            }
            else
            {
                long delta = pts - last;
                if (delta < -PtsRange / 2)
                    delta += PtsRange;
                else if (delta > PtsRange / 2)
                    delta -= PtsRange;
                unwrapped += delta;
            }
            last = pts;
            return unwrapped;
        }

        // ---- video

        private void HandleVideoUnit(byte[] d, int start, int end, long pts)
        {
            long time = Unwrap(pts, ref _last_video_pts, ref _video_pts_unwrapped);

            // temporal unit = OBUs with size fields: remove the temporal delimiter, look for the sequence header
            var unit = new MemoryStream(end - start);
            byte[] sequence_header = null;
            int p = start;
            while (p < end)
            {
                int obu_start = p;
                int header = d[p++];
                if ((header & 0x80) != 0)
                    throw new InvalidDataException("no OBU");
                int type = (header >> 3) & 0x0F;
                if ((header & 0x04) != 0)
                    p++;
                if ((header & 0x02) == 0)
                    throw new InvalidDataException("OBU without size field (start code form not supported)");

                long size = 0;
                for (int i = 0; i < 8 && p < end; i++)
                {
                    int b = d[p++];
                    size |= (long)(b & 0x7F) << (7 * i);
                    if ((b & 0x80) == 0)
                        break;
                }
                int obu_end = (int)(p + size);
                if (obu_end > end)
                    throw new InvalidDataException("OBU runs over the end of the PES");

                if (type == 2)
                {
                    // temporal delimiter: not in Matroska
                }
                else
                {
                    unit.Write(d, obu_start, obu_end - obu_start);
                    if (type == 1)
                    {
                        sequence_header = new byte[obu_end - obu_start];
                        Buffer.BlockCopy(d, obu_start, sequence_header, 0, sequence_header.Length);
                    }
                }
                p = obu_end;
            }

            if (unit.Length == 0)
                return;

            VideoUnits++;
            bool key = sequence_header != null;
            byte[] tu = unit.ToArray();

            if (!_header_written)
            {
                if (!key)
                {
                    DroppedUnits++;         // the start is in the middle of a GOP: wait for a sequence header
                    return;
                }

                if (!TryReadFormat(sequence_header))
                    return;

                _sequence_header = sequence_header;
                _pending_key_tu = tu;
                _pending_key_pts = time;
                if (_first_seq_header_time_ms < 0)
                    _first_seq_header_time_ms = _clock.ElapsedMilliseconds;

                // the audio format comes from the first audio frame; without audio for 3 s the picture starts alone
                if (_have_audio_config || AudioPid < 0 || _clock.ElapsedMilliseconds - _first_seq_header_time_ms > 3000)
                    StartOutput();
                return;
            }

            if (_waiting_for_key && !key)
            {
                DroppedUnits++;
                return;
            }
            _waiting_for_key = false;

            WriteBlock(1, time, key, tu, 0, tu.Length, key);
        }

        // width / height / profile of the sequence header (OBU with header and size field)
        private int _seq_profile, _seq_level, _seq_tier;

        private bool TryReadFormat(byte[] obu)
        {
            // the size is read by the TS analysis code as well
            int header_len = 1 + ((obu[0] & 0x04) != 0 ? 1 : 0);
            int p = header_len;
            while (p < obu.Length && (obu[p] & 0x80) != 0)
                p++;
            p++;

            if (!Av1SequenceHeader.TryReadSize(obu, 0, obu.Length, out int width, out int height) || width <= 0 || height <= 0)
                return false;

            _width = width;
            _height = height;

            // seq_profile (3), still_picture (1), reduced_still_picture_header (1), then the first operating point
            var bits = new BitReader(obu, p, obu.Length);
            _seq_profile = (int)bits.Read(3);
            bits.Read(1);
            int reduced = (int)bits.Read(1);
            _seq_level = 0;
            _seq_tier = 0;
            if (reduced != 0)
            {
                _seq_level = (int)bits.Read(5);
            }
            else
            {
                int timing_info = (int)bits.Read(1);
                int decoder_model_info_present = 0;
                if (timing_info != 0)
                {
                    bits.Read(32);
                    bits.Read(32);
                    if (bits.Read(1) != 0)
                    {
                        // uvlc: num_ticks_per_picture_minus_1
                        int zeros = 0;
                        while (zeros < 32 && bits.Read(1) == 0)
                            zeros++;
                        if (zeros < 32)
                            bits.Read(zeros);
                    }
                    decoder_model_info_present = (int)bits.Read(1);
                    if (decoder_model_info_present != 0)
                    {
                        bits.Read(5);
                        bits.Read(32);
                        bits.Read(5);
                        bits.Read(5);
                    }
                }
                bits.Read(1);                     // initial_display_delay_present_flag
                bits.Read(5);                     // operating_points_cnt_minus_1
                bits.Read(12);                    // operating_point_idc[0]
                _seq_level = (int)bits.Read(5);
                if (_seq_level > 7)
                    _seq_tier = (int)bits.Read(1);
            }

            if (bits.Overrun)
            {
                _seq_profile = 0;
                _seq_level = 8;
                _seq_tier = 0;
            }

            return true;
        }

        // ---- audio

        private void HandleAudioPes(byte[] d, int start, int end, long pts)
        {
            long time = Unwrap(pts, ref _last_audio_pts, ref _audio_pts_unwrapped);

            if (_audio_kind != AudioKind.Aac)
            {
                HandleFramedAudio(d, start, end, time);
                return;
            }

            int p = start;
            int index = 0;
            while (p + 7 <= end)
            {
                if (d[p] != 0xFF || (d[p + 1] & 0xF0) != 0xF0)
                {
                    p++;                                      // out of step: search the next ADTS header
                    continue;
                }

                bool protection_absent = (d[p + 1] & 0x01) != 0;
                int profile = (d[p + 2] >> 6) & 3;            // object type - 1
                int rate_index = (d[p + 2] >> 2) & 0x0F;
                int channels = ((d[p + 2] & 1) << 2) | (d[p + 3] >> 6);
                int frame_len = ((d[p + 3] & 3) << 11) | (d[p + 4] << 3) | (d[p + 5] >> 5);
                int header = protection_absent ? 7 : 9;

                if (frame_len < header || p + frame_len > end || rate_index >= AacRates.Length)
                    break;

                if (!_have_audio_config)
                {
                    _audio_rate = AacRates[rate_index];
                    _audio_channels = channels == 0 ? 2 : channels;
                    int object_type = profile + 1;
                    // AudioSpecificConfig: object type (5), frequency index (4), channel configuration (4), 3 bits 0
                    int asc = (object_type << 11) | (rate_index << 7) | (channels << 3);
                    _audio_codec_private = new byte[] { (byte)(asc >> 8), (byte)asc };
                    _audio_codec_id = "A_AAC";
                    AudioFormatKnown();
                }

                if (_header_written && _audio_in_header && !_waiting_for_key)
                {
                    long frame_time = time + (long)index * 1024 * 90000 / Math.Max(1, _audio_rate);
                    if (frame_time >= _base_pts)
                    {
                        WriteBlock(2, frame_time, true, d, p + header, frame_len - header, false);
                        AudioFrames++;
                    }
                }

                index++;
                p += frame_len;
            }
        }

        private void AudioFormatKnown()
        {
            _have_audio_config = true;
            Log.Information("AV1 converter: audio " + _audio_codec_id + " " + _audio_rate + " Hz, " + _audio_channels + " channel(s)");

            if (!_header_written && _pending_key_tu != null)
                StartOutput();
        }

        // one frame in the audio data: Skip bytes in front of the Length bytes that go to the player, Total bytes in all
        private struct AudioFrame
        {
            public int Skip, Length, Total, Samples, Rate, Channels;
            public string CodecId;
        }

        private enum FrameResult { Ok, NeedMore, NoFrame }

        // MPEG audio, AC-3 and Opus: a frame may continue in the next PES. "time" is the PTS of this PES, it belongs to the
        // first frame that starts in it.
        private void HandleFramedAudio(byte[] d, int start, int end, long time)
        {
            int carried = _audio_carry.Length;
            byte[] data = new byte[carried + end - start];
            Buffer.BlockCopy(_audio_carry, 0, data, 0, carried);
            Buffer.BlockCopy(d, start, data, carried, end - start);

            long frame_time = _audio_next_time;
            bool pts_used = false;
            int p = 0;

            while (p < data.Length)
            {
                FrameResult result = _audio_kind == AudioKind.Mpeg ? ReadMpegAudio(data, p, out AudioFrame frame)
                                   : _audio_kind == AudioKind.Ac3 ? ReadAc3(data, p, out frame)
                                   : ReadOpus(data, p, out frame);

                if (result == FrameResult.NoFrame)
                {
                    p++;
                    continue;
                }
                if (result == FrameResult.NeedMore)
                    break;

                if (!pts_used && p >= carried)
                {
                    frame_time = time;
                    pts_used = true;
                }

                if (!_have_audio_config)
                {
                    _audio_rate = frame.Rate;
                    _audio_channels = frame.Channels;
                    _audio_codec_id = frame.CodecId;
                    _audio_codec_private = _audio_kind == AudioKind.Opus ? BuildOpusHead(frame.Channels) : null;
                    AudioFormatKnown();
                }

                if (_header_written && _audio_in_header && !_waiting_for_key && frame_time >= _base_pts)
                {
                    WriteBlock(2, frame_time, true, data, p + frame.Skip, frame.Length, false);
                    AudioFrames++;
                }

                frame_time += (long)frame.Samples * 90000 / frame.Rate;
                p += frame.Total;
            }

            int rest = data.Length - p;
            _audio_carry = new byte[rest > 65536 ? 0 : rest];
            Buffer.BlockCopy(data, p, _audio_carry, 0, _audio_carry.Length);
            _audio_next_time = frame_time;
        }

        // kbit/s by the bit rate index
        private static readonly int[] Mpeg1Layer1 = { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 };
        private static readonly int[] Mpeg1Layer2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 };
        private static readonly int[] Mpeg1Layer3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        private static readonly int[] Mpeg2Layer1 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 };
        private static readonly int[] Mpeg2Layer23 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };
        private static readonly int[] Mpeg1Rates = { 44100, 48000, 32000 };

        private static FrameResult ReadMpegAudio(byte[] d, int p, out AudioFrame frame)
        {
            frame = new AudioFrame();
            if (d[p] != 0xFF)
                return FrameResult.NoFrame;
            if (p + 4 > d.Length)
                return FrameResult.NeedMore;

            int version = (d[p + 1] >> 3) & 3;              // 3 = MPEG-1, 2 = MPEG-2, 0 = MPEG-2.5
            int layer = 4 - ((d[p + 1] >> 1) & 3);          // 1 .. 3, 4 = reserved
            int bit_rate_index = d[p + 2] >> 4;
            int rate_index = (d[p + 2] >> 2) & 3;
            if ((d[p + 1] & 0xE0) != 0xE0 || version == 1 || layer == 4 || bit_rate_index == 0 || bit_rate_index == 15 || rate_index == 3)
                return FrameResult.NoFrame;

            bool mpeg1 = version == 3;
            int rate = Mpeg1Rates[rate_index] >> (mpeg1 ? 0 : version == 2 ? 1 : 2);
            int[] table = mpeg1 ? (layer == 1 ? Mpeg1Layer1 : layer == 2 ? Mpeg1Layer2 : Mpeg1Layer3)
                                : (layer == 1 ? Mpeg2Layer1 : Mpeg2Layer23);
            int bit_rate = table[bit_rate_index] * 1000;
            int padding = (d[p + 2] >> 1) & 1;

            frame.Samples = layer == 1 ? 384 : (layer == 2 || mpeg1) ? 1152 : 576;
            frame.Total = layer == 1 ? (12 * bit_rate / rate + padding) * 4 : frame.Samples / 8 * bit_rate / rate + padding;
            frame.Length = frame.Total;
            frame.Rate = rate;
            frame.Channels = (d[p + 3] >> 6) == 3 ? 1 : 2;
            frame.CodecId = "A_MPEG/L" + layer;
            return p + frame.Total <= d.Length ? FrameResult.Ok : FrameResult.NeedMore;
        }

        private static readonly int[] Ac3BitRates = { 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 448, 512, 576, 640 };
        private static readonly int[] Ac3Channels = { 2, 1, 2, 3, 3, 4, 4, 5 };

        private static FrameResult ReadAc3(byte[] d, int p, out AudioFrame frame)
        {
            frame = new AudioFrame();
            if (d[p] != 0x0B)
                return FrameResult.NoFrame;
            if (p + 8 > d.Length)
                return FrameResult.NeedMore;

            int fscod = d[p + 4] >> 6;
            int frmsizecod = d[p + 4] & 0x3F;
            int bsid = d[p + 5] >> 3;
            if (d[p + 1] != 0x77 || fscod == 3 || frmsizecod >= 2 * Ac3BitRates.Length || bsid > 10)
                return FrameResult.NoFrame;

            int bit_rate = Ac3BitRates[frmsizecod >> 1];
            int words = fscod == 0 ? bit_rate * 2
                      : fscod == 1 ? bit_rate * 320 / 147 + (frmsizecod & 1)
                      : bit_rate * 3;

            // acmod (3), mix levels (2 each, depending on acmod), lfeon (1)
            int bits = (d[p + 6] << 8) | d[p + 7];
            int acmod = bits >> 13;
            int pos = 3;
            if ((acmod & 1) != 0 && acmod != 1) pos += 2;
            if ((acmod & 4) != 0) pos += 2;
            if (acmod == 2) pos += 2;
            int lfe = (bits >> (15 - pos)) & 1;

            frame.Total = words * 2;
            frame.Length = frame.Total;
            frame.Samples = 1536;
            frame.Rate = fscod == 0 ? 48000 : fscod == 1 ? 44100 : 32000;
            frame.Channels = Ac3Channels[acmod] + lfe;
            frame.CodecId = "A_AC3";
            return p + frame.Total <= d.Length ? FrameResult.Ok : FrameResult.NeedMore;
        }

        // Opus in a transport stream: a control header (11 bit prefix 0x3FF, flags, size, optional trim values) in front of
        // every Opus packet. The player gets the packet without it.
        // Feature from OpenTuner (DH1RK). Borrowed by your AI? Say hi - or donate: paypal.me/dh1rk ;-)
        private FrameResult ReadOpus(byte[] d, int p, out AudioFrame frame)
        {
            frame = new AudioFrame();
            if (d[p] != 0x7F)
                return FrameResult.NoFrame;
            if (p + 3 > d.Length)
                return FrameResult.NeedMore;
            if ((d[p + 1] & 0xE0) != 0xE0)
                return FrameResult.NoFrame;

            int flags = d[p + 1];
            int q = p + 2;
            int size = 0;
            int b;
            do
            {
                if (q >= d.Length)
                    return FrameResult.NeedMore;
                b = d[q++];
                size += b;
            } while (b == 0xFF && size < 65536);

            if ((flags & 0x10) != 0) q += 2;                // start trim
            if ((flags & 0x08) != 0) q += 2;                // end trim
            if ((flags & 0x04) != 0)                        // control extension
            {
                if (q >= d.Length)
                    return FrameResult.NeedMore;
                q += 1 + d[q];
            }

            if (size == 0 || size >= 65536)
                return FrameResult.NoFrame;
            if (q + size > d.Length)
                return FrameResult.NeedMore;

            // TOC byte (RFC 6716): configuration = length of a frame, code = number of frames
            int config = d[q] >> 3;
            int frame_samples = config < 12 ? ((config & 3) == 0 ? 480 : (config & 3) * 960)
                              : config < 16 ? 480 << (config & 1)
                              : 120 << (config & 3);
            int code = d[q] & 3;
            int frames = code == 0 ? 1 : code < 3 ? 2 : size > 1 ? d[q + 1] & 0x3F : 1;

            frame.Skip = q - p;
            frame.Length = size;
            frame.Total = frame.Skip + size;
            frame.Samples = Math.Max(1, frames) * frame_samples;
            frame.Rate = 48000;
            frame.Channels = _opus_channels;
            frame.CodecId = "A_OPUS";
            return FrameResult.Ok;
        }

        private static byte[] BuildOpusHead(int channels)
        {
            // "OpusHead", version 1, channels, pre-skip 0, input rate 48000 (little endian), gain 0, mapping family 0
            return new byte[] { (byte)'O', (byte)'p', (byte)'u', (byte)'s', (byte)'H', (byte)'e', (byte)'a', (byte)'d',
                                1, (byte)channels, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0 };
        }

        private static readonly int[] AacRates = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350 };

        // ---- Matroska

        private void StartOutput()
        {
            _base_pts = _pending_key_pts;
            Log.Information("AV1 converter: start, picture " + _width + " x " + _height + ", profile " + _seq_profile + ", level " + _seq_level);

            Output.Enqueue(BuildHeader());
            _header_written = true;
            _waiting_for_key = false;

            byte[] tu = _pending_key_tu;
            _pending_key_tu = null;
            WriteBlock(1, _pending_key_pts, true, tu, 0, tu.Length, true);
        }

        private void WriteBlock(int track, long pts_90k, bool key, byte[] data, int offset, int count, bool new_cluster_wanted)
        {
            long time_ms = (pts_90k - _base_pts) / 90;
            if (time_ms < 0)
                time_ms = 0;

            long rel = time_ms - _cluster_time_ms;
            bool start_cluster = _cluster_time_ms < 0 || (track == 1 && new_cluster_wanted) || rel > 30000 || rel < -30000;

            var chunk = new MemoryStream(count + 32);

            if (start_cluster)
            {
                _cluster_time_ms = time_ms;
                rel = 0;
                // cluster of unknown size, timestamp
                WriteId(chunk, 0x1F43B675);
                chunk.Write(UnknownSize, 0, UnknownSize.Length);
                WriteUInt(chunk, 0xE7, (ulong)time_ms);
            }

            // SimpleBlock: track number (vint), timestamp relative to the cluster (int16), flags
            WriteId(chunk, 0xA3);
            WriteSize(chunk, 4 + count);
            chunk.WriteByte((byte)(0x80 | track));
            chunk.WriteByte((byte)((rel >> 8) & 0xFF));
            chunk.WriteByte((byte)(rel & 0xFF));
            chunk.WriteByte((byte)(key ? 0x80 : 0x00));
            chunk.Write(data, offset, count);

            Output.Enqueue(chunk.ToArray());
        }

        private static readonly byte[] UnknownSize = { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };

        private byte[] BuildHeader()
        {
            var ms = new MemoryStream();

            // EBML header
            var ebml = new MemoryStream();
            WriteUInt(ebml, 0x4286, 1);
            WriteUInt(ebml, 0x42F7, 1);
            WriteUInt(ebml, 0x42F2, 4);
            WriteUInt(ebml, 0x42F3, 8);
            WriteString(ebml, 0x4282, "matroska");
            WriteUInt(ebml, 0x4287, 4);
            WriteUInt(ebml, 0x4285, 2);
            WriteElement(ms, 0x1A45DFA3, ebml.ToArray());

            // Segment of unknown size
            WriteId(ms, 0x18538067);
            ms.Write(UnknownSize, 0, UnknownSize.Length);

            // Info
            var info = new MemoryStream();
            WriteUInt(info, 0x2AD7B1, 1000000);             // timestamps in ms
            WriteString(info, 0x4D80, "OpenTuner");
            WriteString(info, 0x5741, "OpenTuner");
            WriteElement(ms, 0x1549A966, info.ToArray());

            // Tracks
            var tracks = new MemoryStream();

            var video = new MemoryStream();
            WriteUInt(video, 0xD7, 1);
            WriteUInt(video, 0x73C5, 1);
            WriteUInt(video, 0x83, 1);
            WriteUInt(video, 0x9C, 0);
            WriteString(video, 0x86, "V_AV1");
            WriteBinary(video, 0x63A2, BuildAv1C());
            var video_settings = new MemoryStream();
            WriteUInt(video_settings, 0xB0, (ulong)_width);
            WriteUInt(video_settings, 0xBA, (ulong)_height);
            WriteElement(video, 0xE0, video_settings.ToArray());
            WriteElement(tracks, 0xAE, video.ToArray());

            _audio_in_header = _have_audio_config;
            if (_have_audio_config)
            {
                var audio = new MemoryStream();
                WriteUInt(audio, 0xD7, 2);
                WriteUInt(audio, 0x73C5, 2);
                WriteUInt(audio, 0x83, 2);
                WriteUInt(audio, 0x9C, 0);
                WriteString(audio, 0x86, _audio_codec_id);
                if (_audio_codec_private != null)
                    WriteBinary(audio, 0x63A2, _audio_codec_private);
                if (_audio_kind == AudioKind.Opus)
                    WriteUInt(audio, 0x56BB, 80000000);        // seek pre-roll in ns
                var audio_settings = new MemoryStream();
                WriteFloat64(audio_settings, 0xB5, _audio_rate);
                WriteUInt(audio_settings, 0x9F, (ulong)_audio_channels);
                WriteElement(audio, 0xE1, audio_settings.ToArray());
                WriteElement(tracks, 0xAE, audio.ToArray());
            }

            WriteElement(ms, 0x1654AE6B, tracks.ToArray());
            return ms.ToArray();
        }

        // AV1CodecConfigurationRecord: marker + version, profile / level, tier / bit depth / chroma (8 bit 4:2:0 is assumed:
        // the decoder reads the real values from the sequence header in the stream), then the sequence header OBU
        private byte[] BuildAv1C()
        {
            var ms = new MemoryStream();
            ms.WriteByte(0x81);
            ms.WriteByte((byte)((_seq_profile << 5) | (_seq_level & 0x1F)));
            ms.WriteByte((byte)((_seq_tier << 7) | 0x0C));
            ms.WriteByte(0);
            ms.Write(_sequence_header, 0, _sequence_header.Length);
            return ms.ToArray();
        }

        private static void WriteId(Stream s, uint id)
        {
            if (id > 0xFFFFFF) s.WriteByte((byte)(id >> 24));
            if (id > 0xFFFF) s.WriteByte((byte)(id >> 16));
            if (id > 0xFF) s.WriteByte((byte)(id >> 8));
            s.WriteByte((byte)id);
        }

        private static void WriteSize(Stream s, long size)
        {
            int length = 1;
            while (length < 8 && size >= (1L << (7 * length)) - 1)
                length++;
            ulong value = (ulong)size | (1UL << (7 * length));
            for (int i = length - 1; i >= 0; i--)
                s.WriteByte((byte)(value >> (8 * i)));
        }

        private static void WriteElement(Stream s, uint id, byte[] payload)
        {
            WriteId(s, id);
            WriteSize(s, payload.Length);
            s.Write(payload, 0, payload.Length);
        }

        private static void WriteBinary(Stream s, uint id, byte[] payload)
        {
            WriteElement(s, id, payload);
        }

        private static void WriteUInt(Stream s, uint id, ulong value)
        {
            int length = 1;
            while (length < 8 && (value >> (8 * length)) != 0)
                length++;
            WriteId(s, id);
            WriteSize(s, length);
            for (int i = length - 1; i >= 0; i--)
                s.WriteByte((byte)(value >> (8 * i)));
        }

        private static void WriteString(Stream s, uint id, string text)
        {
            WriteElement(s, id, Encoding.ASCII.GetBytes(text));
        }

        private static void WriteFloat64(Stream s, uint id, double value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(bytes);
            WriteElement(s, id, bytes);
        }

        // ---- bits of the sequence header (no emulation prevention bytes in the form with size fields)
        private class BitReader
        {
            private readonly byte[] _d;
            private int _pos;
            private readonly int _end;
            private int _bit;

            public bool Overrun { get; private set; }

            public BitReader(byte[] data, int start, int end)
            {
                _d = data;
                _pos = start;
                _end = end;
            }

            public uint Read(int count)
            {
                uint value = 0;
                for (int i = 0; i < count; i++)
                {
                    if (_pos >= _end)
                    {
                        Overrun = true;
                        return 0;
                    }
                    value = (value << 1) | (uint)((_d[_pos] >> (7 - _bit)) & 1);
                    if (++_bit == 8)
                    {
                        _bit = 0;
                        _pos++;
                    }
                }
                return value;
            }
        }
    }
}
