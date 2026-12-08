using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using opentuner.Utilities;
using Serilog;

namespace opentuner.MediaSources.Longmynd
{
    /// <summary>
    /// Ported from DH1RK's fork (github.com/DH1RK/open_tuner):
    ///  - frequency correction in ppm of the IF,
    ///  - TS address / multicast,
    ///  - test mode (TS only, no Longmynd control).
    /// The monitor watchdog is in LongmyndWS.cs.
    /// </summary>
    public partial class LongmyndSource
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        // ------------------------------------------------------------ frequency correction

        /// <summary>A reference (crystal) error scales with the tuner frequency: kHz = ppm × IF / 10⁶.</summary>
        private int CorrectionKHz(uint ifKHz)
        {
            return (int)Math.Round(_settings.FreqCorrectionPpm * ifKHz / 1e6);
        }

        /// <summary>IF to send for a requested frequency, with the correction added.</summary>
        private uint TuneIfKHz(uint frequency)
        {
            uint ifKHz = ToIfKHz(frequency);
            long sent = (long)ifKHz + CorrectionKHz(ifKHz);
            if (CorrectionKHz(ifKHz) != 0)
                Log.Information("Longmynd tune: {If} kHz IF + {Corr} kHz correction ({Ppm} ppm)", ifKHz, CorrectionKHz(ifKHz), _settings.FreqCorrectionPpm);
            return (uint)Math.Max(0, sent);
        }

        /// <summary>Reported IF back to the nominal one (correction taken off).</summary>
        private uint ReportedIfKHz(long reported)
        {
            if (reported <= 0) return 0;
            return (uint)Math.Max(0, reported - CorrectionKHz((uint)reported));
        }

        // ------------------------------------------------------------ TS address / multicast

        /// <summary>The TS address set in the settings (empty = this PC, chosen automatically).</summary>
        private string ConfiguredTsAddress => (_settings.TS_Address ?? "").Trim();

        private UDPClient CreateTsClient()
        {
            IPAddress group;
            if (IPAddress.TryParse(ConfiguredTsAddress, out group) && CommonFunctions.IsMulticast(group))
            {
                Log.Information("Longmynd: joining multicast group {Group} on port {Port}", group, _settings.TS_Port);
                return new UDPClient(_settings.TS_Port, group);
            }
            return new UDPClient(_settings.TS_Port);
        }

        // ------------------------------------------------------------ test mode

        // No Longmynd status: the video starts with the first TS and stops when the TS stops
        // for a second, like Longmynd's lock lost / locked again.
        private const int TestModeGapMs = 1000;
        private const int TestModeStartDelayMs = 3000;   // the players may still be setting up
        private Timer _testModeTimer;
        private long _testModeLastData;
        private long _testModeStartAt = long.MaxValue;
        private bool _testModeVideo;
        private readonly object _testModeLock = new object();

        // ------------------------------------------------------------ TS loss (v1.7.7)

        // RF lock and video are separate states: Longmynd can report a lock while the TS goes
        // elsewhere (another client changed the TS address) or is lost on the network. After
        // TsLossSeconds of lock without TS the video is stopped, the TS address is sent again
        // (if allowed) and the video restarts by itself when the TS comes back.
        private long _lastTsData;
        private long _lockedSince;
        private volatile bool _tsLost;

        private void TsArrived()
        {
            Interlocked.Exchange(ref _lastTsData, Clock.ElapsedMilliseconds);
            if (!_tsLost) return;
            _tsLost = false;
            Log.Information("Longmynd: TS is back, restarting the video");
            if (demodState >= 3) VideoChangeCB?.Invoke(1, true);
        }

        /// <summary>Called every 2 s (monitor watchdog timer, MQTT timer).</summary>
        private void CheckTsLoss()
        {
            if (_settings.TestMode || _closing) return;
            long now = Clock.ElapsedMilliseconds;
            if (demodState < 3) { _lockedSince = 0; _tsLost = false; return; }
            if (_lockedSince == 0) { _lockedSince = now; return; }
            int lossMs = Math.Max(2, Math.Min(60, _settings.TsLossSeconds)) * 1000;
            if (_tsLost || now - _lockedSince < lossMs) return;
            long last = Interlocked.Read(ref _lastTsData);
            if (last != 0 && now - last < lossMs) return;
            if (last == 0 && now - _lockedSince < lossMs * 2) return;   // first TS after connect may take a moment
            _tsLost = true;
            Log.Warning("Longmynd: locked but no TS for {S} s (TS expected on {Addr}:{Port}); stopping video{Resend}",
                lossMs / 1000, _LocalIp, _settings.TS_Port, _settings.SetTsOnConnect ? ", sending the TS address again" : "");
            VideoChangeCB?.Invoke(1, false);
            if (_settings.SetTsOnConnect) _ts_address_checked = false;   // the next status message sends it again
        }

        private void StartTestMode()
        {
            Log.Information("Longmynd: test mode, TS only on {Addr}:{Port}, no Longmynd control",
                ConfiguredTsAddress.Length > 0 ? ConfiguredTsAddress : "this PC", _settings.TS_Port);
            _connected = true;
            playing = true;            // let the data through to the TS thread
            _testModeStartAt = Clock.ElapsedMilliseconds + TestModeStartDelayMs;
            _testModeTimer = new Timer(TestModeTick, null, 250, 250);
            try
            {
                _source_properties.UpdateValue("source_ip", "Test mode (TS only)");
                _source_properties.UpdateValue("source_ts_ip",
                    (ConfiguredTsAddress.Length > 0 ? ConfiguredTsAddress : _LocalIp) + ":" + _settings.TS_Port);
            }
            catch { }
        }

        /// <summary>Test mode: called with every TS datagram; starts the video on the first one.</summary>
        private void TestModeData()
        {
            long now = Clock.ElapsedMilliseconds;
            Interlocked.Exchange(ref _testModeLastData, now);
            if (now < _testModeStartAt) return;
            lock (_testModeLock)
            {
                if (_testModeVideo) return;
                _testModeVideo = true;
            }
            Log.Information("Longmynd test mode: TS received, starting video");
            VideoChangeCB?.Invoke(1, true);
            PublishTestModeStatus(true);
        }

        private int _testModeTicks;

        /// <summary>
        /// Test mode status: only what the TS itself shows (codec, bitrate). There is no receiver,
        /// so no lock, MER, margin, MODCOD or constellation is reported (none is made up).
        /// </summary>
        private void PublishTestModeStatus(bool video)
        {
            try
            {
                OTSourceData data = new OTSourceData();
                data.video_number = 0;
                data.frequency = GetFrequency(0, true);
                data.nim_frequency = GetFrequency(0, false);
                data.demod_locked = false;    // no receiver: no RF lock (the badge shows TS ONLY)
                data.demode_state = video ? "TS only (test mode)" : "Waiting for TS (test mode)";
                data.tuner_metrics_available = false;
                data.carrier_offset_available = false;
                data.mer = double.NaN;
                data.rf_input_level = double.NaN;
                data.ts_metrics_available = video;
                data.ts_bitrate_mbps = CurrentTsMbps();
                data.streaming = video;
                data.recording = _recorder != null && _recorder.record;
                data.video_codec = video ? lastVideoCodec : "";
                data.video_resolution = video ? lastVideoResolution : "";
                data.audio_codec = video ? lastAudioCodec : "";
                data.audio_rate = video ? lastAudioRate : "";
                if (_media_player != null) data.volume = _media_player.GetVolume();
                OnSourceData?.Invoke(0, data, "Longmynd");
            }
            catch (Exception ex) { Log.Warning(ex, "Longmynd test mode status failed"); }
        }

        private void TestModeTick(object state)
        {
            if (++_testModeTicks % 4 == 0) PublishTestModeStatus(_testModeVideo);   // codec / bitrate once a second
            long last = Interlocked.Read(ref _testModeLastData);
            bool stop;
            lock (_testModeLock)
            {
                stop = _testModeVideo && last != 0 && Clock.ElapsedMilliseconds - last > TestModeGapMs;
                if (stop) _testModeVideo = false;
            }
            if (!stop) return;
            Log.Warning("Longmynd test mode: no TS for {Gap} ms, stopping video", TestModeGapMs);
            VideoChangeCB?.Invoke(1, false);
            PublishTestModeStatus(false);
        }

        private void StopTestMode()
        {
            try { _testModeTimer?.Dispose(); } catch { }
            _testModeTimer = null;
        }
    }
}
