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
            demodState = 4;
            VideoChangeCB?.Invoke(1, true);
        }

        private void TestModeTick(object state)
        {
            long last = Interlocked.Read(ref _testModeLastData);
            bool stop;
            lock (_testModeLock)
            {
                stop = _testModeVideo && last != 0 && Clock.ElapsedMilliseconds - last > TestModeGapMs;
                if (stop) _testModeVideo = false;
            }
            if (!stop) return;
            Log.Warning("Longmynd test mode: no TS for {Gap} ms, stopping video", TestModeGapMs);
            demodState = 0;
            VideoChangeCB?.Invoke(1, false);
        }

        private void StopTestMode()
        {
            try { _testModeTimer?.Dispose(); } catch { }
            _testModeTimer = null;
        }
    }
}
