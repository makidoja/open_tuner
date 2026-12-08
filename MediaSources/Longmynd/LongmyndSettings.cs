using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace opentuner.MediaSources.Longmynd
{
    public class LongmyndSettings
    {
        // websocket
        public string LongmyndWSHost = "192.168.0.109";        
        public int LongmyndWSPort = 8080;

        // mqtt
        public string LongmyndMqttHost = "192.168.0.178";
        public int LongmyndMqttPort = 1883;
        public string CmdTopic = "cmd/longmynd/";

        // general
        public int TS_Port = 1234;

        // When Longmynd reports a different TS address/port from the one OpenTuner listens
        // on, set it once per connection so the video starts. false = leave it to another client.
        public bool SetTsOnConnect = true;

        public byte DefaultInterface = 0;   // 0 = ws 1 = mqtt

        public uint Offset1 = 9750000;

        // From DH1RK's fork:
        // Address Longmynd sends the TS to: empty = this PC (Auto). A multicast address
        // (224.0.0.0 - 239.255.255.255) makes OpenTuner join that group, so several PCs can watch.
        public string TS_Address = "";
        // Reference error of the tuner in ppm of the IF: added when tuning, taken off the reported frequency.
        public double FreqCorrectionPpm = 0;
        // Connection timing (v1.7.7): pause between reconnect attempts, monitor silence before the
        // monitor socket is replaced, and lock-without-TS time before the video is recovered.
        public int ReconnectDelaySeconds = 3;
        public int MonitorWatchdogSeconds = 5;
        public int TsLossSeconds = 3;
        // Diagnostics: only receive the TS on TS_Address:TS_Port, no Longmynd control.
        public bool TestMode = false;
        public uint DefaultVolume = 50;
        public bool DefaultMuted = true;

    }
}
