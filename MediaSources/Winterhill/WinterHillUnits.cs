using System.Collections.Generic;
using Serilog;

namespace opentuner.MediaSources.WinterHill
{
    /// <summary>
    /// Up to 8 receivers from several Winter Hill units, numbered one after another (after DH1RK's OpenReceiver,
    /// which joins several tuners into one source): PicoTuner 1 (RX 1-2), PicoTuner 2 (RX 3-4) and a third unit
    /// for RX 5-8, a BATC Winter Hill on the network or the SDR on this PC (sdrwh, a Winter Hill on 127.0.0.1).
    /// Each unit keeps its own address, base port, status port (base+1) and TS ports (base+41..); a receiver's
    /// commands, TS and status go to and come from its own unit.
    /// </summary>
    public partial class WinterHillSource
    {
        internal sealed class WhUnit
        {
            public int Index;       // 0, 1, 2
            public string Name;
            public string Host;
            public int BasePort;
            public int First;       // its first receiver (0-based, global)
            public int Count;
            public bool Pico;       // a PicoTuner (LNB supply, its own control ports)
            public bool Local;      // on this PC (the SDR): only listen to this PC
        }

        private readonly List<WhUnit> _units = new List<WhUnit>();

        /// <summary>More than one unit (two PicoTuners, or PicoTuners and a third unit).</summary>
        private bool MultiUnit => _units.Count > 1;

        private WhUnit UnitFor(int rx)
        {
            foreach (var u in _units)
                if (rx >= u.First && rx < u.First + u.Count) return u;
            return _units.Count > 0 ? _units[0] : null;
        }

        private WhUnit AddUnit(string name, string host, int basePort, int count, bool pico, bool local)
        {
            int first = 0;
            foreach (var u in _units) first += u.Count;
            var unit = new WhUnit { Index = _units.Count, Name = name, Host = host, BasePort = basePort, First = first, Count = count, Pico = pico, Local = local };
            _units.Add(unit);
            Log.Information("Receivers: {Name} {Host}:{Port} is RX {From}-{To}", name, host, basePort, first + 1, first + count);
            return unit;
        }

        private LongmyndBridge _lmBridge;

        private void StopLongmyndBridge()
        {
            try { _lmBridge?.Dispose(); } catch { }
            _lmBridge = null;
        }

        /// <summary>The third unit (RX 5-8) with the PicoTuners: a BATC Winter Hill, the SDR on this PC, or a Longmynd.
        /// False (with the reason) when it can't be used.</summary>
        private bool AddThirdUnit(out string error)
        {
            error = "";
            int basePort = _settings.ThirdUnitBasePort;
            foreach (var u in _units)
                if (System.Math.Abs(u.BasePort - basePort) < 100)
                {
                    error = "The third unit's base port " + basePort + " is within 100 of " + u.Name + "'s (" + u.BasePort + "): give it its own, e.g. 10100.";
                    return false;
                }
            if (_settings.ThirdUnitKind == 2)
            {
                _sdrBase = basePort;
                _sdrReceivers = System.Math.Max(1, System.Math.Min(4, _settings.ThirdUnitSdrReceivers));
                if (!StartSdr(out error)) return false;
                AddUnit("SDR on this PC", "127.0.0.1", basePort, _sdrReceivers, false, true);
                return true;
            }
            if (_settings.ThirdUnitKind == 3)
            {
                System.Net.IPAddress a;
                string host = (_settings.ThirdUnitHost ?? "").Trim();
                if (!System.Net.IPAddress.TryParse(host, out a))
                {
                    error = "The Longmynd beside the PicoTuners needs its IPv4 address (SOURCE SETTINGS).";
                    return false;
                }
                StopLongmyndBridge();
                _lmBridge = new LongmyndBridge(host, _settings.ThirdUnitLongmyndWsPort, _settings.ThirdUnitLongmyndTsPort, basePort);
                if (!_lmBridge.Start(out error)) { _lmBridge = null; return false; }
                AddUnit("Longmynd " + host, "127.0.0.1", basePort, 1, false, true);
                return true;
            }
            if (_settings.ThirdUnitKind == 1)
            {
                System.Net.IPAddress a;
                string host = (_settings.ThirdUnitHost ?? "").Trim();
                if (!System.Net.IPAddress.TryParse(host, out a))
                {
                    error = "The Winter Hill for RX 5-8 needs its IPv4 address (SOURCE SETTINGS).";
                    return false;
                }
                AddUnit("Winter Hill " + host, host, basePort, 4, false, false);
                return true;
            }
            return true;
        }

        private bool ThirdUnitIsSdr => _settings.DefaultInterface == 2 && _settings.ThirdUnitKind == 2;
    }
}
