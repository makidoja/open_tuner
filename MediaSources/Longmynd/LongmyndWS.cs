using Newtonsoft.Json;
using opentuner.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WebSocketSharp;
using System.Drawing;
using Serilog;

namespace opentuner.MediaSources.Longmynd
{
    public partial class LongmyndSource
    {
        // ws interface
        private WebSocket controlWS;        // longmynd control ws websocket
        private WebSocket monitorWS;        // longmynd monitor ws websocket

        // Longmynd fixes adapted from DH1RK's fork (github.com/DH1RK/open_tuner, issues #16, #247):
        // Set by CloseWebsockets() so the OnClose handlers stop reconnecting when we close
        // ourselves; otherwise our own Close() triggers another Connect() and exit hangs.
        private volatile bool _closing;
        // Pause between reconnect attempts: a refused connection fails at once and would spin.
        private int ReconnectDelayMs => Math.Max(1, Math.Min(60, _settings.ReconnectDelaySeconds)) * 1000;
        // One reconnect at a time per socket (0 = idle, 1 = reconnecting).
        private int _monitorReconnecting, _controlReconnecting;
        // The TS address was checked (and set if needed) once on this connection.
        private volatile bool _ts_address_checked;
        private int _monitor_message_failures;


        public void WSSetTS(string ip, int port)
        {
            Log.Information(ip.ToString() + " - " + port.ToString());
            controlWS.Send("U" + ip + ":" + port);
        }

        private void WSSetFrequency(uint frequency, uint symbol_rate)
        {
            // ToIfKHz: a frequency below the LO is already an IF (no uint wrap-around).
            controlWS.Send("C" + TuneIfKHz(frequency).ToString() + "," + symbol_rate.ToString());
        }

        private void connectWebsockets()
        {
            _closing = false;

            string url = "ws://" + _settings.LongmyndWSHost + ":" + _settings.LongmyndWSPort.ToString() + "/ ";

            monitorWS = NewSocket(true);
            monitorWS.ConnectAsync();

            controlWS = NewSocket(false);
            controlWS.ConnectAsync();

            // Watchdog (DH1RK): now and then longmynd sends nothing to a new monitor connection
            // although it is open. After 5 s without a message the monitor socket is replaced.
            System.Threading.Interlocked.Exchange(ref _lastMonitorMessage, Clock.ElapsedMilliseconds);
            _monitorWatchdog?.Dispose();
            _monitorWatchdog = new System.Threading.Timer(MonitorWatchdogTick, null, 2000, 2000);
        }

        private long _lastMonitorMessage;
        private System.Threading.Timer _monitorWatchdog;
        private int MonitorSilenceMs => Math.Max(2, Math.Min(60, _settings.MonitorWatchdogSeconds)) * 1000;

        private void MonitorWatchdogTick(object state)
        {
            CheckTsLoss();
            WebSocket ws = monitorWS;
            if (_closing || ws == null || ws.ReadyState != WebSocketState.Open) return;
            if (Clock.ElapsedMilliseconds - System.Threading.Interlocked.Read(ref _lastMonitorMessage) < MonitorSilenceMs) return;

            Log.Warning("Longmynd: no monitor message for " + MonitorSilenceMs / 1000 + " s, reconnecting");
            System.Threading.Interlocked.Exchange(ref _lastMonitorMessage, Clock.ElapsedMilliseconds);
            Reconnect(ws);
        }

        // Reconnecting always uses a new socket object: Connect() again on a closed WebSocketSharp
        // object can fail ("Operation is not supported"), so the control socket used to stay down
        // after a Longmynd reboot. The old object's handlers are removed first so its close
        // doesn't start a second reconnect. (After DH1RK's fork, github.com/DH1RK/open_tuner.)
        private WebSocket NewSocket(bool monitor)
        {
            string url = "ws://" + _settings.LongmyndWSHost + ":" + _settings.LongmyndWSPort.ToString() + "/ ";
            WebSocket ws = new WebSocket(url, monitor ? "monitor" : "control");
            if (monitor)
            {
                ws.OnOpen += Monitorws_OnOpen;
                ws.OnMessage += Monitorws_OnMessage;
                ws.OnClose += Monitorws_OnClose;
            }
            else
            {
                ws.OnOpen += Controlws_OnOpen;
                ws.OnMessage += Controlws_OnMessage;
                ws.OnClose += Controlws_OnClose;
            }
            return ws;
        }

        private void Detach(WebSocket ws, bool monitor)
        {
            if (ws == null) return;
            if (monitor)
            {
                ws.OnOpen -= Monitorws_OnOpen;
                ws.OnMessage -= Monitorws_OnMessage;
                ws.OnClose -= Monitorws_OnClose;
            }
            else
            {
                ws.OnOpen -= Controlws_OnOpen;
                ws.OnMessage -= Controlws_OnMessage;
                ws.OnClose -= Controlws_OnClose;
            }
        }

        private void Monitorws_OnOpen(object sender, EventArgs e)
        {
            debug("Success: Monitor WS Open");
            System.Threading.Interlocked.Exchange(ref _lastMonitorMessage, Clock.ElapsedMilliseconds);
            _connected = true;
            _ts_address_checked = false;    // new connection: check the TS address again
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
            if (_closing) return;
            debug("Error: Control WS Closed - Check WS IP");
            Reconnect(sender as WebSocket ?? controlWS);
        }

        private void Monitorws_OnClose(object sender, CloseEventArgs e)
        {
            if (_closing) return;
            debug("Error: Monitor WS Closed - Check WS IP");
            Reconnect(sender as WebSocket ?? monitorWS);
        }

        // Reconnect in the background after a pause, with a new socket object, one attempt at a
        // time per socket. A failed attempt closes the new socket, whose close handler comes
        // back here: so it keeps trying every ReconnectDelaySeconds until Longmynd answers.
        private void Reconnect(WebSocket old)
        {
            if (_closing || old == null) return;
            bool monitor = old == monitorWS || (old != controlWS && old.Protocol == "monitor");
            if (monitor ? old != monitorWS : old != controlWS) return;          // an old, replaced socket
            ref int busy = ref (monitor ? ref _monitorReconnecting : ref _controlReconnecting);
            if (System.Threading.Interlocked.Exchange(ref busy, 1) == 1) return; // already reconnecting
            debug("Longmynd " + (monitor ? "monitor" : "control") + " WS: reconnecting in " + ReconnectDelayMs / 1000 + " s");
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(ReconnectDelayMs);
                    if (_closing) return;
                    Detach(old, monitor);
                    try { old.Close(); } catch { }
                    WebSocket fresh = NewSocket(monitor);
                    if (monitor) { monitorWS = fresh; System.Threading.Interlocked.Exchange(ref _lastMonitorMessage, Clock.ElapsedMilliseconds); }
                    else controlWS = fresh;
                    fresh.ConnectAsync();
                }
                catch (Exception ex)
                {
                    Log.Warning("Longmynd WS reconnect failed: " + ex.Message);
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref (monitor ? ref _monitorReconnecting : ref _controlReconnecting), 0);
                }
            });
        }

        // Close both sockets off the UI thread: Close() waits for a connect attempt still in
        // flight (up to ~20 s if the host is unreachable), which froze the window on exit.
        private void CloseWebsockets()
        {
            _closing = true;
            try { _monitorWatchdog?.Dispose(); } catch { }
            _monitorWatchdog = null;
            WebSocket monitor = monitorWS;
            WebSocket control = controlWS;
            Task.Run(() =>
            {
                try { monitor?.Close(); } catch (Exception ex) { Log.Warning("Longmynd monitor WS close failed: " + ex.Message); }
                try { control?.Close(); } catch (Exception ex) { Log.Warning("Longmynd control WS close failed: " + ex.Message); }
            });
        }

        private void Monitorws_OnMessage(object sender, MessageEventArgs e)
        {
            // A failing status message must not end the connection or flood the log:
            // log the first failure, then every 100th.
            System.Threading.Interlocked.Exchange(ref _lastMonitorMessage, Clock.ElapsedMilliseconds);
            try
            {
                HandleMonitorMessage(e.Data);
            }
            catch (Exception ex)
            {
                int failures = System.Threading.Interlocked.Increment(ref _monitor_message_failures);
                if (failures == 1 || failures % 100 == 0)
                    Log.Warning(ex, "Longmynd monitor message failed ({Count}): {Data}", failures, e.Data);
            }
        }

        private void HandleMonitorMessage(string data)
        {
            monitorMessage mm = JsonConvert.DeserializeObject<monitorMessage>(data);
            if (mm == null || mm.packet == null || mm.packet.rx == null) return;

            if (demodState != mm.packet.rx.demod_state)
            {
                if (mm.packet.rx.demod_state < 3)
                {
                    Log.Information("Stopping");
                    VideoChangeCB?.Invoke(1, false);
                    playing = false;
                }
                else
                {
                    Log.Information("Playing");
                    VideoChangeCB?.Invoke(1, true);
                    playing = true;
                }

                demodState = mm.packet.rx.demod_state;
            }


            RememberReportedHardware(mm.packet.rx.rfport, mm.packet.rx.lnb_voltage_enabled, mm.packet.rx.lnb_voltage_polarisation_h);
            current_frequency_0 = ReportedIfKHz(mm.packet.rx.frequency);   // frequency correction taken off
            current_sr_0 = (uint)mm.packet.rx.symbolrate;

            UpdatePropertiesWs(mm);

        }

        private void UpdatePropertiesWs(monitorMessage monitor_message)
        {
            double mer = Convert.ToDouble(monitor_message.packet.rx.mer) / 10;
            double db_margin = 0;
            string modcod_text = "";

            _tuner1_properties.UpdateValue("requested_freq", "(" + GetFrequency(0, true).ToString("N0") + ") (" + GetFrequency(0, false).ToString("N0") + ")");
            _tuner1_properties.UpdateValue("symbol_rate", (monitor_message.packet.rx.symbolrate / 1000).ToString());
            _tuner1_properties.UpdateValue("demodstate", demod_state_lookup[monitor_message.packet.rx.demod_state]);
            _tuner1_properties.UpdateValue("ber", monitor_message.packet.rx.ber.ToString());

            if (monitor_message.packet.rx.demod_state < 3)
                _tuner1_properties.UpdateColor("demodstate", Color.PaleVioletRed);
            else
                _tuner1_properties.UpdateColor("demodstate", Color.PaleGreen);


            try
            {
                switch (monitor_message.packet.rx.demod_state)
                {
                    case 3:
                        modcod_text = modcod_lookup_dvbs[monitor_message.packet.rx.modcod];
                        db_margin = (mer - modcod_lookup_dvbs_threshold[monitor_message.packet.rx.modcod]);
                        break;
                    case 4:
                        modcod_text = modcod_lookup_dvbs2[monitor_message.packet.rx.modcod];
                        db_margin = (mer - modcod_lookup_dvbs2_threshold[monitor_message.packet.rx.modcod]);
                        break;
                    default:
                        break;
                }
            }
            catch (Exception ex)
            {
                debug("Unknown ModCod : " + ex.Message);
                debug(monitor_message.packet.rx.modcod.ToString());
            }

            last_mer_0 = mer.ToString();
            last_dbm_0 = "D" + db_margin.ToString("N1").ToString();
            _tuner1_properties.UpdateBigLabel("D" + db_margin.ToString("N1"));
            //_tuner1_properties.UpdateValue("db_margin", "D" + db_margin.ToString("N1"));
            _tuner1_properties.UpdateValue("modcod", modcod_text);
            _tuner1_properties.UpdateValue("mer", mer.ToString() + " dB");

            _tuner1_properties.UpdateValue("rf_input", (monitor_message.packet.rx.rfport == 0 ? "A" : "B"));

            _tuner1_properties.UpdateValue("service_name_provider", monitor_message.packet.ts.service_provider_name);
            _tuner1_properties.UpdateValue("service_name", monitor_message.packet.ts.service_name);

            last_service_name_0 = monitor_message.packet.ts.service_name;
            last_service_provider_0 = monitor_message.packet.ts.service_provider_name;

            _tuner1_properties.UpdateValue("null_packets", monitor_message.packet.ts.null_ratio + "%");

            _source_properties.UpdateValue("source_ts_ip", monitor_message.packet.rx.ts_ip_addr + ":" + monitor_message.packet.rx.ts_ip_port.ToString());

            if (_LocalIp + ":" + _settings.TS_Port != monitor_message.packet.rx.ts_ip_addr + ":" + monitor_message.packet.rx.ts_ip_port.ToString())
            {
                _source_properties.UpdateColor("source_ts_ip", Color.PaleVioletRed);

                // Longmynd sends the TS to the address set last (by another client, or its
                // default), so no video arrives here. Tell it ours, once per connection, as the
                // "Update TS to ..." menu item does.
                if (!_ts_address_checked && _settings.SetTsOnConnect && !string.IsNullOrEmpty(_LocalIp))
                {
                    _ts_address_checked = true;
                    Log.Information("Longmynd sends the TS to " + monitor_message.packet.rx.ts_ip_addr + ":" +
                        monitor_message.packet.rx.ts_ip_port + ", setting it to " + _LocalIp + ":" + _settings.TS_Port);
                    try { WSSetTS(_LocalIp, _settings.TS_Port); }
                    catch (Exception ex) { Log.Warning("Longmynd: setting the TS address failed: " + ex.Message); }
                }
            }
            else
            {
                _source_properties.UpdateColor("source_ts_ip", Color.Bisque);
            }

            //_source_properties.UpdateValue("source_ip", _settings.LongmyndWSHost);

            PublishModernStatus(monitor_message.packet.rx.demod_state, mer, db_margin, modcod_text,
                monitor_message.packet.rx.symbolrate / 1000,
                monitor_message.packet.ts != null ? monitor_message.packet.ts.service_name : "",
                monitor_message.packet.ts != null ? monitor_message.packet.ts.service_provider_name : "",
                monitor_message.packet.ts != null ? monitor_message.packet.ts.null_ratio : 0,
                monitor_message.packet.rx.rfport == 0 ? "A" : "B",
                (uint)Math.Max(0, monitor_message.packet.rx.ber),
                monitor_message.packet.rx);

            // lost lock
            if (monitor_message.packet.rx.demod_state < 3)
            {
                _tuner1_properties.UpdateValue("service_name_provider", "");
                _tuner1_properties.UpdateValue("service_name", "");
                _tuner1_properties.UpdateValue("stream_format", "");

                _tuner1_properties.UpdateValue("video_codec", "");
                _tuner1_properties.UpdateValue("video_resolution", "");
                _tuner1_properties.UpdateValue("audio_codec", "");
                _tuner1_properties.UpdateValue("audio_rate", "");

                // stop recording if we lost lock
                if (_recorder.record)
                {
                    _recorder.record = false;    // stop recording
//                    ClearIndicator(ref indicatorStatus, PropertyIndicators.RecordingIndicator);
                    _tuner1_properties.UpdateRecordButtonColor("media_controls_1", Color.Transparent);
                    _tuner1_properties.UpdateValue("media_controls", indicatorStatus.ToString());
                }

                // stop streaming if we lost lock
                if (_streamer.stream)
                {
                    _streamer.stream = false;
//                    ClearIndicator(ref indicatorStatus, PropertyIndicators.StreamingIndicator);
                    _tuner1_properties.UpdateStreamButtonColor("media_controls_1", Color.Transparent);
                    _tuner1_properties.UpdateValue("media_controls", indicatorStatus.ToString());
                }

            }

        }

    }
}
