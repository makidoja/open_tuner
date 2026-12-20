using opentuner.SettingsManagement;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace opentuner
{
    public class MainSettings : GenericSettings
    {
        [Group("Settings 1")]
        [FriendlyName("Media Path")]
        public string media_path = "";
        public string media_video_path = "";

        [Group("Settings 2")]
        public bool enable_spectrum_checkbox = true;
        public bool enable_chatform_checkbox = true;
        public bool enable_mqtt_checkbox = false;
        public bool enable_quicktune_checkbox = false;
        public bool enable_datvreporter_checkbox = false;

        // future
        public bool enable_plutoctrl_checkbox = false;

        public int default_source = 0;
        public bool mute_at_startup = true;
        // Modern window: start each receiver with the mute / volume it had when the
        // app was closed (takes precedence over mute_at_startup).
        public bool remember_audio = true;
        // Recording carries on through lost lock (one file for a whole net), as in the original OpenTuner.
        public bool record_through_lost_lock = false;
        // Auto Record (QO-100 quick tune strip): record each locked station to its own file.
        public bool[] auto_record = { false, false, false, false };
        // Modern window: QO-100 spectrum shown when the app was last closed.
        public bool show_qo100_spectrum = false;
        public bool[] audio_muted = { false, false, false, false };
        public int[] audio_volume = { 60, 60, 60, 60 };

        public bool auto_connect = false;

        public bool hide_properties = false; // can also be toggled with CTRL-P
        public bool hide_ExtraTool = false;  // can also be toggled with CTRL-E
        public bool[] show_video_info = { true, true, true, true };

        // 0 = VLC, 1 = FFmpeg, 2 = MPV. VLC is the stable default; alternatives remain selectable.
        public int[] mediaplayer_preferences = { 0, 0, 0, 0 };
        public bool[] mediaplayer_windowed = { false, false, false, false };
        public string[] streamer_udp_hosts = { "127.0.0.1", "127.0.0.1", "127.0.0.1", "127.0.0.1" };
        public int[] streamer_udp_ports = { 5000, 5001, 5002, 5003 };

        // loaded on startup and updated on exit
        public int gui_window_width = -1;
        public int gui_window_height = -1;
        public int gui_window_x = -1;
        public int gui_window_y = -1;
        public int gui_window_state = 0;
        public int gui_main_splitter_position = 436;

        // Settings saved for 4 receivers: one per receiver for all 8 (the extra ones copy RX 1's).
        public void Normalize()
        {
            int n = GlobalDefines.MaxReceivers;
            show_video_info = Pad(show_video_info, n, true);
            mediaplayer_preferences = Pad(mediaplayer_preferences, n, 0);
            mediaplayer_windowed = Pad(mediaplayer_windowed, n, false);
            auto_record = Pad(auto_record, n, false);
            int oldHosts = streamer_udp_hosts?.Length ?? 0;
            streamer_udp_hosts = Pad(streamer_udp_hosts, n, "127.0.0.1");
            int oldPorts = streamer_udp_ports?.Length ?? 0;
            streamer_udp_ports = Pad(streamer_udp_ports, n, 5000);
            for (int i = System.Math.Max(1, oldPorts); i < n; i++) streamer_udp_ports[i] = streamer_udp_ports[0] + i;
        }

        private static T[] Pad<T>(T[] a, int n, T fill)
        {
            if (a != null && a.Length >= n) return a;
            var r = new T[n];
            for (int i = 0; i < n; i++) r[i] = a != null && i < a.Length ? a[i] : (a != null && a.Length > 0 ? a[0] : fill);
            return r;
        }
    }
}
