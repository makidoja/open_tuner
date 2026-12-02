using Serilog;

namespace opentuner.MediaSources.Longmynd
{
    /// <summary>
    /// Modern UI hooks for the Longmynd (M0DNY / Phil Crump longmynd with -W web socket):
    /// LO offset, RF input and LNB supply, as for the MiniTiouner and WinterHill sources.
    /// RF input and LNB supply use longmynd's control commands "T&lt;port&gt;" and
    /// "V&lt;enabled&gt;,&lt;horizontal&gt;" (web/web.c); they are web-socket only, the MQTT
    /// variant has no documented topics for them.
    /// </summary>
    public partial class LongmyndSource
    {
        // Last values reported by longmynd's monitor socket (packet.rx).
        private volatile int _reportedRfPort = -1;
        private volatile bool _reportedLnbEnabled;
        private volatile bool _reportedLnbHorizontal;
        private volatile bool _reportedLnbKnown;

        internal void RememberReportedHardware(int rfport, bool lnbEnabled, bool lnbHorizontal)
        {
            _reportedRfPort = rfport;
            _reportedLnbEnabled = lnbEnabled;
            _reportedLnbHorizontal = lnbHorizontal;
            _reportedLnbKnown = true;
        }

        private bool ControlSocketOpen =>
            _settings.DefaultInterface == 0 && controlWS != null && controlWS.ReadyState == WebSocketSharp.WebSocketState.Open;

        /// <summary>IF to send for an RF frequency: below the LO it already is an IF (LO 0 = no offset).</summary>
        private uint ToIfKHz(uint frequency)
        {
            return _settings.Offset1 > 0 && frequency > _settings.Offset1 ? frequency - _settings.Offset1 : frequency;
        }

        public bool ModernSupportsLnbPower => ControlSocketOpen;

        public int ModernGetLnbVoltage(int output)
        {
            if (output != 0 || !_reportedLnbKnown || !_reportedLnbEnabled) return 0;
            return _reportedLnbHorizontal ? 18 : 13;
        }

        public void ModernSetLnbVoltage(int output, int volts)
        {
            if (output != 0 || !ControlSocketOpen) return;
            if (volts != 0 && volts != 13 && volts != 18) return;
            string command = "V" + (volts == 0 ? "0" : "1") + "," + (volts == 18 ? "1" : "0");
            Log.Information("Modern UI: Longmynd LNB supply -> {Volts} V ({Command})", volts, command);
            try { controlWS.Send(command); }
            catch (System.Exception ex) { Log.Warning(ex, "Longmynd LNB command failed"); }
        }

        public string ModernGetRfInput(int tuner)
        {
            if (tuner != 0 || _reportedRfPort < 0) return "—";
            return _reportedRfPort == 1 ? "B" : "A";
        }

        public void ModernSetRfInput(int tuner, int input)
        {
            if (tuner != 0 || (input != 0 && input != 1) || !ControlSocketOpen) return;
            Log.Information("Modern UI: Longmynd RF input -> {Input}", input == 1 ? "B" : "A");
            try { controlWS.Send("T" + input); }
            catch (System.Exception ex) { Log.Warning(ex, "Longmynd RF input command failed"); }
        }

        public long ModernGetOffset(int tuner)
        {
            return tuner == 0 ? _settings.Offset1 : 0;
        }

        public void ModernSetOffset(int tuner, long offsetKHz)
        {
            if (tuner != 0 || offsetKHz < 0 || offsetKHz > 15000000) return;
            if (_settings.Offset1 == (uint)offsetKHz) return;
            // Same as "Tuner 1 Freq Offset" in the Longmynd settings, and kept for next time.
            _settings.Offset1 = (uint)offsetKHz;
            try { _settingsManager.SaveSettings(_settings); } catch { }
            Log.Information("Modern UI: Longmynd LO offset -> {Offset} kHz", offsetKHz);
        }
    }
}
