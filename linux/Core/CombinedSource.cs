using System;
using System.Text.Json;
using Serilog;

namespace OpenTuner.Linux.Core
{
    /// <summary>
    /// Two receivers at once: a MiniTiouner / PicoTuner on USB gives RX A / B, and RX C / D come
    /// from a network receiver (a PicoTuner in WinterHill mode, or a BATC WinterHill) or from a
    /// second USB device (CombinedNetType 0 / 2 / 1).
    ///
    /// The network side runs on its own copy of the settings in which RX C / D are its
    /// receivers 1 / 2 (index 0 / 1). Before every tune / LNB change the current values of
    /// RX C / D are copied into that copy, so changes made in the panels always apply.
    /// Either side may fail to start; the other keeps working.
    /// </summary>
    public sealed class CombinedSource : IReceiverSource
    {
        private const int UsbCount = 2;   // RX A / B; RX C / D are the network receiver's 1 / 2

        private readonly IReceiverSource _usb;
        private readonly PicoTunerIp _net;
        private readonly IReceiverSource _usb2;
        private IReceiverSource _second;          // _net or _usb2: RX C / D
        private LinuxSettings _s, _netSettings;

        public event Action<int, ReceiverStatus> StatusChanged;
        public event Action<int, bool> LockChanged;

        public CombinedSource(IReceiverSource usb, PicoTunerIp net, IReceiverSource usb2)
        {
            _usb = usb;
            _net = net;
            _usb2 = usb2;
            _second = net;
            _usb.StatusChanged += (rx, st) => { if (Running && rx < UsbCount) StatusChanged?.Invoke(rx, st); };
            _usb.LockChanged += (rx, l) => { if (Running && rx < UsbCount) LockChanged?.Invoke(rx, l); };
            foreach (IReceiverSource side in new[] { (IReceiverSource)net, usb2 })
            {
                var src = side;
                src.StatusChanged += (rx, st) => { if (Running && src == _second && rx < 2) StatusChanged?.Invoke(rx + UsbCount, st); };
                src.LockChanged += (rx, l) => { if (Running && src == _second && rx < 2) LockChanged?.Invoke(rx + UsbCount, l); };
            }
        }

        /// <summary>RX C / D come from a second USB device.</summary>
        public bool SecondIsUsb => _second == _usb2;

        public bool Running { get; private set; }
        public bool UsbRunning => _usb.Running;
        public bool NetRunning => _second.Running;
        public bool Live => (_usb.Running && _usb.Live) || (_second.Running && _second.Live);
        public bool Seen => _usb.Seen || _second.Seen;

        /// <summary>Why a side didn't start (empty when it did).</summary>
        public string UsbError { get; private set; } = "";
        public string NetError { get; private set; } = "";

        public TsPipe[] Pipes => new[] { _usb.Pipes[0], _usb.Pipes[1], _second.Pipes[0], _second.Pipes[1] };
        public TsStats[] Stats => new[] { _usb.Stats[0], _usb.Stats[1], _second.Stats[0], _second.Stats[1] };

        /// <summary>The settings the network side runs on (its receivers 1 / 2 = RX C / D).</summary>
        public static LinuxSettings NetworkSettings(LinuxSettings s)
        {
            var copy = JsonSerializer.Deserialize<LinuxSettings>(JsonSerializer.Serialize(s));
            copy.ReceiverType = s.CombinedNetType == 2 ? 2 : s.CombinedNetType == 1 ? 1 : 0;
            copy.SecondPicoTuner = false;
            copy.Receivers = 2;
            copy.ReceiverLimit = 2;   // a BATC WinterHill: only its RX 1 / 2 (RX C / D here)
            CopyRxCd(s, copy);
            return copy;
        }

        private static void CopyRxCd(LinuxSettings from, LinuxSettings to)
        {
            for (int i = 0; i < 2; i++)
            {
                to.FrequencyKHz[i] = from.FrequencyKHz[i + UsbCount];
                to.SymbolRate[i] = from.SymbolRate[i + UsbCount];
                to.OffsetKHz[i] = from.OffsetKHz[i + UsbCount];
                to.RfPort[i] = from.RfPort[i + UsbCount];
                to.LnbVoltage[i] = from.LnbVoltage[i + UsbCount];
            }
        }

        public void Start(LinuxSettings settings)
        {
            _s = settings;
            UsbError = NetError = "";
            Running = true;

            try { _usb.Start(settings); }
            catch (Exception ex)
            {
                UsbError = ex.Message;
                Log.Warning(ex, "Combined: USB receiver (RX A/B) did not start");
                try { _usb.Stop(); } catch { }
            }

            _second = settings.CombinedNetType == 1 ? _usb2 : _net;
            _netSettings = NetworkSettings(settings);
            try { _second.Start(_netSettings); }
            catch (Exception ex)
            {
                NetError = ex.Message;
                Log.Warning(ex, "Combined: second receiver (RX C/D) did not start");
                try { _second.Stop(); } catch { }
            }

            if (!_usb.Running && !_second.Running)
            {
                Running = false;
                throw new InvalidOperationException("USB: " + UsbError + "  •  Network: " + NetError);
            }
            Log.Information("Combined source: USB (RX A/B) {Usb}, {Kind} (RX C/D) {Net}",
                _usb.Running ? "running" : "not running: " + UsbError,
                settings.CombinedNetType == 2 ? "BATC WinterHill" : settings.CombinedNetType == 1 ? "second USB device" : "PicoTuner",
                !_second.Running ? "not running: " + NetError
                    : SecondIsUsb ? "running" : "at " + _net.Host + ", base port " + _netSettings.IpBasePort);
        }

        public void Stop()
        {
            Running = false;
            try { _usb.Stop(); } catch (Exception ex) { Log.Warning(ex, "Combined: USB stop"); }
            try { _second.Stop(); } catch (Exception ex) { Log.Warning(ex, "Combined: RX C/D stop"); }
        }

        public void Tune(int rx, long downlinkKHz, int symbolRate)
        {
            if (rx < UsbCount) { if (_usb.Running) _usb.Tune(rx, downlinkKHz, symbolRate); return; }
            if (!_second.Running || _netSettings == null) return;
            CopyRxCd(_s, _netSettings);                 // current LO / RF input of RX C / D
            _second.Tune(rx - UsbCount, downlinkKHz, symbolRate);
        }

        public void SetLnbVoltage(int input, int volts)
        {
            if (input < UsbCount) { if (_usb.Running) _usb.SetLnbVoltage(input, volts); return; }
            if (!_second.Running || _netSettings == null) return;
            _s.LnbVoltage[input] = volts;
            CopyRxCd(_s, _netSettings);
            _second.SetLnbVoltage(input - UsbCount, volts);
        }

        public ReceiverStatus GetStatus(int rx)
        {
            return rx < UsbCount ? _usb.GetStatus(rx) : _second.GetStatus(rx - UsbCount);
        }

        public void Dispose() { Stop(); }
    }
}
