// Ported from DH1RK's OpenTuner (https://github.com/DH1RK/open_tuner, Transport/TSAnalyzer.cs, issue #312), GPL-3.0.
// The audio-type helpers the AV1 converter needs.
namespace OpenTuner.Linux.Core
{
    internal static class TsAudioTypes
    {
        public static bool HasRegistration(byte[] packet, int descriptors, int descriptors_end, string code)
        {
            for (int d = descriptors; d + 2 <= descriptors_end; d += 2 + packet[d + 1])
            {
                if (packet[d] == 0x05 && packet[d + 1] >= 4 && d + 6 <= descriptors_end &&
                    packet[d + 2] == code[0] && packet[d + 3] == code[1] && packet[d + 4] == code[2] && packet[d + 5] == code[3])
                    return true;
            }

            return false;
        }

        public const short StreamTypeOpus = 0x108;   // not a PMT value: private data with the "Opus" registration descriptor

        // The stream type with the audio of private data (0x06) named by its descriptors (#312): Opus, AC-3, E-AC-3, DTS, AAC.
        // Everything else keeps the stream type of the PMT.
        public static int AudioStreamType(byte stream_type, byte[] packet, int descriptors, int descriptors_end)
        {
            if (stream_type != 0x06)
                return stream_type;

            if (HasRegistration(packet, descriptors, descriptors_end, "Opus"))
                return StreamTypeOpus;
            if (HasRegistration(packet, descriptors, descriptors_end, "AC-3"))
                return 0x81;

            for (int d = descriptors; d + 2 <= descriptors_end; d += 2 + packet[d + 1])
            {
                switch (packet[d])
                {
                    case 0x6A: return 0x81;
                    case 0x7A: return 0x87;
                    case 0x7B: return 0x82;   // DTS
                    case 0x7C: return 0x0F;   // AAC
                }
            }

            return stream_type;
        }

        // the name of an audio stream type, null if it is none
        public static string AudioTypeName(int stream_type)
        {
            switch (stream_type)
            {
                case 0x03: case 0x04: return "MPEG audio";
                case 0x0F: return "AAC";
                case 0x11: return "AAC LATM";
                case 0x81: return "AC-3";
                case 0x82: return "DTS";
                case 0x87: return "E-AC-3";
                case StreamTypeOpus: return "Opus";
                default: return null;
            }
        }
    }
}
