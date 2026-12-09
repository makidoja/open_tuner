// Ported from DH1RK's OpenTuner (https://github.com/DH1RK/open_tuner, commit f5911e3, issues #305/#306/#310), GPL-3.0.
namespace OpenTuner.Linux.Core
{
    // Picture size from the AV1 sequence header OBU at the start of a video PES (issue #305). The media players do not
    // decode AV1 in a transport stream, so the TS analysis reads it itself. Both forms are accepted: raw OBUs with size
    // fields (FFmpeg's mpegts muxer) and start codes "00 00 01" with emulation prevention bytes (AOM draft "Carriage of
    // AV1 in MPEG-2 TS"). Only what is inside the given bytes is read: the header follows the temporal delimiter and
    // fits into the first TS packet of a key frame.
    public static class Av1SequenceHeader
    {
        private const int ObuSequenceHeader = 1;

        // data[start..end) = beginning of the PES payload (elementary stream)
        public static bool TryReadSize(byte[] data, int start, int end, out int width, out int height)
        {
            width = height = 0;
            bool start_codes = end - start >= 3 && data[start] == 0 && data[start + 1] == 0 && data[start + 2] == 1;

            int p = start;
            while (p < end)
            {
                if (start_codes)
                {
                    // to the byte behind the next start code
                    while (p + 3 <= end && !(data[p] == 0 && data[p + 1] == 0 && data[p + 2] == 1))
                        p++;
                    p += 3;
                    if (p >= end)
                        return false;
                }

                int header = data[p++];
                if ((header & 0x80) != 0)   // forbidden bit: not an OBU
                    return false;

                int type = (header >> 3) & 0x0F;
                if ((header & 0x04) != 0)   // extension byte
                    p++;

                int size = -1;
                if ((header & 0x02) != 0)   // size field (leb128)
                {
                    size = 0;
                    for (int i = 0; i < 4 && p < end; i++)
                    {
                        int b = data[p++];
                        size |= (b & 0x7F) << (7 * i);
                        if ((b & 0x80) == 0)
                            break;
                    }
                }

                if (type == ObuSequenceHeader)
                    return Parse(new Bits(data, p, end, start_codes), out width, out height);

                if (!start_codes)
                {
                    if (size < 0)
                        return false;
                    p += size;
                }
            }

            return false;
        }

        // sequence_header_obu() of the AV1 specification up to max_frame_height_minus_1
        private static bool Parse(Bits bits, out int width, out int height)
        {
            width = height = 0;

            bits.Read(3);   // seq_profile
            bits.Read(1);   // still_picture
            if (bits.Read(1) == 1)   // reduced_still_picture_header
            {
                bits.Read(5);   // seq_level_idx[0]
            }
            else
            {
                bool decoder_model = false;
                int delay_length = 0;

                if (bits.Read(1) == 1)   // timing_info_present_flag
                {
                    bits.Read(32);   // num_units_in_display_tick
                    bits.Read(32);   // time_scale
                    if (bits.Read(1) == 1)   // equal_picture_interval: num_ticks_per_picture_minus_1 as uvlc()
                    {
                        int zeros = 0;
                        while (zeros < 32 && bits.Read(1) == 0 && !bits.Overrun)
                            zeros++;
                        if (zeros < 32)
                            bits.Read(zeros);
                    }

                    decoder_model = bits.Read(1) == 1;
                    if (decoder_model)
                    {
                        delay_length = (int)bits.Read(5) + 1;
                        bits.Read(32);   // num_units_in_decoding_tick
                        bits.Read(5);    // buffer_removal_time_length_minus_1
                        bits.Read(5);    // frame_presentation_time_length_minus_1
                    }
                }

                bool display_delay = bits.Read(1) == 1;
                int operating_points = (int)bits.Read(5) + 1;
                for (int i = 0; i < operating_points; i++)
                {
                    bits.Read(12);   // operating_point_idc
                    if (bits.Read(5) > 7)   // seq_level_idx
                        bits.Read(1);       // seq_tier
                    if (decoder_model && bits.Read(1) == 1)
                    {
                        bits.Read(delay_length);   // decoder_buffer_delay
                        bits.Read(delay_length);   // encoder_buffer_delay
                        bits.Read(1);              // low_delay_mode_flag
                    }
                    if (display_delay && bits.Read(1) == 1)
                        bits.Read(4);
                }
            }

            int width_bits = (int)bits.Read(4) + 1;
            int height_bits = (int)bits.Read(4) + 1;
            int w = (int)bits.Read(width_bits) + 1;
            int h = (int)bits.Read(height_bits) + 1;

            if (bits.Overrun)
                return false;

            width = w;
            height = h;
            return true;
        }

        private sealed class Bits
        {
            private readonly byte[] _data;
            private readonly int _end;
            private readonly bool _emulation_prevention;
            private int _byte, _bit, _zeros;

            public bool Overrun { get; private set; }

            public Bits(byte[] data, int start, int end, bool emulation_prevention)
            {
                _data = data;
                _byte = start;
                _end = end;
                _emulation_prevention = emulation_prevention;
            }

            public uint Read(int count)
            {
                uint value = 0;
                for (int i = 0; i < count; i++)
                {
                    if (_byte >= _end)
                    {
                        Overrun = true;
                        return 0;
                    }

                    value = (value << 1) | (uint)((_data[_byte] >> (7 - _bit)) & 1);

                    if (++_bit == 8)
                    {
                        _bit = 0;
                        _zeros = _data[_byte] == 0 ? _zeros + 1 : 0;
                        _byte++;
                        if (_emulation_prevention && _zeros >= 2 && _byte < _end && _data[_byte] == 3)
                        {
                            _byte++;   // 00 00 03: the 03 is not part of the data
                            _zeros = 0;
                        }
                    }
                }

                return value;
            }
        }
    }
}
