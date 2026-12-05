using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using opentuner;
using Serilog;

namespace OpenTuner.Linux.Core.Usb
{
    /// <summary>
    /// MiniTiouner (FTDI module or PicoTuner in USB mode) as a receiver
    /// source. Runs the same NimThread / stv0910 / stv6120 code as the
    /// Windows build, reads the TS from USB, and reports each receiver in
    /// the same <see cref="ReceiverStatus"/> as the IP back end, so the
    /// panels, Signal tab (all meters and the constellation), TS Info and
    /// Auto Scan work unchanged.
    /// </summary>
    public sealed class MinitiounerUsb : IReceiverSource
    {
        /// <summary>0 = the (first) USB receiver, 1 = a second USB receiver giving RX C / D.</summary>
        public int Unit { get; }
        /// <summary>USB devices (sysfs paths) this source must not take: those the other USB source has.</summary>
        public Func<IEnumerable<string>> Exclude { get; set; }
        /// <summary>Sysfs path(s) of the device this source has open (empty when stopped).</summary>
        public string[] ClaimedPaths { get; private set; } = new string[0];

        public MinitiounerUsb() : this(0) { }
        public MinitiounerUsb(int unit) { Unit = unit; }

        public event Action<int, ReceiverStatus> StatusChanged;
        public event Action<int, bool> LockChanged;

        public TsPipe[] Pipes { get; } = { new TsPipe(), new TsPipe(), new TsPipe(), new TsPipe() };
        public TsStats[] Stats { get; } = { new TsStats(), new TsStats(), new TsStats(), new TsStats() };

        private readonly ReceiverStatus[] _status = { new ReceiverStatus(), new ReceiverStatus() };
        private readonly TsInspector[] _ts = { new TsInspector(), new TsInspector() };
        private readonly long[] _downlinkKHz = new long[2];
        private readonly int[] _symbolRate = new int[2];
        private readonly bool[] _locked = new bool[2];
        private readonly DateTime[] _lastMeterPublish = new DateTime[2];
        private readonly byte[] _lnbPsu = new byte[2];   // 0 off, 1 13 V (V), 2 18 V (H)

        private LinuxSettings _s;
        private UsbNimInterface _hw;
        private ConcurrentQueue<TunerConfig> _queue;
        private Thread _nimThread;
        private readonly Thread[] _tsThreads = new Thread[2];
        private volatile bool _running;
        private long _lastStatusTicks;
        private DateTime _lastSeenCheck = DateTime.MinValue;
        private bool _seen;

        public bool Running => _running;
        public int Receivers { get; private set; } = 1;
        public string DeviceName { get; private set; } = "";
        public bool Live => _running && (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastStatusTicks)) < TimeSpan.TicksPerSecond * 3;

        /// <summary>A MiniTiouner is plugged in (sysfs check, at most every 2 s).</summary>
        public bool Seen
        {
            get
            {
                if (_running) return true;
                if ((DateTime.UtcNow - _lastSeenCheck).TotalSeconds < 2) return _seen;
                _lastSeenCheck = DateTime.UtcNow;
                string ignore;
                _seen = UsbNimInterface.Detect(Unit == 0 ? (_s?.UsbInterface ?? 0) : 0, out ignore, Exclude?.Invoke()) != null;
                return _seen;
            }
        }

        public void Bind(LinuxSettings settings) { _s = settings; }

        public ReceiverStatus GetStatus(int rx)
        {
            if (rx < 0 || rx > 1) return new ReceiverStatus();
            lock (_status) return _status[rx].Clone();
        }

        // ------------------------------------------------------------ start / stop

        public void Start(LinuxSettings settings)
        {
            if (_running) return;
            _s = settings;
            string message;
            // The second USB receiver takes whichever device the first didn't (PicoTuner first, then FTDI).
            var found = UsbNimInterface.Detect(Unit == 0 ? settings.UsbInterface : 0, out message, Exclude?.Invoke());
            if (found == null) throw new InvalidOperationException(message);
            Log.Information("MiniTiouner USB{Unit}: {Message}", Unit == 0 ? "" : " (RX C/D)", message);
            ClaimedPaths = found.Second != null ? new[] { found.Main.SysPath, found.Second.SysPath } : new[] { found.Main.SysPath };

            ModernTunerDiagnostics.Reset(Unit);
            var hw = new UsbNimInterface(found);
            if (hw.hw_init(0, 1, 2) != 0)
                throw new InvalidOperationException(found.Name + ": " + (hw.OpenError.Length > 0 ? hw.OpenError : "could not start"));
            _hw = hw;
            DeviceName = found.Name;
            Receivers = found.Receivers;
            if (Unit == 0) settings.UsbDetectedReceivers = Receivers;
            Interlocked.Exchange(ref _lastStatusTicks, 0);

            for (int rx = 0; rx < 2; rx++)
            {
                Pipes[rx].Reopen();
                Stats[rx].Reset();
                _ts[rx].Reset();
                _locked[rx] = false;
                lock (_status) _status[rx] = new ReceiverStatus();
            }
            for (int i = 0; i < 2; i++) _lnbPsu[i] = Psu(settings.LnbVoltage[i]);

            hw.hw_ts_led(0, false);
            hw.hw_ts_led(1, false);

            // Tune each receiver first: the NIM thread applies the queue on start.
            _queue = new ConcurrentQueue<TunerConfig>();
            for (int rx = 0; rx < Receivers; rx++)
                Enqueue(rx, settings.FrequencyKHz[rx], settings.SymbolRate[rx]);

            var nim = new NimThread(_queue, hw, OnNimStatus, false) { MeterReceivers = Receivers };
            ModernTunerDiagnostics.MetersUpdated += OnMeters;
            _running = true;
            int unit = Unit;
            _nimThread = new Thread(() =>
            {
                ModernTunerDiagnostics.Unit = unit;   // this device's meters (RX A/B or RX C/D)
                try { nim.worker_thread(); }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Error(ex, "MiniTiouner USB: NIM thread stopped");
                }
                Log.Information("MiniTiouner USB: NIM thread ended");
            }) { IsBackground = true, Name = Unit == 0 ? "NIM" : "NIM 2" };
            _nimThread.Start();

            for (int rx = 0; rx < Receivers; rx++)
            {
                if (!hw.HasTs(rx)) continue;
                int r = rx;
                _tsThreads[rx] = new Thread(() => TsLoop(r)) { IsBackground = true, Name = "USB TS " + (char)('A' + rx) };
                _tsThreads[rx].Start();
            }
            Log.Information("MiniTiouner USB: {Name} running, {Count} receiver(s)", DeviceName, Receivers);
        }

        public void Stop()
        {
            if (!_running && _hw == null) return;
            _running = false;
            ModernTunerDiagnostics.MetersUpdated -= OnMeters;
            ClaimedPaths = new string[0];
            if (_hw != null) _hw.Stopping = true;
            foreach (var t in _tsThreads) t?.Join(1500);
            _nimThread?.Join(3000);
            _hw?.hw_close();
            _hw = null;
            for (int rx = 0; rx < 2; rx++) { Pipes[rx].Close(); _tsThreads[rx] = null; }
            _nimThread = null;
            Log.Information("MiniTiouner USB: stopped");
        }

        public void Dispose() { Stop(); }

        // ------------------------------------------------------------ control

        private static byte Psu(int volts) { return (byte)(volts == 13 ? 1 : volts == 18 ? 2 : 0); }

        private void Enqueue(int rx, long downlinkKHz, int symbolRate)
        {
            // At or below the LO the frequency is already the IF (e.g. 1310 MHz straight in).
            long lo = _s.OffsetKHz[rx];
            long ifKHz = lo > 0 && downlinkKHz > lo ? downlinkKHz - lo : downlinkKHz;
            if (ifKHz < 144000 || ifKHz > 2450000)
            {
                Log.Warning("MiniTiouner USB: RX {Rx} IF {If} kHz is outside the tuner range (downlink {Down} kHz, LO {Lo} kHz)",
                    (char)('A' + rx), ifKHz, downlinkKHz, _s.OffsetKHz[rx]);
                return;
            }
            _downlinkKHz[rx] = downlinkKHz;
            _symbolRate[rx] = symbolRate;
            var config = new TunerConfig
            {
                tuner = (byte)(rx + 1),             // 1 = top demodulator (RX A), 2 = bottom (RX B)
                frequency = (uint)ifKHz,
                symbol_rate = (uint)symbolRate,
                rf_input = _s.RfPort[rx] == 1 ? nim.NIM_INPUT_BOTTOM : nim.NIM_INPUT_TOP,
                lnba_psu = _lnbPsu[0],
                lnbb_psu = _lnbPsu[1],
                tone_22kHz_P1 = false
            };
            Log.Information("MiniTiouner USB: RX {Rx} tune {Down} kHz (IF {If} kHz), {Sr} kS, RF {Rf}",
                (char)('A' + rx), downlinkKHz, ifKHz, symbolRate, _s.RfPort[rx] == 1 ? "B" : "A");
            _queue.Enqueue(config);
        }

        public void Tune(int rx, long downlinkKHz, int symbolRate)
        {
            if (!_running || rx < 0 || rx >= Receivers || downlinkKHz <= 0 || symbolRate <= 0) return;
            Enqueue(rx, downlinkKHz, symbolRate);
            _ts[rx].Reset();
        }

        public void SetLnbVoltage(int input, int volts)
        {
            if (_s == null || input < 0 || input > 1) return;
            _s.LnbVoltage[input] = volts;
            _lnbPsu[input] = Psu(volts);
            if (_running && _hw != null)
                _hw.hw_set_polarization_supply((byte)input, volts != 0, volts == 18);
        }

        // ------------------------------------------------------------ TS

        private void TsLoop(int rx)
        {
            var raw = new byte[16384];
            var data = new byte[16384];
            int errors = 0;
            while (_running)
            {
                int n;
                try { n = _hw.ReadTs(rx, raw, data); }
                catch (Exception ex) { Log.Warning(ex, "USB TS {Rx}", rx); break; }
                if (n == -2) { Log.Warning("MiniTiouner USB: device unplugged"); break; }
                if (n < 0) { if (++errors > 20) { Log.Warning("MiniTiouner USB: TS {Rx} read errors", (char)('A' + rx)); Thread.Sleep(200); errors = 0; } continue; }
                errors = 0;
                if (n == 0) continue;
                Pipes[rx].Write(data, 0, n);
                _ts[rx].Feed(data, n, Stats[rx]);
            }
        }

        // ------------------------------------------------------------ status

        private void OnNimStatus(TunerStatus t)
        {
            if (!_running) return;
            Interlocked.Exchange(ref _lastStatusTicks, DateTime.UtcNow.Ticks);
            Publish(0, t.T1P2_demod_status, t.T1P2_mer, t.T1P2_modcode, t.T1P2_short_frame, t.T1P2_pilots, t.T1P2_symbol_rate,
                t.T1P2_ber, t.errors_ldpc_count, t.T1P2_frequency_carrier_offset, t.T1P2_rf_input, t.T1P2_agc1_gain, t.T1P2_agc2_gain, t.T1P2_constellation);
            if (Receivers > 1)
                Publish(1, t.T2P1_demod_status, t.T2P1_mer, t.T2P1_modcode, t.T2P1_short_frame, t.T2P1_pilots, t.T2P1_symbol_rate,
                    t.T2P1_ber, 0, t.T2P1_frequency_carrier_offset, t.T2P1_rf_input, t.T2P1_agc1_gain, t.T2P1_agc2_gain, t.T2P1_constellation);
        }

        private void Publish(int rx, byte demod, int merTenths, uint modcod, bool shortFrame, bool pilots, uint symbolRate,
            uint ber, uint ldpc, int carrierOffset, byte rfInput, ushort agc1, ushort agc2, byte[,] constellation)
        {
            var st = new ReceiverStatus { ScanState = demod, UpdatedUtc = DateTime.UtcNow };
            bool locked = st.Locked;
            st.FrequencyKHz = _downlinkKHz[rx];
            st.SymbolRate = locked && symbolRate > 0 ? (int)Math.Round(symbolRate / 1000.0) : _symbolRate[rx];
            st.RfPort = rfInput == nim.NIM_INPUT_BOTTOM ? 1 : 0;
            st.Agc1 = agc1; st.Agc2 = agc2;
            st.CarrierOffset = carrierOffset.ToString(CultureInfo.InvariantCulture);
            st.Ber = ber.ToString(CultureInfo.InvariantCulture);
            st.LdpcErrors = ldpc.ToString(CultureInfo.InvariantCulture);
            st.Lnb = LnbText();
            if (locked)
            {
                double mer = merTenths / 10.0;
                st.Mer = mer.ToString("0.0", CultureInfo.InvariantCulture);
                string text; double threshold;
                var names = demod == 2 ? lookups.modcod_lookup_dvbs2 : lookups.modcod_lookup_dvbs;
                var thresholds = demod == 2 ? lookups.modcod_lookup_dvbs2_threshold : lookups.modcod_lookup_dvbs_threshold;
                if (names.TryGetValue(modcod, out text)) st.Modcod = text;
                if (thresholds.TryGetValue(modcod, out threshold))
                    st.Margin = (mer - threshold).ToString("0.0", CultureInfo.InvariantCulture);
                if (demod == 2) { st.Frame = shortFrame ? "S" : "L"; st.Pilots = pilots ? "Y" : "N"; }
                st.Constellation = constellation;
                var ts = _ts[rx];
                st.Service = ts.Service; st.Provider = ts.Provider; st.VideoType = ts.Video; st.AudioType = ts.Audio;
                double nulls = Stats[rx].NullPercent;
                if (!double.IsNaN(nulls)) st.NullPercent = Math.Round(nulls).ToString(CultureInfo.InvariantCulture);
            }
            ApplyMeters(rx, st);
            lock (_status) _status[rx] = st;

            if (locked != _locked[rx])
            {
                _locked[rx] = locked;
                Log.Information("MiniTiouner USB: RX {Rx} {State}", (char)('A' + rx), locked ? "locked " + st.StateText + " " + st.Modcod : "lost lock");
                if (!locked) { Pipes[rx].Flush(); _ts[rx].Reset(); }
                try { _hw?.hw_ts_led(rx, locked); } catch (OperationCanceledException) { }
                LockChanged?.Invoke(rx, locked);
            }
            StatusChanged?.Invoke(rx, st.Clone());
        }

        private string LnbText()
        {
            string[] names = { "off", "13V", "18V" };
            return "A " + names[_lnbPsu[0]] + ", B " + names[_lnbPsu[1]];
        }

        private void ApplyMeters(int rx, ReceiverStatus st)
        {
            var m = ModernTunerDiagnostics.Get(Unit * 2 + rx);
            if (m.Dstatus < 0 || (DateTime.UtcNow - m.UpdatedUtc).TotalSeconds > 2) return;
            st.Dstatus = m.Dstatus;
            st.Ldi = m.Carrier;
            st.Tmg = m.Timing;
        }

        /// <summary>Fast meter reads (Signal tab on screen): republish at most every 60 ms.</summary>
        private void OnMeters(int index)
        {
            if (index / 2 != Unit) return;   // the other USB receiver's meters
            int rx = index % 2;
            if (!_running || rx >= Receivers) return;
            var now = DateTime.UtcNow;
            if ((now - _lastMeterPublish[rx]).TotalMilliseconds < 60) return;
            _lastMeterPublish[rx] = now;
            ReceiverStatus st;
            lock (_status)
            {
                if (_status[rx].ScanState < 0) return;
                st = _status[rx].Clone();
            }
            ApplyMeters(rx, st);
            var m = ModernTunerDiagnostics.Get(Unit * 2 + rx);
            if (st.Locked && m.MerTenths > 0) st.Mer = (m.MerTenths / 10.0).ToString("0.0", CultureInfo.InvariantCulture);
            StatusChanged?.Invoke(rx, st);
        }
    }
}
