namespace opentuner.MediaSources
{
    public class OTSourceData
    {
        /// <summary>A URL stream (stream window): the player's figures for TS Info; null for a tuner.</summary>
        public opentuner.MediaPlayers.StreamStats stream_stats = null;
        public int video_number = 0;
        public bool demod_locked = false;
        public string demode_state = "";
        public string delivery_system = "";
        public double db_margin = 0.0;
        public double mer = 0.0;
        public long frequency = 0;
        public int symbol_rate = 0;
        public long nim_frequency = 0;
        public long frequency_offset = 0;
        public string rf_input = "";
        public double rf_input_level = double.NaN;
        public uint ber = 0;
        public int carrier_offset = 0;
        // false when the source has no carrier offset (shown as a dash)
        public bool carrier_offset_available = true;
        public uint ldpc_errors = 0;
        public bool ts_metrics_available = false;
        // Where the receiver is sending this TS, when the source reports it
        // (Winter Hill). Empty when unknown or not applicable.
        public string ts_destination = "";
        public bool ts_destination_is_this_pc = true;
        public bool tuner_metrics_available = false;

        public string service_name = "";
        public string service_provider = "";
        public string modcode = "";
        public string video_codec = "";
        public string video_resolution = "";
        public string audio_codec = "";
        public string audio_rate = "";
        public double ts_bitrate_mbps = 0.0;
        public double null_packets_percent = 0.0;
        public int volume = 0;
        public bool streaming = false;
        public bool recording = false;

        // Optional demodulator symbol coordinates. These are diagnostic points only,
        // not raw RF/baseband I/Q. Sources that cannot expose real constellation data
        // leave this null and the UI must not synthesise it from MER or transport data.
        public byte[,] constellation = null;
    }
}
