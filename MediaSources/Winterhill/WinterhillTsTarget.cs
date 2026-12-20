using System.Linq;
﻿using System.Collections.Generic;
using System.Drawing;
using Serilog;

namespace opentuner.MediaSources.WinterHill
{
    // Choosing where the Winter Hill / PicoTuner sends each receiver's TS, so a
    // second PC (e.g. a laptop) can take the stream from inside OpenTuner.
    public partial class WinterHillSource
    {
        private readonly string[] _tsDestination = System.Linq.Enumerable.Repeat("", GlobalDefines.MaxReceivers).ToArray();

        // WebSocket: once connected. UDP (Winter Hill / PicoTuner): as soon as we are
        // listening, because a receiver still sending to another PC sends its status
        // there too, so this PC stays "CONNECTING" until the TS is pulled over.
        public override bool SupportsTsRedirect => _connected || (hw_device != 1 && _udpListening);

        public override string LocalTsAddress => _LocalIp ?? "";

        public override IList<string> LocalTsAddressChoices => new List<string>(_detectedIps);

        public override void SetLocalTsAddress(string address)
        {
            if (string.IsNullOrEmpty(address) || !_detectedIps.Contains(address)) return;
            _LocalIp = address;
            _settings.TsLocalIp = address;
            _settingsManager.SaveSettings(_settings);
            Log.Information("WinterHill: TS address for this PC set to " + address);
        }

        public override string TsDestination(int device)
        {
            return device >= 0 && device < _tsDestination.Length ? _tsDestination[device] ?? "" : "";
        }

        private bool IsThisPc(string address)
        {
            if (string.IsNullOrEmpty(address)) return true; // unknown: don't flag
            return address.Trim() == _LocalIp || _detectedIps.Contains(address.Trim());
        }

        public override void SendTsToThisPc(int device)
        {
            if (device < 0 || device >= ts_devices) return;
            if (string.IsNullOrEmpty(_LocalIp))
            {
                Log.Warning("WinterHill: no local IP address to send the TS to");
                return;
            }

            Log.Information("WinterHill: sending RX" + (device + 1) + " TS to " + _LocalIp +
                " (mode " + (hw_device == 1 ? "WebSocket" : IsSdrOnThisPc ? "SDR on this PC" : hw_device == 3 ? "Winter Hill UDP" : "PicoTuner UDP") +
                ", this PC's addresses: " + string.Join(", ", _detectedIps) + ")");

            if (hw_device == 1)
                WSSetTS(device);
            else if (_current_frequency[device] > 0 && _current_sr[device] > 0)
                // PicoTuner / Winter Hill UDP send the TS to whoever tunes them,
                // so re-send the current tune from this PC.
                SetFrequency(device, (uint)_current_frequency[device], (uint)_current_sr[device], false);
            else
                // Nothing tuned from this PC yet (e.g. still CONNECTING because the
                // receiver reports to another PC): tune the saved default instead.
                SetFrequency(device, _settings.DefaultFrequency[device], _settings.DefaultSR[device], true);

            VideoChangeCB?.Invoke(device + 1, false);
            playing[device] = false;
            _tuner_properties[device]?.UpdateColor("demodstate", Color.PaleVioletRed);
            demodstate[device] = -1;
        }
    }
}
