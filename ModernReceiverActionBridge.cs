using System;
using System.IO;
using System.Windows.Forms;

namespace opentuner
{
    public partial class MainForm
    {
        public bool BackendToggleRecording(int tuner)
        {
            if (_ts_recorders == null || tuner < 0 || tuner >= _ts_recorders.Count || _ts_recorders[tuner] == null)
                return false;

            _ts_recorders[tuner].record = !_ts_recorders[tuner].record;
            return _ts_recorders[tuner].record;
        }

        /// <summary>Stream output (the original "U" button): this receiver's TS by UDP to the
        /// address and port in Settings (UDP Streaming Settings). Returns whether it now streams.</summary>
        public bool BackendToggleUdpStream(int tuner)
        {
            if (_ts_streamers == null || tuner < 0 || tuner >= _ts_streamers.Count || _ts_streamers[tuner] == null)
                return false;
            _ts_streamers[tuner].stream = !_ts_streamers[tuner].stream;
            Serilog.Log.Information("RX {Rx}: UDP stream output {State} ({Target})", (char)('A' + tuner),
                _ts_streamers[tuner].stream ? "on" : "off", BackendUdpTarget(tuner));
            return _ts_streamers[tuner].stream;
        }

        public bool BackendIsUdpStreaming(int tuner)
        {
            return _ts_streamers != null && tuner >= 0 && tuner < _ts_streamers.Count &&
                   _ts_streamers[tuner] != null && _ts_streamers[tuner].stream;
        }

        public string BackendUdpTarget(int tuner)
        {
            if (_settings == null || tuner < 0 || tuner >= GlobalDefines.MaxReceivers) return "";
            return _settings.streamer_udp_hosts[tuner] + ":" + _settings.streamer_udp_ports[tuner];
        }

        public bool BackendIsRecording(int tuner)
        {
            return _ts_recorders != null && tuner >= 0 && tuner < _ts_recorders.Count &&
                   _ts_recorders[tuner] != null && _ts_recorders[tuner].record;
        }

        public string BackendTakeSnapshot(int tuner)
        {
            if (_mediaPlayers == null || tuner < 0 || tuner >= _mediaPlayers.Count || _mediaPlayers[tuner] == null)
                return null;

            string folder = _settings == null ? null : _settings.media_path;
            if (string.IsNullOrWhiteSpace(folder) && _settings != null)
                folder = _settings.media_video_path;
            if (string.IsNullOrWhiteSpace(folder))
                folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "snapshots");

            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_T" + (tuner + 1) + ".png");
            _mediaPlayers[tuner].SnapShot(file);
            return file;
        }
    }
}
