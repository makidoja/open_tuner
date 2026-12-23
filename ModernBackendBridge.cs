using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Windows.Forms;
using opentuner.MediaSources;
using opentuner.MediaSources.Minitiouner;
using opentuner.MediaSources.WinterHill;
using Serilog;

namespace opentuner
{
    // Transitional bridge: keeps the proven receiver/media engine in MainForm while
    // allowing ModernMainForm to be a completely separate visible UI. MainForm is
    // never shown when launched through ModernMainForm.
    public partial class MainForm
    {
        public event Action<int, OTSourceData, string> BackendSourceData;

        // Raised when a receiver's video is right-clicked (0-based receiver).
        // The Modern UI uses it to open that receiver in full screen.
        public event Action<int> BackendVideoRightClick;

        private bool backendSourceHooked;
        private bool backendStartupRetuneDone;

        public void BackendPrepare()
        {
            bool savedAutoConnect = _settings.auto_connect;
            try
            {
                _settings.auto_connect = false;
                Form1_Load(this, EventArgs.Empty);
            }
            finally
            {
                _settings.auto_connect = savedAutoConnect;
            }
        }

        public string[] BackendSourceNames()
        {
            return _availableSources.Select(s => s.GetName()).ToArray();
        }

        // The source chosen in the source list, connected or not.
        public OTSource BackendSelectedSource
        {
            get
            {
                int i = BackendSelectedSourceIndex;
                return i >= 0 && i < _availableSources.Count ? _availableSources[i] : null;
            }
        }

        public int BackendSelectedSourceIndex
        {
            get { return comboAvailableSources != null ? comboAvailableSources.SelectedIndex : 0; }
            set
            {
                if (comboAvailableSources != null && value >= 0 && value < comboAvailableSources.Items.Count)
                    comboAvailableSources.SelectedIndex = value;
            }
        }

        public bool BackendConnectSource(int sourceIndex)
        {
            Log.Information("[CONNECT-DIAG] Backend entry index={Index} count={Count} connected={Connected} hasVideoSource={HasSource}", sourceIndex, _availableSources.Count, source_connected, videoSource != null);
            if (sourceIndex < 0 || sourceIndex >= _availableSources.Count)
            { Log.Warning("[CONNECT-DIAG] Invalid source index {Index}", sourceIndex); return false; }

            if (source_connected && videoSource != null)
            { Log.Information("[CONNECT-DIAG] Existing source reused"); return true; }

            BackendSelectedSourceIndex = sourceIndex;
            backendStartupRetuneDone = false;
            ModernTunerDiagnostics.Clear();

            // The visible modern UI owns BATC spectrum/chat/quick-tune. Do not let the
            // hidden legacy MainForm create a second copy of those extras.
            bool savedSpectrum = checkBatcSpectrum.Checked;
            bool savedChat = checkBatcChat.Checked;
            bool savedQuickTune = checkQuicktune.Checked;
            bool savedMqtt = checkMqttClient.Checked;
            bool savedReporter = checkDATVReporter.Checked;

            try
            {
                checkBatcSpectrum.Checked = false;
                checkBatcChat.Checked = false;
                checkQuicktune.Checked = false;
                checkMqttClient.Checked = false;
                checkDATVReporter.Checked = false;

                Log.Information("[CONNECT-DIAG] Calling legacy ConnectSelectedSource; selected={Index}", BackendSelectedSourceIndex);
                source_connected = ConnectSelectedSource();
                Log.Information("[CONNECT-DIAG] Legacy ConnectSelectedSource returned={Result}, sourceType={Type}", source_connected, videoSource == null ? "null" : videoSource.GetType().Name);
            }
            catch (SocketException ex)
            {
                Log.Error(ex, "[CONNECT-DIAG] Socket exception connecting source");
                if (videoSource != null)
                {
                    try { source_connected = true; BackendDisconnectSource(false); }
                    catch (Exception cleanup) { Log.Warning(cleanup, "[CONNECT-DIAG] Cleaning up after the failed connect"); }
                }
                source_connected = false;

                string message;
                if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
                {
                    message =
                        "DATV-OT could not open the UDP listener because the required local port is already in use.\r\n\r\n" +
                        "For WinterHill / PicoTuner Ethernet mode, open SOURCE SETTINGS and change the UDP Base Port, " +
                        "or close the application currently using that port.\r\n\r\n" +
                        "Example: a UDP Base Port of 9900 uses local status port 9901.\r\n\r\n" +
                        "Windows error: " + ex.Message;
                }
                else
                {
                    message = "DATV-OT could not open the receiver network socket.\r\n\r\n" + ex.Message;
                }

                MessageBox.Show(message, "DATV-OT - receiver network error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[CONNECT-DIAG] Exception connecting source");
                // Undo what had started (the SDR, its players, stream windows): a half-connected source
                // kept playing with the window showing not connected (and no stream info).
                if (videoSource != null)
                {
                    try { source_connected = true; BackendDisconnectSource(false); }
                    catch (Exception cleanup) { Log.Warning(cleanup, "[CONNECT-DIAG] Cleaning up after the failed connect"); }
                }
                source_connected = false;
                MessageBox.Show(
                    "DATV-OT could not initialise the selected receiver source.\r\n\r\n" + ex.Message,
                    "DATV-OT - receiver error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                checkBatcSpectrum.Checked = savedSpectrum;
                checkBatcChat.Checked = savedChat;
                checkQuicktune.Checked = savedQuickTune;
                checkMqttClient.Checked = savedMqtt;
                checkDATVReporter.Checked = savedReporter;
            }

            if (source_connected && videoSource != null)
            {
                WinterHillSource winterHill = videoSource as WinterHillSource;
                if (winterHill != null && winterHill.ModernIsPicoTunerEthernet)
                {
                    bool discovered = false;
                    try { discovered = winterHill.ModernDiscoverPicoTuner(1800); }
                    catch (Exception ex) { Log.Warning(ex, "PicoTuner discovery failed"); }

                    Log.Warning(discovered
                        ? "Modern startup: PicoTuner discovery succeeded; reapplying receiver setup"
                        : "Modern startup: PicoTuner discovery unavailable; using configured host and live-status fallback");

                    if (discovered)
                    {
                        try { winterHill.ModernReapplyStartupTune(); }
                        catch (Exception ex) { Log.Warning(ex, "PicoTuner startup retune failed"); }
                    }
                }

                if (!backendSourceHooked)
                {
                    videoSource.OnSourceData += BackendForwardSourceData;
                    backendSourceHooked = true;
                }
            }

            return source_connected;
        }

        private void BackendForwardSourceData(int videoNr, OTSourceData data, string description)
        {
            if (DropForStreamWindow(videoNr)) return;
            try { AutoRecordUpdate(videoNr, data); } catch (Exception ex) { Log.Warning(ex, "Auto Record"); }
            // Never retune in response to an incoming status update. An already
            // streaming PicoTuner can report a lock while VLC is attaching;
            // restarting playback at that instant races native HWND ownership.
            backendStartupRetuneDone = true;

            EnrichModernSourceData(videoNr, data);

            var handler = BackendSourceData;
            if (handler != null)
                handler(videoNr, data, description);
        }

        private void EnrichModernSourceData(int videoNr, OTSourceData data)
        {
            if (data == null) return;

            if (string.IsNullOrWhiteSpace(data.delivery_system))
            {
                try { data.delivery_system = BackendGetDeliverySystem(videoNr); }
                catch { }
            }

            bool nativeTuner = videoSource is MinitiounerSource || videoSource is opentuner.MediaSources.DualUsb.DualUsbSource;
            if (nativeTuner)
            {
                ModernTunerDiagnosticSnapshot snapshot = ModernTunerDiagnostics.GetSnapshot(videoNr);
                if (snapshot != null)
                {
                    if (string.IsNullOrWhiteSpace(data.delivery_system))
                    {
                        if (snapshot.DemodStatus == 2) data.delivery_system = "DVB-S2";
                        else if (snapshot.DemodStatus == 3) data.delivery_system = "DVB-S";
                    }

                    if (string.IsNullOrWhiteSpace(data.modcode) && data.demod_locked)
                    {
                        string text;
                        if (snapshot.DemodStatus == 2 && lookups.modcod_lookup_dvbs2.TryGetValue(snapshot.Modcode, out text))
                            data.modcode = text;
                        else if (snapshot.DemodStatus == 3 && lookups.modcod_lookup_dvbs.TryGetValue(snapshot.Modcode, out text))
                            data.modcode = text;
                    }

                    if (data.constellation == null)
                        data.constellation = snapshot.Constellation;
                }
            }

            if (string.IsNullOrWhiteSpace(data.modcode) &&
                string.Equals(data.delivery_system, "DVB-S", StringComparison.OrdinalIgnoreCase))
                data.modcode = "QPSK";

            if (string.IsNullOrWhiteSpace(data.demode_state))
                data.demode_state = data.demod_locked ? "LOCKED" : "SEARCHING";
        }

        public void BackendShowSourceSettings(int sourceIndex)
        {
            if (sourceIndex < 0 || sourceIndex >= _availableSources.Count) return;
            // Network streams: the same stream browser as STREAMS, so PLAY connects and plays
            // (its own settings dialog only chose the stream: close, CONNECT, STREAMS, PLAY again).
            if (_availableSources[sourceIndex] is opentuner.MediaSources.Network.NetworkStreamSource)
            {
                BackendOpenStreams(Application.OpenForms.OfType<ModernConceptForm>().FirstOrDefault() ?? (IWin32Window)this);
                return;
            }
            _availableSources[sourceIndex].ShowSettings();
        }

        private opentuner.MediaSources.Network.StreamBrowserForm _streamBrowser;

        // ---- Auto Record: each locked station to its own file, named with its callsign
        private readonly DateTime[] _autoRecordLockSince = new DateTime[GlobalDefines.MaxReceivers];

        public bool BackendAutoRecord(int tuner)
        {
            return _settings?.auto_record != null && tuner >= 0 && tuner < _settings.auto_record.Length && _settings.auto_record[tuner];
        }

        public void BackendSetAutoRecord(int tuner, bool on)
        {
            if (_settings == null || tuner < 0 || tuner >= GlobalDefines.MaxReceivers) return;
            if (_settings.auto_record == null || _settings.auto_record.Length < GlobalDefines.MaxReceivers) _settings.Normalize();
            if (_settings.auto_record[tuner] == on) return;
            _settings.auto_record[tuner] = on;
            try { _settingsManager.SaveSettings(_settings); } catch { }
            Log.Information("Auto Record RX{Rx}: {State}", tuner + 1, on ? "on" : "off");
            // Turning it off ends an automatic recording now.
            if (!on && _ts_recorders != null && tuner < _ts_recorders.Count && _ts_recorders[tuner] != null &&
                _ts_recorders[tuner].AutoStarted && _ts_recorders[tuner].record)
                _ts_recorders[tuner].record = false;
        }

        private void AutoRecordUpdate(int rx, OTSourceData d)
        {
            if (d == null || rx < 0 || rx >= GlobalDefines.MaxReceivers || _ts_recorders == null || rx >= _ts_recorders.Count || _ts_recorders[rx] == null) return;
            if (opentuner.MediaSources.Network.StreamMix.IsStreamWindow(rx)) return;
            TSRecorder rec = _ts_recorders[rx];
            if (!d.demod_locked)
            {
                _autoRecordLockSince[rx] = DateTime.MinValue;
                if (rec.AutoStarted && rec.record)
                {
                    rec.record = false;
                    Log.Information("Auto Record RX{Rx}: station gone, recording stopped", rx + 1);
                }
                return;
            }
            if (!BackendAutoRecord(rx)) return;
            if (_autoRecordLockSince[rx] == DateTime.MinValue) _autoRecordLockSince[rx] = DateTime.Now;
            if (rec.record) return;                     // already recording (by hand or automatically)
            string name = (d.service_name ?? "").Trim();
            // Wait a few seconds for the callsign (the SDT comes after lock).
            if (name.Length == 0 && (DateTime.Now - _autoRecordLockSince[rx]).TotalSeconds < 5) return;
            rec.NameTag = name.Length > 0 ? name : (d.frequency > 0 ? (d.frequency / 1000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + "MHz" : "locked");
            rec.AutoStarted = true;
            rec.record = true;
            Log.Information("Auto Record RX{Rx}: {Name} locked, recording", rx + 1, rec.NameTag);
        }

        /// <summary>The window plays a network stream (Network streams source, or a stream window beside a tuner).</summary>
        public bool BackendIsStreamWindow(int tuner)
        {
            if (!source_connected || videoSource == null) return false;
            if (videoSource is opentuner.MediaSources.Network.NetworkStreamSource net) return net.Assigned(tuner) != null;
            return opentuner.MediaSources.Network.StreamMix.IsStreamWindow(tuner);
        }

        /// <summary>A stream window that is a receiver window (stopping it gives the picture back to the tuner).</summary>
        public bool BackendStreamWindowIsReceiver(int tuner)
        {
            return opentuner.MediaSources.Network.StreamMix.Active && tuner < opentuner.MediaSources.Network.StreamMix.TunerWindows;
        }

        /// <summary>Stop a window's stream; a receiver window goes back to the live tuner.</summary>
        public void BackendStopStreamIn(int tuner)
        {
            try
            {
                if (videoSource is opentuner.MediaSources.Network.NetworkStreamSource net) net.StopWindow(tuner);
                else if (opentuner.MediaSources.Network.StreamMix.Active) opentuner.MediaSources.Network.StreamMix.StopIn(tuner);
            }
            catch (Exception ex) { Log.Warning(ex, "Stopping the stream in window {Rx}", tuner + 1); }
        }

        /// <summary>STREAMS: the BATC / network stream browser, with or without a tuner connected.</summary>
        public void BackendOpenStreams(IWin32Window owner)
        {
            var net = _availableSources.OfType<opentuner.MediaSources.Network.NetworkStreamSource>().FirstOrDefault();
            if (net == null) return;
            var concept = owner as ModernConceptForm;
            int window = concept != null ? concept.StreamBrowserWindow() : -1;
            if (_streamBrowser != null && !_streamBrowser.IsDisposed) { _streamBrowser.SelectWindow(window); _streamBrowser.Activate(); return; }
            _streamBrowser = new opentuner.MediaSources.Network.StreamBrowserForm(net);
            _streamBrowser.SelectWindow(window);
            if (concept != null) _streamBrowser.ConnectStreams = concept.ConnectNetworkStreams;
            _streamBrowser.StartPosition = FormStartPosition.CenterScreen;
            _streamBrowser.FormClosed += delegate { _streamBrowser = null; };
            _streamBrowser.Show(owner);
        }

        public void BackendShowGeneralSettings()
        {
            settingsToolStripMenuItem_Click(this, EventArgs.Empty);
        }

        public void BackendManagePresets()
        {
            if (menuManageFrequencyPresets != null)
                menuManageFrequencyPresets.PerformClick();
        }

        public List<StoredFrequency> BackendPresets()
        {
            return stored_frequencies == null
                ? new List<StoredFrequency>()
                : new List<StoredFrequency>(stored_frequencies);
        }

        // The connected source, for optional features (e.g. TS redirect).
        public OTSource BackendActiveSource
        {
            get { return source_connected ? videoSource : null; }
        }

        public bool BackendConnected
        {
            get { return source_connected && videoSource != null; }
        }

        public int BackendTunerCount
        {
            get
            {
                if (videoSource == null)
                    return 2;
                if (source_connected && opentuner.MediaSources.Network.StreamMix.Active)
                    return opentuner.MediaSources.Network.StreamMix.ScreenWindows;
                try { return videoSource.GetVideoSourceCount(); }
                catch { return 2; }
            }
        }

        public string BackendDeviceName
        {
            get
            {
                if (videoSource == null)
                    return "";
                try { return videoSource.GetDeviceName(); }
                catch { return ""; }
            }
        }

        public void BackendTune(int tuner, uint frequencyKHz, uint symbolRate)
        {
            if (opentuner.MediaSources.Network.StreamMix.Active && tuner >= opentuner.MediaSources.Network.StreamMix.TunerWindows) return;   // extra stream window: no tuner
            if (videoSource == null)
                return;
            TsErrorMonitor.Reset(tuner);        // signal report: TS errors since this tune
            SigReportExtras.Clear(tuner);

            try
            {
                long offset = 0;
                try
                {
                    long withOffset = videoSource.GetFrequency(tuner, true);
                    long withoutOffset = videoSource.GetFrequency(tuner, false);
                    offset = withOffset - withoutOffset;
                    if (offset < 0) offset = 0;
                }
                catch { offset = 0; }

                uint sourceFrequency = frequencyKHz;
                bool offsetIncluded = true;

                if (videoSource.GetName() == "WinterHill Variant" && offset > 0 && frequencyKHz > (uint)offset)
                {
                    sourceFrequency = frequencyKHz - (uint)offset;
                    offsetIncluded = false;
                }

                Log.Information(
                    "Modern tune: tuner {Tuner}, displayed RF {Rf} kHz, source freq {SourceFreq} kHz, SR {Sr} kS, offsetIncluded {OffsetIncluded}",
                    tuner, frequencyKHz, sourceFrequency, symbolRate, offsetIncluded);

                videoSource.SetFrequency(tuner, sourceFrequency, symbolRate, offsetIncluded);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Modern tune failed for tuner {Tuner}", tuner);
            }
        }

        public void BackendSetVideoHosts(Control[] hosts)
        {
            external_video_panels = new Control[GlobalDefines.MaxReceivers];

            if (hosts == null)
                return;

            for (int i = 0; i < external_video_panels.Length && i < hosts.Length; i++)
            {
                external_video_panels[i] = hosts[i];

                if (hosts[i] != null && !hosts[i].IsDisposed)
                {
                    // Force creation of the final visible parent HWND before VLC/Flyleaf
                    // are initialised. Native video renderers must not bind to the hidden
                    // legacy MainForm and then be moved afterwards.
                    long hwnd = hosts[i].Handle.ToInt64();
                    Log.Information("Modern video host {Host} registered HWND {Hwnd}", i + 1, hwnd);
                }
            }
        }

        /// <summary>The info and volume bars of the receiver's current player (older ones are stale).</summary>
        public Control[] BackendCurrentOverlays(int tuner)
        {
            List<Control> list = new List<Control>();
            if (tuner >= 0 && tuner < info_display.Count && info_display[tuner] != null) list.Add(info_display[tuner]);
            if (tuner >= 0 && tuner < volume_display.Count && volume_display[tuner] != null) list.Add(volume_display[tuner]);
            return list.ToArray();
        }

        public Control[] BackendTakeVideoControls(int tuner)
        {
            if (tuner < 0 || tuner >= video_panels.Length || video_panels[tuner] == null)
                return new Control[0];

            return video_panels[tuner].Controls.Cast<Control>().ToArray();
        }

        // Close an active receiver without running the application's exit handler.
        // The next Connect creates fresh player/stream objects against the same
        // selected source. Only PicoTuner Ethernet uses the remote reset command.
        public bool BackendDisconnectSource(bool resetPico)
        {
            if (!source_connected || videoSource == null) return true;
            TsErrorMonitor.Detach();
            var pico = videoSource as WinterHillSource;
            bool resetSent = true;
            try
            {
                if (resetPico && pico != null && pico.ModernIsPicoTunerEthernet)
                    resetSent = pico.ModernSendPicoReset();

                videoSource.OnSourceData -= VideoSource_OnSourceData;
                if (backendSourceHooked)
                {
                    videoSource.OnSourceData -= BackendForwardSourceData;
                    backendSourceHooked = false;
                }

                for (int i = 0; i < videoSource.GetVideoSourceCount(); i++)
                {
                    try { stop_video(i); }
                    catch (Exception ex) { Log.Warning(ex, "Stopping receiver {Receiver}", i + 1); }
                }
                opentuner.MediaSources.Network.StreamMix.End();
                bool wasMinitiounerUsb = videoSource is MinitiounerSource;
                int disconnectedSourceIndex = BackendSelectedSourceIndex;
                videoSource.Close();

                if (_mediaPlayers != null)
                {
                    foreach (var player in _mediaPlayers)
                    {
                        try { player.Close(); }
                        catch (Exception ex) { Log.Warning(ex, "Closing receiver player"); }
                    }
                    _mediaPlayers.Clear();
                }
                if (_ts_streamers != null)
                    foreach (var streamer in _ts_streamers) { try { streamer.Close(); } catch { } }
                if (_ts_recorders != null)
                    foreach (var recorder in _ts_recorders) { try { recorder.Close(); } catch { } }

                // The source instance owns USB-interface and worker state.
                // Make the next CONNECT a completely new USB session rather
                // than reusing an object with aborted Thread instances.
                if (wasMinitiounerUsb && disconnectedSourceIndex >= 0 &&
                    disconnectedSourceIndex < _availableSources.Count)
                {
                    _availableSources[disconnectedSourceIndex] = new MinitiounerSource();
                    Log.Information("[MINITIOUNER-USB] Fresh USB source prepared for reconnect");
                }

                // Release obsolete renderer controls before a fresh connection.
                // All four windows: only RX A / B were cleared, so RX C / D gathered an old
                // renderer and info bar at every reconnect and the picture shrank or vanished.
                for (int i = 0; i < video_panels.Length; i++)
                {
                    Control panel = video_panels[i];
                    if (panel == null || panel.IsDisposed) continue;
                    foreach (Control child in panel.Controls.Cast<Control>().ToArray())
                    {
                        panel.Controls.Remove(child);
                        child.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PicoTuner local disconnect encountered an error");
                return false;
            }
            finally
            {
                source_connected = false;
                videoSource = null;
                backendStartupRetuneDone = false;
            }
            return resetSent;
        }

        public void BackendShutdown()
        {
            // Stop the receiver properly (the SDR gets "quit" and releases the radio) before closing.
            try { BackendDisconnectSource(false); }
            catch (Exception ex) { Log.Warning(ex, "Disconnecting on exit"); }
            try
            {
                Form1_FormClosing(this, new FormClosingEventArgs(CloseReason.ApplicationExitCall, false));
            }
            catch
            {
            }
        }
    }
}
