using Newtonsoft.Json;
using Serilog;
using System;
using WebSocketSharp;
using System.Timers;

namespace opentuner.MediaSources.WinterHill
{
    public partial class WinterHillSource
    {
        // ws interface
        private WebSocket controlWS;        // longmynd control ws websocket
        private WebSocket monitorWS;        // longmynd monitor ws websocket

        private void WSSetFrequency(int device, int freq, int sr)
        {           
            controlWS.Send("F" + (device + 1).ToString() + "," + freq + "," + sr.ToString() + "," + _current_offset[device]);
        }

        private void WSSetTS(int device)
        {
            string wh_command = ("U" + (device + 1).ToString() + "," + _LocalIp.ToString());
            if (controlWS == null || !controlWS.IsAlive)
            {
                Log.Warning("WinterHill: cannot send '{Cmd}', the control connection is not open", wh_command);
                return;
            }
            Log.Information("WinterHill: control command '{Cmd}' (send RX{Rx} TS to {Ip})", wh_command, device + 1, _LocalIp);
            controlWS.Send(wh_command);
        }

        private void connectWebsockets()
        {

            string url = "ws://" + _settings.WinterHillWSHost + ":" + _settings.WinterHillWSPort.ToString() + "/ ";

            monitorWS = new WebSocket(url, "monitor");
            monitorWS.OnOpen += Monitorws_OnOpen;
            monitorWS.OnMessage += Monitorws_OnMessage;
            monitorWS.OnClose += Monitorws_OnClose;
            monitorWS.OnError += MonitorWS_OnError;
            monitorWS.ConnectAsync();

            controlWS = new WebSocket(url, "control");
            controlWS.OnClose += Controlws_OnClose;
            controlWS.OnMessage += Controlws_OnMessage;
            controlWS.OnOpen += Controlws_OnOpen;
            controlWS.OnError += ControlWS_OnError;
            controlWS.ConnectAsync();

        }

        private void ControlWS_OnError(object sender, ErrorEventArgs e)
        {
            debug("ControlWS_OnError: " + e.ToString());
        }

        private void MonitorWS_OnError(object sender, ErrorEventArgs e)
        {
            debug("MonitorWS_OnError: " + e.ToString());
        }

        private void OnTimeoutEvent(object sender, ElapsedEventArgs e)
        {
            debug("Monitor WS Timeout");
            WebSocketTimeout();
            if (monitorWS.IsAlive)
            {
                debug("Closing Monitor WS");
                monitorWS.Close();
            }
            _connected = false;
            if (controlWS.IsAlive)
            {
                debug("Closing Control WS");
                controlWS.Close();
            }
        }

        private void Monitorws_OnOpen(object sender, EventArgs e)
        {
            debug("Success: Monitor WS Open");
            _connected = true;
        }



        public void debug(string msg)
        {
            Log.Information(msg);
        }

        private void Controlws_OnOpen(object sender, EventArgs e)
        {
            debug("Success: Control WS Open");
        }


        private void Controlws_OnMessage(object sender, MessageEventArgs e)
        {
        }

        private void Controlws_OnClose(object sender, CloseEventArgs e)
        {
            debug("Error: Control WS Closed - Check WS IP");
            debug("Attempting to reconnect...");
            controlWS.ConnectAsync();
        }

        private void Monitorws_OnClose(object sender, CloseEventArgs e)
        {
            debug("Error: Monitor WS Closed - Check WS IP");
            debug("Attempting to reconnect...");
            monitorWS.ConnectAsync();
        }

        private void Monitorws_OnMessage(object sender, MessageEventArgs e)
        {
            monitorMessage mm = JsonConvert.DeserializeObject<monitorMessage>(e.Data);
            FeedSignalTabFromWebSocket(mm);
            UpdateInfo(mm);
        }

        private bool wsSignalFeedLogged;

        // BATC Winter Hill over WebSocket: give the Signal tab the lock state,
        // MER, margin and stream details (the UDP mode already does this).
        // The WebSocket status has no AGC, lock-detector or constellation
        // data, so the tab shows its IP-mode panel.
        private void FeedSignalTabFromWebSocket(monitorMessage mm)
        {
            if (mm == null || mm.rx == null) return;
            try
            {
                for (int c = 0; c < mm.rx.Length - 1 && c < 4; c++)
                {
                    ReceiverMessage rx = mm.rx[c + 1];
                    if (rx == null || rx.rx == 99) continue;
                    ModernTunerDiagnostics.UpdateIpStatus(c, rx.scanstate,
                        string.IsNullOrEmpty(rx.mer) ? null : rx.mer,
                        string.IsNullOrEmpty(rx.dbmargin) ? null : rx.dbmargin,
                        string.IsNullOrEmpty(rx.modcod) ? null : rx.modcod,
                        null, null, rx.video_type, rx.audio_type, null);
                }
                if (!wsSignalFeedLogged)
                {
                    wsSignalFeedLogged = true;
                    Log.Information("WinterHill (WebSocket): Signal tab fed from monitor status, {Count} receivers", mm.rx.Length - 1);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WinterHill (WebSocket): Signal tab feed failed");
            }
        }

        public void DisconnectWebsockets()
        {
            _connected = false;
            
            if (monitorWS != null)
            {
                if (monitorWS.IsAlive)
                    monitorWS?.Close();
            }

            if (controlWS != null)
            {
                if (controlWS.IsAlive)
                    controlWS?.Close();
            }
        }
    }

    [Serializable]
    public class ReceiverMessage
    {
        public int rx;
        public int scanstate;
        public string service_name;
        public string service_provider_name;
        public string mer;
        public string dbmargin;
        public string frequency;
        public string symbol_rate;
        public string modcod;
        public string null_percentage;
        public string video_type;
        public string audio_type;
        public string ts_addr;
        public string ts_port;
        public int rfport;

        // PicoTuneWH enhanced status (ptwh0v3e-m5 and later); null when not sent.
        public string ber;              // $11 errors per 10,000 bits
        public string ldpc_errors;      // $21
        public string carrier_offset;   // $45 Hz
        public short? rf_level;         // dBm, from $43/$44 AGC via the USB calibration
    }


    [Serializable]
    public class monitorMessage
    {
        public string type;
        public double timestamp;
        public ReceiverMessage[] rx;
    }
}
