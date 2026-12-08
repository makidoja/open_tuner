using opentuner.MediaPlayers;
using System;
using System.Threading;

namespace opentuner.MediaSources.Longmynd
{
    // Sends Longmynd status to the modern UI (header lock, Current, TS Info, Tuner
    // Data and Signal tabs), as the MiniTiouner and WinterHill sources do. Before
    // this, Longmynd only updated the legacy property panels, so the modern UI
    // stayed on "Waiting / NO LOCK" with no MER, margin or tuner data.
    public partial class LongmyndSource
    {
        // TS bytes received from Longmynd, for the TS bitrate.
        private long tsReceivedBytes;
        private long tsLastBytes;
        private DateTime tsLastSample = DateTime.MinValue;
        private double tsMbps;

        // Last media details from the player, for TS Info.
        private string lastVideoCodec = "", lastVideoResolution = "", lastAudioCodec = "", lastAudioRate = "";

        private void CountTsBytes(int count)
        {
            Interlocked.Add(ref tsReceivedBytes, count);
        }

        private void RememberMediaStatus(MediaStatus media_status)
        {
            if (media_status == null) return;
            lastVideoCodec = media_status.VideoCodec ?? "";
            lastVideoResolution = media_status.VideoWidth > 0
                ? media_status.VideoWidth + " x " + media_status.VideoHeight : "";
            lastAudioCodec = media_status.AudioCodec ?? "";
            lastAudioRate = media_status.AudioRate > 0
                ? media_status.AudioRate + " Hz, " + media_status.AudioChannels + " channels" : "";
        }

        private double CurrentTsMbps()
        {
            DateTime now = DateTime.UtcNow;
            long total = Interlocked.Read(ref tsReceivedBytes);
            double seconds = (now - tsLastSample).TotalSeconds;
            if (tsLastSample == DateTime.MinValue || seconds > 10)
            {
                tsLastSample = now;
                tsLastBytes = total;
            }
            else if (seconds >= 1)
            {
                tsMbps = (total - tsLastBytes) * 8.0 / seconds / 1000000.0;
                tsLastSample = now;
                tsLastBytes = total;
            }
            return tsMbps;
        }

        // lmState: Longmynd demod state (0 init, 1 hunting, 2 header, 3 DVB-S, 4 DVB-S2).
        // rx: full WebSocket status, or null for MQTT (fewer fields).
        private void PublishModernStatus(int lmState, double mer, double dbMargin, string modcod,
            int symbolRateKs, string serviceName, string provider, double nullPercent,
            string rfInput, uint ber, monitorMessage_packet_rx rx)
        {
            try
            {
                bool locked = lmState >= 3;

                OTSourceData data = new OTSourceData();
                data.video_number = 0;
                data.frequency = GetFrequency(0, true);
                data.nim_frequency = GetFrequency(0, false);
                data.frequency_offset = _settings.Offset1;
                data.symbol_rate = symbolRateKs;
                data.mer = mer;
                bool haveMargin = locked && !double.IsNaN(dbMargin);
                data.db_margin = haveMargin ? dbMargin : 0;
                data.demod_locked = locked;
                data.demode_state = demod_state_lookup.ContainsKey(lmState) ? demod_state_lookup[lmState] : "";
                if (locked && _tsLost) data.demode_state = "Locked, no TS";   // RF lock without video
                data.delivery_system = lmState == 4 ? "DVB-S2" : lmState == 3 ? "DVB-S" : "";
                data.modcode = locked ? (modcod ?? "") : "";
                data.service_name = locked ? (serviceName ?? "") : "";
                data.service_provider = locked ? (provider ?? "") : "";
                data.rf_input = rfInput ?? "";

                // RF level from AGC1/AGC2, the same calibration as the MiniTiouner (WebSocket only).
                double rfDbm = double.NaN;
                if (rx != null && rx.agc2 > 0)
                    rfDbm = NimThread.get_rf_level((ushort)Math.Max(0, Math.Min(65535, rx.agc1)),
                        (ushort)Math.Max(0, Math.Min(65535, rx.agc2)));
                data.rf_input_level = rfDbm;

                data.tuner_metrics_available = locked;
                data.ber = ber;
                data.carrier_offset_available = false;   // not reported by Longmynd
                data.ldpc_errors = rx != null && rx.errors_ldpc_count > 0 ? (uint)rx.errors_ldpc_count : 0;

                byte[,] constellation = null;
                if (locked && rx != null && rx.constellation != null && rx.constellation.Length > 0)
                {
                    constellation = new byte[rx.constellation.Length, 2];
                    for (int n = 0; n < rx.constellation.Length; n++)
                    {
                        if (rx.constellation[n] == null || rx.constellation[n].Length < 2) continue;
                        constellation[n, 0] = unchecked((byte)rx.constellation[n][0]);
                        constellation[n, 1] = unchecked((byte)rx.constellation[n][1]);
                    }
                }
                data.constellation = constellation;

                data.ts_metrics_available = locked;
                data.null_packets_percent = nullPercent;
                data.ts_bitrate_mbps = CurrentTsMbps();
                data.streaming = playing && !_tsLost && Interlocked.Read(ref tsReceivedBytes) > 0;
                data.recording = _recorder != null && _recorder.record;
                data.video_codec = locked ? lastVideoCodec : "";
                data.video_resolution = locked ? lastVideoResolution : "";
                data.audio_codec = locked ? lastAudioCodec : "";
                data.audio_rate = locked ? lastAudioRate : "";
                if (_media_player != null) data.volume = _media_player.GetVolume();

                OnSourceData?.Invoke(0, data, "Longmynd");

                // Signal tab (IP mode): lock LEDs, D margin, MER, stream summary, plus
                // RF power and constellation when Longmynd sends them.
                int ipState = lmState == 4 ? 2 : lmState == 3 ? 3 : lmState == 2 ? 1 : 0;
                string lnb = rx == null ? null
                    : rx.lnb_voltage_enabled ? (rx.lnb_voltage_polarisation_h ? "18V H" : "13V V") : "OFF";
                ModernTunerDiagnostics.UpdateIpStatus(0, ipState,
                    locked ? mer.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : null,
                    haveMargin ? dbMargin.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : null,
                    locked ? modcod : null,
                    rx != null && lmState == 4 ? (rx.short_frame ? "S" : "L") : null,
                    rx != null && lmState == 4 ? (rx.pilot_symbols ? "Y" : "N") : null,
                    locked && lastVideoCodec.Length > 0 ? lastVideoCodec : null,
                    locked && lastAudioCodec.Length > 0 ? lastAudioCodec : null,
                    lnb);
                ModernTunerDiagnostics.UpdateIpExtras(0, rfDbm, constellation);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Longmynd: modern UI status update failed");
            }
        }
    }
}
