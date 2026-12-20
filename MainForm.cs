using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

using opentuner.MediaSources;
using opentuner.MediaSources.Minitiouner;
using opentuner.MediaSources.Longmynd;
using opentuner.MediaSources.WinterHill;

using opentuner.MediaPlayers;
using opentuner.MediaPlayers.MPV;
using opentuner.MediaPlayers.FFMPEG;
using opentuner.MediaPlayers.VLC;

using opentuner.Utilities;
using opentuner.Transmit;
using opentuner.ExtraFeatures.BATCSpectrum;
using opentuner.ExtraFeatures.BATCWebchat;
using opentuner.ExtraFeatures.MqttClient;
using opentuner.ExtraFeatures.QuickTuneControl;
using opentuner.ExtraFeatures.DATVReporter;

using Serilog;
using Serilog.Events;

namespace opentuner
{
    delegate void updateNimStatusGuiDelegate(MainForm gui, TunerStatus new_status);
    delegate void updateTSStatusGuiDelegate(int device, MainForm gui, TSStatus new_status);
    delegate void updateMediaStatusGuiDelegate(int tuner, MainForm gui, MediaStatus new_status);
    delegate void UpdateLBDelegate(ListBox LB, Object obj);
    delegate void UpdateLabelDelegate(Label LB, Object obj);
    delegate void updateRecordingStatusDelegate(MainForm gui, bool recording_status, string id);

    delegate void UpdateInfoDelegate(StreamInfoContainer info_object, OTSourceData info);

    public partial class MainForm : Form, IMessageFilter
    {
        // extras
        MqttManager mqtt_client;
        F5OEOPlutoControl pluto_client;
        BATCSpectrum batc_spectrum = null;
        BATCChat batc_chat;
        QuickTuneControl quickTune_control;
        DATVReporter datv_reporter = new DATVReporter();

        private static List<OTMediaPlayer> _mediaPlayers;
        private static List<OTSource> _availableSources = new List<OTSource>();
        private static List<TSRecorder> _ts_recorders = new List<TSRecorder>();
        private static List<TSUdpStreamer> _ts_streamers = new List<TSUdpStreamer>();

        private static OTSource videoSource;

        private MainSettings _settings;
        private SettingsManager<MainSettings> _settingsManager;

        private bool _settings_save = true;

        SettingsManager<List<StoredFrequency>> frequenciesManager;

        List<StoredFrequency> stored_frequencies = new List<StoredFrequency>();
        List<ExternalTool> external_tools = new List<ExternalTool>();

        List<VolumeInfoContainer> volume_display = new List<VolumeInfoContainer>();
        List<StreamInfoContainer> info_display = new List<StreamInfoContainer>();

        private bool source_connected = false;

        Control[] video_panels = new Control[GlobalDefines.MaxReceivers];
        Control[] external_video_panels = null;

        bool properties_hidden = false;
        bool ExtraTool_hidden = false;

        public void UpdateInfo(StreamInfoContainer info_object, OTSourceData info)
        {

            if (info_object == null)
                return;

            if (info == null)
                return;

            if (info_object.InvokeRequired)
            {
                UpdateInfoDelegate ulb = new UpdateInfoDelegate(UpdateInfo);
                info_object?.Invoke(ulb, new object[] { info_object, info });
            }
            else
            {
                info_object.UpdateInfo(info);
            }
        }

        void ParseCommandLineOptions(string[] args)
        {
            int i = 0;

            while (i < args.Length)
            {
                switch (args[i])
                {
                    case "--nosave":
                        _settings_save = false;
                        break;

                    case "--autoconnect":
                        _settings.auto_connect = true;
                        break;

                    case "--enablebatcspectrum":
                        _settings.enable_spectrum_checkbox = true;
                        break;

                    case "--disablebatcspectrum":
                        _settings.enable_spectrum_checkbox = false;
                        break;

                    case "--enablebatcchat":
                        _settings.enable_chatform_checkbox = true;
                        break;

                    case "--disablebatcchat":
                        _settings.enable_chatform_checkbox = false;
                        break;

                    case "--enablemqtt":
                        _settings.enable_mqtt_checkbox = true;
                        break;

                    case "--disablemqtt":
                        _settings.enable_mqtt_checkbox = false;
                        break;

                    case "--enablequicktune":
                        _settings.enable_quicktune_checkbox = true;
                        break;

                    case "--disablequicktune":
                        _settings.enable_quicktune_checkbox = false;
                        break;

                    case "--enabledatvreporter":
                        _settings.enable_datvreporter_checkbox = true;
                        break;

                    case "--disabledatvreporter":
                        _settings.enable_datvreporter_checkbox = false;
                        break;

                    case "--hideproperties":
                        _settings.hide_properties = true;
                        break;

                    case "--showproperties":
                        _settings.hide_properties = false;
                        break;

                    case "--showextratools":
                        _settings.hide_ExtraTool = false;
                        break;

                    case "--hideextratools":
                        _settings.hide_ExtraTool = true;
                        break;

                    case "--hidevideoinfo":
                        for (int j = 0; j < _settings.show_video_info.Length; j++)
                            _settings.show_video_info[j] = false;
                        break;

                    case "--showvideoinfo":
                        for (int j = 0; j < _settings.show_video_info.Length; j++)
                            _settings.show_video_info[j] = true;
                        break;

                    case "--windowwidth":
                        int new_window_width = 0;

                        if (int.TryParse(args[i + 1], out new_window_width))
                        {
                            _settings.gui_window_width = new_window_width;
                        }
                        else
                        {
                            Log.Error(args[i + 1] + " is not a valid window width. Integer Expected");
                        }
                        i += 1;
                        break;

                    case "--windowheight":
                        int new_window_height = 0;

                        if (int.TryParse(args[i + 1], out new_window_height))
                        {
                            _settings.gui_window_height = new_window_height;
                        }
                        else
                        {
                            Log.Error(args[i + 1] + " is not a valid window height. Integer Expected");
                        }
                        i += 1;
                        break;

                    case "--windowx":
                        int new_window_x = 0;

                        if (int.TryParse(args[i + 1], out new_window_x))
                        {
                            _settings.gui_window_x = new_window_x;
                        }
                        else
                        {
                            Log.Error(args[i + 1] + " is not a valid window x. Integer Expected");
                        }
                        i += 1;
                        break;

                    case "--windowy":
                        int new_window_y = 0;

                        if (int.TryParse(args[i + 1], out new_window_y))
                        {
                            _settings.gui_window_y = new_window_y;
                        }
                        else
                        {
                            Log.Error(args[i + 1] + " is not a valid window y. Integer Expected");
                        }
                        i += 1;
                        break;

                    case "--defaultsource":
                        int new_default_source = 0;

                        if (int.TryParse(args[i + 1], out new_default_source))
                        {
                            if (new_default_source < 3 && new_default_source >= 0)
                            {
                                _settings.default_source = new_default_source;
                            }
                            else
                            {
                                Log.Error(args[i + 1] + " is not a valid default source parameter. 0-2 Expected");
                            }
                        }
                        else
                        {
                            Log.Error(args[i + 1] + " is not a valid default source parameter. 0-2 Expected");
                        }
                        i += 1;
                        break;

                    case "--hideconsolewindow":
                        break;

                    case "--debuglevel":
                        i += 1;
                        break;

                    default:
                        Log.Warning("Unknown command line param: " + args[i]);
                        break;
                }
                // grab next param
                i += 1;
            }
        }

        public MainForm(string[] args)
        {
            var compileTime = new DateTime(Builtin.CompileTime, DateTimeKind.Utc);
            DateTimeFormatInfo usDateFormat = new CultureInfo("en-US", false).DateTimeFormat;
            string compileTime_usFormat = compileTime.ToString("u", usDateFormat);

            Text = ModernBranding.ProductTitle + " - Build: " + compileTime_usFormat;

            // Always log the version information
            // swith logging level to Information
            LogEventLevel lastMinimumLevel = Program.levelSwitch.MinimumLevel;
            Program.levelSwitch.MinimumLevel = LogEventLevel.Information;

            Log.Information(Text);

            // swith logging level back
            Program.levelSwitch.MinimumLevel = lastMinimumLevel;

            ThreadPool.GetMinThreads(out int workers, out int ports);
            ThreadPool.SetMinThreads(workers + 6, ports + 6);

            InitializeComponent();

            Application.AddMessageFilter(this);

            _settings = new MainSettings();

            //SettingsFormBuilder test = new SettingsFormBuilder(_settings);

            _settingsManager = new SettingsManager<MainSettings>("open_tuner_settings");
            _settings = (_settingsManager.LoadSettings(_settings));
            _settings.Normalize();
            TSRecorder.KeepThroughLostLock = _settings.record_through_lost_lock;

            // reset autoconnect. Will be updated in the next step
            _settings.auto_connect = false;

            // parse command line options
            ParseCommandLineOptions(args);

            //setup
            splitContainer2.Panel2Collapsed = true;
            splitContainer2.Panel2.Enabled = false;
            splitContainer2.Panel2.Hide();

            checkBatcSpectrum.Checked = _settings.enable_spectrum_checkbox;
            checkBatcChat.Checked = _settings.enable_chatform_checkbox;
            checkMqttClient.Checked = _settings.enable_mqtt_checkbox;
            checkQuicktune.Checked = _settings.enable_quicktune_checkbox;
            checkDATVReporter.Checked = _settings.enable_datvreporter_checkbox;

            // load available sources
            _availableSources.Add(new MinitiounerSource());
            _availableSources.Add(new LongmyndSource());
            _availableSources.Add(new WinterHillSource());
            _availableSources.Add(new opentuner.MediaSources.DualUsb.DualUsbSource());   // MiniTiouner + PicoTuner, 4 RX
            _availableSources.Add(new opentuner.MediaSources.Network.NetworkStreamSource());   // BATC and other network streams

            comboAvailableSources.Items.Clear();

            for (int c = 0; c < _availableSources.Count; c++)
            {
                comboAvailableSources.Items.Add(_availableSources[c].GetName());
            }

            comboAvailableSources.SelectedIndex = _settings.default_source;
            sourceInfo.Text = _availableSources[_settings.default_source].GetDescription();

            // load stored presets
            frequenciesManager = new SettingsManager<List<StoredFrequency>>("frequency_presets");
            stored_frequencies = frequenciesManager.LoadSettings(stored_frequencies);
        }

        /// <summary>
        /// Connect to Media Source and configure Media Players + extra's based on Media Source initialization.
        /// </summary>
        /// <param name="MediaSource"></param>
        private bool SourceConnect(OTSource MediaSource)
        {
            try
            {
                return SourceConnectCore(MediaSource);
            }
            catch (Exception)
            {
                // Release the hardware (e.g. the MiniTiouner's FTDI ports) so the
                // next CONNECT can open it again instead of finding it in use.
                try
                {
                    Log.Warning("Connect failed part-way; closing " + MediaSource.GetName() + " so it can be retried");
                    MediaSource.Close();
                }
                catch (Exception closeEx)
                {
                    Log.Warning(closeEx, "Closing source after failed connect");
                }
                throw;
            }
        }

        /// <summary>
        /// A message shown once the connect has finished. This MainForm is hidden in the modern UI
        /// and may have no window handle, so it must not BeginInvoke itself (1.7.2 failed the
        /// connect with "Invoke or BeginInvoke cannot be called ... until the window handle has
        /// been created"): post it through a visible window, or show it straight away.
        /// </summary>
        private static void ShowNoteLater(string text, string caption, MessageBoxIcon icon = MessageBoxIcon.Information)
        {
            Form host = null;
            foreach (Form f in Application.OpenForms)
                if (f != null && !f.IsDisposed && f.IsHandleCreated && f.Visible) { host = f; break; }
            MethodInvoker show = delegate
            {
                MessageBox.Show(text, caption, MessageBoxButtons.OK, icon);
            };
            try
            {
                if (host != null) host.BeginInvoke(show);
                else show();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not show note: " + text);
            }
        }

        private bool SourceConnectCore(OTSource MediaSource)
        {
            Log.Information("Connecting to " + MediaSource.GetName());

            videoSource = MediaSource;

            // PicoTuner Ethernet: make the address / base port settings match what the units
            // broadcast before the ports are opened (a wrong base port gave no pictures).
            string picoNote = null;
            var picoSource = videoSource as opentuner.MediaSources.WinterHill.WinterHillSource;
            if (picoSource != null)
            {
                try { picoNote = picoSource.ModernCheckPicoBroadcasts(1600); }
                catch (Exception ex) { Log.Warning(ex, "PicoTuner broadcast check failed"); }
            }

            int video_players_required = videoSource.Initialize(ChangeVideo, PropertiesPage);

            if (picoNote != null && video_players_required >= 0)
                ShowNoteLater(picoNote, "DATV-OT - PicoTuner");

            if (video_players_required < 0)
            {
                Log.Error("Error Connecting MediaSource: " + videoSource.GetName());
                MessageBox.Show("Error Connecting MediaSource: " + videoSource.GetName());
                return false;
            }

            this.Text = this.Text += " - " + videoSource.GetDeviceName();

            // preferred player to use for each video view
            // 0 = vlc, 1 = ffmpeg, 2 = mpv
            Log.Information("Configuring Media Players");
            // Streams beside the receivers (StreamMix): extra windows for streams, and receiver
            // windows behind a gate so a stream can take one over. Not for Network streams itself.
            int tunerWindows = videoSource.GetVideoSourceCount();
            var streamNet = videoSource is opentuner.MediaSources.Network.NetworkStreamSource ? null
                : _availableSources.OfType<opentuner.MediaSources.Network.NetworkStreamSource>().FirstOrDefault();
            int screenWindows = opentuner.MediaSources.Network.StreamMix.Begin(streamNet, tunerWindows);
            var rawPlayers = ConfigureMediaPlayers(screenWindows, _settings.mediaplayer_preferences, _settings.mediaplayer_windowed );
            _mediaPlayers = opentuner.MediaSources.Network.StreamMix.Wrap(rawPlayers);
            videoSource.ConfigureVideoPlayers(opentuner.MediaSources.Network.StreamMix.TunerPlayers(_mediaPlayers));
            opentuner.MediaSources.Network.StreamMix.StreamWindowData -= StreamMixData;
            opentuner.MediaSources.Network.StreamMix.StreamWindowData += StreamMixData;
            opentuner.MediaSources.Network.StreamMix.Attach();
            videoSource.ConfigureMediaPath(_settings.media_path);

            // set recorders
            _ts_recorders = ConfigureTSRecorders(videoSource, _settings.media_video_path);
            videoSource.ConfigureTSRecorders(_ts_recorders);

            // set udp streamers
            _ts_streamers = ConfigureTSStreamers(videoSource, _settings.streamer_udp_hosts, _settings.streamer_udp_ports);
            videoSource.ConfigureTSStreamers(_ts_streamers);

            // update gui
            SourcePage.Hide();
            tabControl1.TabPages.Remove(SourcePage);
            tabControl1.TabPages.Add(PropertiesPage);
            tabControl1.Width = 100;
            tabControl1.Update();
            videoSource.OnSourceData += VideoSource_OnSourceData;

            // MiniTiouner USB and PicoTuner USB share this source. Its NIM
            // status worker must not run before TS recorders/streamers exist.
            var minitiouner = videoSource as opentuner.MediaSources.Minitiouner.MinitiounerSource;
            if (minitiouner != null)
                minitiouner.StartReceiverThreadsAfterConfiguration();
            var dualUsb = videoSource as opentuner.MediaSources.DualUsb.DualUsbSource;
            if (dualUsb != null)
                dualUsb.StartReceiverThreadsAfterConfiguration();
            TsErrorMonitor.Attach(videoSource);     // TS error count for the signal report

            return true;
        }

        // A stream window's info comes from the stream source; the tuner's for it is dropped.
        [ThreadStatic] private static bool _streamMixEvent;

        private void StreamMixData(int video_nr, OTSourceData properties, string description)
        {
            _streamMixEvent = true;
            try
            {
                try { VideoSource_OnSourceData(video_nr, properties, description); } catch (Exception ex) { Log.Warning(ex, "Stream window info"); }
                try { if (backendSourceHooked) BackendForwardSourceData(video_nr, properties, description); } catch (Exception ex) { Log.Warning(ex, "Stream window info (modern)"); }
                try { if (modernHookedSource != null) ModernSourceData(video_nr, properties, description); } catch (Exception ex) { Log.Warning(ex, "Stream window info (status)"); }
            }
            finally { _streamMixEvent = false; }
        }

        private static bool DropForStreamWindow(int video_nr)
        {
            return !_streamMixEvent && opentuner.MediaSources.Network.StreamMix.IsStreamWindow(video_nr);
        }

        private void VideoSource_OnSourceData(int video_nr, OTSourceData properties, string description)
        {
            if (DropForStreamWindow(video_nr)) return;
            SigReportExtras.Update(video_nr, properties);
            if (video_nr < info_display.Count && video_nr >= 0)
            {
                if (info_display[video_nr] != null)
                {
                    UpdateInfo(info_display[video_nr], properties);
                }
                else
                {
                    Log.Error("info_display is a NULL ponter");
                }
            }
            else
            {
                Log.Error("info_display count does not fit video_nr");
            }

            if (datv_reporter != null)
            {
                if (properties.demod_locked)
                {
                    bool result = datv_reporter.SendISawMessage(new ISawMessage(
                        properties.service_name,
                        properties.db_margin,
                        properties.mer,
                        properties.frequency,
                        properties.symbol_rate,
                        videoSource.GetDeviceName()
                        ));

                    /*
                    if (!result)
                    {
                        if (!datv_reporter.Connected)
                        {
                            datv_reporter.Connect();
                        }
                    }
                    */
                }
            }

            if (batc_spectrum != null)
            {
                float freq = properties.frequency;
                float sr = properties.symbol_rate;
                string callsign = properties.service_name;

                //Log.Information(callsign.ToString() + "," + freq.ToString() + "," + sr.ToString());

                batc_spectrum.updateSignalCallsign(callsign, freq/1000, sr/1000);
            }

            if (mqtt_client != null)
            {
                // send mqtt data
                mqtt_client.SendProperties(properties, videoSource.GetName() + "/" + description);
            }
        }

        public static void UpdateLB(ListBox LB, Object obj)
        {
            if (LB == null)
                return;

            if (LB.InvokeRequired)
            {
                UpdateLBDelegate ulb = new UpdateLBDelegate(UpdateLB);
                if (LB != null)
                {
                    LB?.Invoke(ulb, new object[] { LB, obj });
                }
            }
            else
            {
                if (LB.Items.Count > 1000)
                {
                    LB.Items.Remove(0);
                }

                int i = LB.Items.Add(DateTime.Now.ToShortTimeString() + " : " + obj);
                LB.TopIndex = i;
            }
        }

        public void start_video(int video_number)
        {
            if (_mediaPlayers == null)
            {
                Log.Debug("Media player is still null");
                return;
            }

            if (video_number < _mediaPlayers.Count)
            {
                if (video_number == 0)
                {
                    Log.Information("Ping");
                }

                videoSource.StartStreaming(video_number);
                _mediaPlayers[video_number].Play();
                // Start with volume "muted".
                // The real audio volume is set later.
                // Reason for muting here:
                //   If audio is muted for the tuner and stream
                //   we start with Volume 100 or so here and get an annoying audio glitch.
                //   (detected with MPV player)
                _mediaPlayers[video_number].SetVolume(0);
            }
        }

        public void stop_video(int video_number)
        {
            if (_mediaPlayers == null)
            {
                return;
            }

            if (video_number < _mediaPlayers.Count)
            {
                videoSource.StopStreaming(video_number);
                _mediaPlayers[video_number].Stop();
            }
        }

        private void ChangeVideo(int video_number, bool start)
        {
            Log.Information("Change Video " + video_number.ToString());

            if (start)
                start_video(video_number-1);
            else 
                stop_video(video_number-1);
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            Log.Information("Exiting...");

            Application.RemoveMessageFilter(this);

            Log.Information("* Saving Settings");

            // save current windows properties
            _settings.gui_window_state = (int)this.WindowState;
            if (this.WindowState == FormWindowState.Minimized)
            {
                _settings.gui_window_state = (int)FormWindowState.Normal;
            }
            this.WindowState = FormWindowState.Normal;
            _settings.gui_window_width = this.Width;
            _settings.gui_window_height = this.Height;
            _settings.gui_window_x = this.Left;
            _settings.gui_window_y = this.Top;
            _settings.gui_main_splitter_position = splitContainer1.SplitterDistance;

            if (_settings_save)
                _settingsManager.SaveSettings(_settings);

            try
            {
                if (mqtt_client != null)
                {
                    mqtt_client.Disconnect();
                }

                if (batc_spectrum != null)
                    batc_spectrum.Close();

                if (batc_chat != null)
                    batc_chat.Close();

                if (quickTune_control != null)
                    quickTune_control.Close();

                if (datv_reporter != null)
                    datv_reporter.Close();

                Log.Information("* Stopping Playing Video");

                if (videoSource != null)
                {
                    for (int i = 0; i < videoSource.GetVideoSourceCount(); i++)
                    {
                        ChangeVideo(i+1, false);
                    }
                }

                Log.Information("* Closing Extra TS Threads");

                // close ts streamers
                for (int c = 0; c < _ts_streamers.Count; c++)
                {
                    _ts_streamers[c].Close();
                }

                // close ts recorders
                for (int c = 0; c < _ts_recorders.Count; c++)
                {
                    _ts_recorders[c].Close();
                }

                // close available media sources
                for (int c = 0; c < _availableSources.Count; c++)
                {
                    _availableSources[c].Close();
                }
            }
            catch (Exception ex)
            {
                // we are closing, we don't really care about exceptions at this point
                Log.Error(ex, "Closing Exception");
            }

            // swith logging level to Information
            LogEventLevel lastMinimumLevel = Program.levelSwitch.MinimumLevel;
            Program.levelSwitch.MinimumLevel = LogEventLevel.Information;

            Log.Information("Bye!");

            // swith logging level back
            Program.levelSwitch.MinimumLevel = lastMinimumLevel;
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            if (_settings.media_path.Length == 0 || _settings.media_path == AppDomain.CurrentDomain.BaseDirectory)
            {
                _settings.media_path = AppDomain.CurrentDomain.BaseDirectory + "Screenshots\\";
            }

            if (!Directory.Exists(_settings.media_path))
            {
                try
                {
                    DirectoryInfo di;
                    di = Directory.CreateDirectory(_settings.media_path);
                    Log.Information("directory " + _settings.media_path + " created");
                }
                catch
                {
                    Log.Error("Can not create directory: " + _settings.media_path);
                }
            }

            if (_settings.media_video_path.Length == 0 || _settings.media_video_path == AppDomain.CurrentDomain.BaseDirectory)
            {
                _settings.media_video_path = AppDomain.CurrentDomain.BaseDirectory + "Videos\\";
            }

            if (!Directory.Exists(_settings.media_video_path))
            {
                try
                {
                    DirectoryInfo di;
                    di = Directory.CreateDirectory(_settings.media_video_path);
                    Log.Information("directory " + _settings.media_video_path + " created");
                }
                catch
                {
                    Log.Error("Can not create directory: " + _settings.media_video_path);
                }
            }

            if (_settings.gui_window_width != -1)
            {
                Log.Information("Restoring Window Position:");
                Log.Information(" Size: (h = " + _settings.gui_window_height.ToString() + ", w = " + _settings.gui_window_width.ToString() + ")");
                Log.Information(" Position: (x = " + _settings.gui_window_x.ToString() + ", y = " + _settings.gui_window_y.ToString() + ")");

                this.Height = _settings.gui_window_height;
                this.Width = _settings.gui_window_width;

                this.Left = _settings.gui_window_x;
                this.Top = _settings.gui_window_y;

                this.WindowState = (FormWindowState)_settings.gui_window_state;
            }

            // auto connect if specified
            if (_settings.auto_connect)
            {
                source_connected = ConnectSelectedSource();
            }
            // hide/show video overlay
        }

        private void Batc_spectrum_OnSignalSelected(int Receiver, uint Freq, uint SymbolRate)
        {
            videoSource.SetFrequency(Receiver, Freq, SymbolRate, true);
        }


        private void quitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        private void settingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            settingsForm settings_form = new settingsForm(ref _settings);

            if (settings_form.ShowDialog() == DialogResult.OK)
            {
                _settingsManager.SaveSettings(_settings);
            }
        }

        private void qO100WidebandChatToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (batc_chat != null)
                batc_chat.Show();
        }

        private void configureCallsignToolStripMenuItem_Click(object sender, EventArgs e)
        {
            pluto_client.ConfigureCallsignAndReboot("ZR6TG");
        }

        private void LoadSeperateWindow(Control VideoControl, string Title, int Nr, Control[] extraControls)
        {
            var external_video_form = new VideoViewForm(VideoControl, Title, Nr, videoSource, extraControls);
            external_video_form.Show();
        }

        // If the chosen player (FFmpeg or MPV) cannot be created, e.g. a library
        // is missing, fall back to VLC for that receiver instead of failing the
        // whole source connection. The saved preference is left unchanged.
        private OTMediaPlayer ConfigureVideoPlayerWithFallback(int nr, int preference, bool seperate_window)
        {
            Control panel = video_panels != null && nr < video_panels.Length ? video_panels[nr] : null;
            int controlsBefore = panel != null ? panel.Controls.Count : 0;
            try
            {
                return ConfigureVideoPlayer(nr, preference, seperate_window);
            }
            catch (Exception ex)
            {
                if (preference == 0) throw;
                string name = preference == 1 ? "FFmpeg" : preference == 2 ? "MPV" : "player " + preference;
                Log.Error(ex, "RX" + (nr + 1) + ": " + name + " player could not be started; falling back to VLC");
                // Remove the half-built player's controls before building the VLC one.
                if (panel != null)
                {
                    while (panel.Controls.Count > controlsBefore)
                    {
                        Control added = panel.Controls[panel.Controls.Count - 1];
                        panel.Controls.Remove(added);
                        try { added.Dispose(); } catch (Exception) { }
                    }
                }
                if (!playerFallbackWarned)
                {
                    playerFallbackWarned = true;
                    ShowNoteLater("The " + name + " player could not be started (" + ex.Message + ").\n\n" +
                        "VLC is being used instead. Please reinstall DATV-OT or choose another player in MEDIA SETTINGS.",
                        "DATV-OT - media player", MessageBoxIcon.Warning);
                }
                return ConfigureVideoPlayer(nr, 0, seperate_window);
            }
        }

        private bool playerFallbackWarned;

        private OTMediaPlayer ConfigureVideoPlayer(int nr, int preference, bool seperate_window)
        {
            OTMediaPlayer player = null;

            VolumeInfoContainer video_volume_display = null;
            StreamInfoContainer video_info_display = null;

            video_volume_display = new VolumeInfoContainer();
            video_volume_display.Tag = nr;

            video_info_display = new StreamInfoContainer(_settings.show_video_info[nr]);
            video_info_display.Tag = nr;


            switch (preference)
            {
                case 0: // vlc
                    Log.Information(nr.ToString() + " - " + "VLC");
                    var vlc_video_player = new LibVLCSharp.WinForms.VideoView();
                    vlc_video_player.Dock = DockStyle.Fill;
                    vlc_video_player.MouseClick += video_player_MouseClick;
                    vlc_video_player.MouseDoubleClick += video_player_MouseDoubleClick;
                    vlc_video_player.MouseWheel += video_player_MouseWheel;
                    vlc_video_player.Tag = nr;


                    if (seperate_window)
                    {
                        LoadSeperateWindow(vlc_video_player, "VLC - " + (nr + 1).ToString(), nr, new Control[] {video_volume_display, video_info_display});
                    }
                    else
                    {
                        video_panels[nr].Controls.Add(video_volume_display);
                        video_panels[nr].Controls.Add(video_info_display);
                        video_panels[nr].Controls.Add(vlc_video_player);
                    }

                    player = new VLCMediaPlayer(vlc_video_player);
                    player.Initialize(opentuner.MediaSources.Network.StreamMix.QueueFor(videoSource, nr), nr);
                    break;
                    
                case 1: // ffmpeg
                    Log.Information(nr.ToString() + " - " + "FFMPEG");
                    var ffmpeg_video_player = new FlyleafLib.Controls.WinForms.FlyleafHost();
                    ffmpeg_video_player.Dock = DockStyle.Fill;
                    ffmpeg_video_player.MouseClick += video_player_MouseClick;
                    ffmpeg_video_player.MouseDoubleClick += video_player_MouseDoubleClick;
                    ffmpeg_video_player.MouseWheel += video_player_MouseWheel;
                    ffmpeg_video_player.Tag = nr;


                    if (seperate_window)
                    {
                        LoadSeperateWindow(ffmpeg_video_player, "FFMPEG - " + (nr + 1).ToString(), nr, new Control[] { video_volume_display, video_info_display });
                    }
                    else
                    {
                        video_panels[nr].Controls.Add(video_volume_display);
                        video_panels[nr].Controls.Add(video_info_display);
                        video_panels[nr].Controls.Add(ffmpeg_video_player);
                    }

                    player = new FFMPEGMediaPlayer(ffmpeg_video_player);
                    player.Initialize(opentuner.MediaSources.Network.StreamMix.QueueFor(videoSource, nr), nr);
                    break;

                case 2: // mpv
                    Log.Information(nr.ToString() + " - " + "MPV");
                    var mpv_video_player = new PictureBox();
                    mpv_video_player.Dock = DockStyle.Fill;
                    mpv_video_player.MouseClick += video_player_MouseClick;
                    mpv_video_player.MouseDoubleClick += video_player_MouseDoubleClick;
                    mpv_video_player.MouseWheel += video_player_MouseWheel;
                    mpv_video_player.Tag = nr;



                    if (seperate_window)
                    {
                        LoadSeperateWindow(mpv_video_player, "MPV - " + (nr + 1).ToString(), nr, new Control[] { video_volume_display, video_info_display});
                    }
                    else
                    {
                        video_panels[nr].Controls.Add(video_volume_display);
                        video_panels[nr].Controls.Add(video_info_display);
                        video_panels[nr].Controls.Add(mpv_video_player);
                    }

                    player = new MPVMediaPlayer(mpv_video_player.Handle.ToInt64());
                    player.Initialize(opentuner.MediaSources.Network.StreamMix.QueueFor(videoSource, nr), nr);
                    break;
            }


            // One overlay per receiver slot. Replace, don't append: after a
            // disconnect / reconnect the new players get new overlays, and
            // status updates (indexed by receiver) must reach those, not the
            // discarded ones from the first connection (the info bar stayed empty).
            if (video_volume_display != null)
                SetSlot(volume_display, nr, video_volume_display);

            if (video_info_display != null)
                SetSlot(info_display, nr, video_info_display);

            return player;
        }

        private static void SetSlot<T>(List<T> list, int index, T item) where T : class
        {
            while (list.Count <= index) list.Add(null);
            list[index] = item;
        }

        /// <summary>The modern window handles the mouse wheel's volume steps (tuner, +-step), so the
        /// receiver's volume slider, mute button and remembered volume follow the wheel.</summary>
        public event Action<int, int> ModernWheelVolume;

        /// <summary>Double-click on a receiver's video (the modern window: full window and back).</summary>
        public event Action<int> ModernVideoDoubleClick;

        private void video_player_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int video_nr = (int)((Control)sender).Tag;
            ModernVideoDoubleClick?.Invoke(video_nr);
        }

        /// <summary>Show a volume on the receiver's video overlay.</summary>
        public void BackendShowVolumeOverlay(int tuner, int volume)
        {
            if (tuner >= 0 && volume_display.Count > tuner && volume_display[tuner] != null)
                volume_display[tuner].UpdateVolume(volume);
        }

        private void video_player_MouseWheel(object sender, MouseEventArgs e)
        {
            int wheel_volume_rate = 10;  // todo, maybe turn this into a setting

            int video_nr = (int)((Control)sender).Tag;

            if (ModernWheelVolume != null && e.Delta != 0)
            {
                ModernWheelVolume(video_nr, e.Delta > 0 ? wheel_volume_rate : -wheel_volume_rate);
                return;
            }

            if (e.Delta < 0)
            {
                opentuner.MediaSources.Network.StreamMix.SourceFor(videoSource, video_nr).UpdateVolume(video_nr, -1 * wheel_volume_rate);
            }
            if (e.Delta > 0)
            {
                opentuner.MediaSources.Network.StreamMix.SourceFor(videoSource, video_nr).UpdateVolume(video_nr, wheel_volume_rate);
            }

            if (volume_display.Count > video_nr)
            {
                volume_display[video_nr].UpdateVolume(opentuner.MediaSources.Network.StreamMix.SourceFor(videoSource, video_nr).GetVolume(video_nr));
            }
        }

        private void video_player_MouseClick(object sender, MouseEventArgs e)
        {
            int video_nr = (int)((Control)sender).Tag;

            // Right-click opens full screen (Modern UI); only left-click toggles
            // the information bar.
            if (e.Button == MouseButtons.Right)
            {
                Action<int> rightClick = BackendVideoRightClick;
                if (rightClick != null) rightClick(video_nr);
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            if (info_display.Count > video_nr)
            {
                if (info_display[video_nr] != null)
                    _settings.show_video_info[video_nr] = info_display[video_nr].Visible = !info_display[video_nr].Visible;
            }
        }

        // configure TS recorders
        private List<TSRecorder> ConfigureTSRecorders(OTSource video_source, string video_path)
        {
            List<TSRecorder> tSRecorders = new List<TSRecorder>();

            for (int c = 0; c < video_source.GetVideoSourceCount(); c++)
            {
                var ts_recorder = new TSRecorder(video_path, c, video_source);
                tSRecorders.Add(ts_recorder);
            }

            return tSRecorders;
        }

        // configure TS streamers
        private List<TSUdpStreamer> ConfigureTSStreamers(OTSource video_source, string[] udpHosts, int[] udpPorts )
        {
            List<TSUdpStreamer> tsStreamers = new List<TSUdpStreamer>();

            for (int c= 0; c < videoSource.GetVideoSourceCount(); c++)
            {
                var ts_streamer = new TSUdpStreamer(udpHosts[c], udpPorts[c], c, video_source);
                tsStreamers.Add(ts_streamer);   
            }

            return tsStreamers;
        }

        // configure media players
        private List<OTMediaPlayer> ConfigureMediaPlayers(int amount, int[] playerPreference, bool[] windowed)
        {
            List<OTMediaPlayer> mediaPlayers = new List<OTMediaPlayer>();

            // Start with the original destinations so the classic UI still works.
            // The modern UI may register its visible video hosts before connecting;
            // those destinations then replace the hidden legacy panels.
            if (amount == 4)
            {
                video_panels[0] = splitContainer4.Panel1;
                video_panels[2] = splitContainer5.Panel1;
                video_panels[1] = splitContainer4.Panel2;
                video_panels[3] = splitContainer5.Panel2;
            }
            else
            {
                video_panels[0] = splitContainer4.Panel1;
                video_panels[1] = splitContainer5.Panel1;
                video_panels[2] = splitContainer4.Panel2;
                video_panels[3] = splitContainer5.Panel2;
            }

            bool usingExternalVideoHost = false;
            if (external_video_panels != null)
            {
                for (int c = 0; c < amount && c < external_video_panels.Length; c++)
                {
                    if (external_video_panels[c] != null && !external_video_panels[c].IsDisposed)
                    {
                        video_panels[c] = external_video_panels[c];
                        usingExternalVideoHost = true;

                        // Access Handle now so the final visible HWND exists before a
                        // native VLC/Flyleaf renderer is constructed.
                        long hwnd = external_video_panels[c].Handle.ToInt64();
                        Log.Information("Media player {Player} using modern video host HWND {Hwnd}", c + 1, hwnd);
                    }
                }
            }

            for (int c = 0; c < amount; c++)
            {
                // The modern window supplies the actual video HWND. Never create an
                // extra top-level VideoViewForm for a receiver that already has an
                // embedded destination, regardless of a saved legacy preference.
                bool separateWindow = windowed[c] && (external_video_panels == null ||
                    c >= external_video_panels.Length ||
                    external_video_panels[c] == null ||
                    external_video_panels[c].IsDisposed);
                var media_player = ConfigureVideoPlayerWithFallback(c, playerPreference[c], separateWindow);
                mediaPlayers.Add(media_player);
            }

            if (!usingExternalVideoHost)
                ConfigureVideoLayout(amount);

            return mediaPlayers;
        }


        // configure video layout - only for 1, 2 or 4 video players 
        // todo: reset for changing sources
        private void ConfigureVideoLayout(int amount)
        {
            splitContainer3.Visible = true;
            splitContainer4.Visible = true;
            splitContainer5.Visible = true;

            switch (amount)
            {
                case 1:
                    splitContainer4.Panel2Collapsed = true;
                    splitContainer4.Panel2.Hide();
                    splitContainer3.Panel2Collapsed = true;
                    splitContainer3.Panel2.Hide();
                    break;
                case 2:
                    splitContainer4.Panel2Collapsed = true;
                    splitContainer4.Panel2.Hide();
                    splitContainer5.Panel2Collapsed = true;
                    splitContainer5.Panel2.Hide();
                    break;
            }
        }

        private void DisconnectCurrentSource()
        {
            toolstripConnectToggle.Text = "Connect Source";
        }

        private bool ConnectSelectedSource()
        {
            if (!SourceConnect(_availableSources[comboAvailableSources.SelectedIndex]))
                return false;

            hidePanelToolStripMenuItem.Visible = true;

            if (checkBatcSpectrum.Checked)
            {
                hideExtraToolStripMenuItem.Visible = true;
                // show spectrum
                splitContainer2.Panel2Collapsed = false;
                splitContainer2.Panel2.Enabled = true;
                splitContainer2.Panel2.Show();

                this.DoubleBuffered = true;
                batc_spectrum = new BATCSpectrum(spectrum, videoSource.GetVideoSourceCount());
                batc_spectrum.OnSignalSelected += Batc_spectrum_OnSignalSelected;
            }

            if (checkBatcChat.Checked)
            {
                qO100WidebandChatToolStripMenuItem.Visible = true;
                batc_chat = new BATCChat(videoSource);
            }

            if (checkQuicktune.Checked)
            {
                quickTune_control = new QuickTuneControl(videoSource);
            }

            if (checkMqttClient.Checked)
            {
                mqtt_client = new MqttManager();
            }

            if (checkDATVReporter.Checked)
            {
                if (!datv_reporter.Connect())
                {
                    Log.Error("DATV Reporter can't connect - check your settings");
                }
            }

            if (_settings.mute_at_startup)
            {
                _availableSources[comboAvailableSources.SelectedIndex].OverrideDefaultMuted(_settings.mute_at_startup);
            }

            splitContainer1.SplitterDistance = _settings.gui_main_splitter_position;

            videoSource.UpdateFrequencyPresets(stored_frequencies);

            //toolstripConnectToggle.Text = "Disconnect Source";
            toolstripConnectToggle.Visible = false;

            // hide/show panels
            TogglePropertiesPanel(_settings.hide_properties);
            if (checkBatcSpectrum.Checked)
            {
                ToggleExtraToolPanel(_settings.hide_ExtraTool);
            }
            this.Focus();
            return true;
        }

        private void btnSourceConnect_Click(object sender, EventArgs e)
        {
            source_connected = ConnectSelectedSource();
        }

        private void btnSourceSettings_Click(object sender, EventArgs e)
        {
            _availableSources[comboAvailableSources.SelectedIndex].ShowSettings();
            sourceInfo.Text = _availableSources[comboAvailableSources.SelectedIndex].GetDescription();
        }

        private void comboAvailableSources_SelectedIndexChanged(object sender, EventArgs e)
        {
            sourceInfo.Text = _availableSources[comboAvailableSources.SelectedIndex].GetDescription();
        }

        private void checkMqttClient_CheckedChanged(object sender, EventArgs e)
        {
            _settings.enable_mqtt_checkbox = checkMqttClient.Checked;
        }

        private void checkQuicktune_CheckedChanged(object sender, EventArgs e)
        {
            _settings.enable_quicktune_checkbox = checkQuicktune.Checked;
        }

        private void checkBatcSpectrum_CheckedChanged(object sender, EventArgs e)
        {
            _settings.enable_spectrum_checkbox = checkBatcSpectrum.Checked;
        }

        private void checkBatcChat_CheckedChanged(object sender, EventArgs e)
        {
            _settings.enable_chatform_checkbox = checkBatcChat.Checked;
        }

        private void linkBatcWebchatSettings_Click(object sender, EventArgs e)
        {
            // webchat settings
            WebChatSettings wc_settings = new WebChatSettings();
            SettingsManager<WebChatSettings> wc_settingsManager = new SettingsManager<WebChatSettings>("qo100_webchat_settings");
            wc_settings = (wc_settingsManager.LoadSettings(wc_settings));

            WebChatSettngsForm wc_settings_form = new WebChatSettngsForm(ref wc_settings);

            if (wc_settings_form.ShowDialog() == DialogResult.OK)
            {
                wc_settingsManager.SaveSettings(wc_settings);
            }

        }

        private void linkDocumentation_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-documentation/");
        }

        private void linkMqttSettings_Click(object sender, EventArgs e)
        {
            // mqtt settings
            MqttManagerSettings mqtt_settings = new MqttManagerSettings();
            SettingsManager<MqttManagerSettings> mqtt_settingsManager = new SettingsManager<MqttManagerSettings>("mqttclient_settings");
            mqtt_settings = mqtt_settingsManager.LoadSettings(mqtt_settings);

            MqttSettingsForm mqtt_settings_form = new MqttSettingsForm(ref mqtt_settings);

            if (mqtt_settings_form.ShowDialog() == DialogResult.OK)
            {
                mqtt_settingsManager.SaveSettings(mqtt_settings);
            }
        }

        private void linkQuickTuneSettings_Click(object sender, EventArgs e)
        {
            // quick tune settings
            QuickTuneControlSettings quicktune_settings = new QuickTuneControlSettings();
            SettingsManager<QuickTuneControlSettings> quicktune_settingsManager = new SettingsManager<QuickTuneControlSettings>("quicktune_settings");
            quicktune_settings = quicktune_settingsManager.LoadSettings(quicktune_settings);

            QuickTuneControlSettingsForm quicktune_settings_form = new QuickTuneControlSettingsForm(ref quicktune_settings);

            if (quicktune_settings_form.ShowDialog() == DialogResult.OK)
            {
                quicktune_settingsManager.SaveSettings(quicktune_settings);
            }
        }

        private void linkSpectrumDocumentation_Click(object sender, EventArgs e)
        {           
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-spectrum/");
        }

        private void LinkMqttDocumentation_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-mqtt-client/");
        }

        private void linkQuickTuneDocumentation_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-quicktune-control/");
        }

        private void linkBatcWebchatDocumentation_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-webchat/");
        }

        private void linkOpenTunerUpdates_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/open-tuner/");
        }

        private void linkSourceMoreInfo_Click(object sender, EventArgs e)
        {
            if (_availableSources[comboAvailableSources.SelectedIndex].GetMoreInfoLink().Length > 0 ) 
            {
                System.Diagnostics.Process.Start(_availableSources[comboAvailableSources.SelectedIndex].GetMoreInfoLink());
            }
        }

        private void linkGithubIssues_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://github.com/tomvdb/open_tuner/issues");

        }

        private void linkForum_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://forum.batc.org.uk/viewforum.php?f=142");

        }

        private void linkSupport_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.buymeacoffee.com/zr6tg/");
        }

        private void linkBatc_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://batc.org.uk/");

        }

        private void link2ndTS_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/adding-2nd-transport-to-batc-minitiouner-v2/");
        }

        private void linkPicoTuner_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/2024/02/11/picotuner-an-experimental-dual-ts-alternative/");
        }

        private void menuManageFrequencyPresets_Click(object sender, EventArgs e)
        {
            frequencyManagerForm freqManager = new frequencyManagerForm(stored_frequencies);

            freqManager.ShowDialog();

            frequenciesManager.SaveSettings(stored_frequencies);

            videoSource?.UpdateFrequencyPresets(stored_frequencies);
        }

        private void TogglePropertiesPanel(bool hide)
        {
            if (hide)
            {
                splitContainer1.Panel1.Hide();
                splitContainer1.Panel1Collapsed = true;
                properties_hidden = true;
                hidePanelToolStripMenuItem.Text = "Show Properties";
            }
            else
            {
                splitContainer1.Panel1.Show();
                splitContainer1.Panel1Collapsed = false;
                properties_hidden = false;
                hidePanelToolStripMenuItem.Text = "Hide Properties";
            }
        }

        private void ToggleExtraToolPanel(bool hide)
        {
            if (hide)
            {
                splitContainer2.Panel2.Hide();
                splitContainer2.Panel2Collapsed = true;
                ExtraTool_hidden = true;
                hideExtraToolStripMenuItem.Text = "Show Spectrum";
            }
            else
            {
                splitContainer2.Panel2.Show();
                splitContainer2.Panel2Collapsed = false;
                ExtraTool_hidden = false;
                hideExtraToolStripMenuItem.Text = "Hide Spectrum";
            }
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == 0X0100 && (Keys)m.WParam.ToInt32() == Keys.P && ModifierKeys == Keys.Control)
            {
                TogglePropertiesPanel(!properties_hidden);
                _settings.hide_properties = properties_hidden;
                return true;
            }
            if (m.Msg == 0X0100 && (Keys)m.WParam.ToInt32() == Keys.E && ModifierKeys == Keys.Control)
            {
                if (checkBatcSpectrum.Checked)
                {
                    ToggleExtraToolPanel(!ExtraTool_hidden);
                    _settings.hide_ExtraTool = ExtraTool_hidden;
                }
                return true;
            }

            return false;
        }

        private void toolstripConnectToggle_Click(object sender, EventArgs e)
        {
            if (!source_connected)
            {
                source_connected = ConnectSelectedSource();
            }
        }

        private void linkDATVReporterSettings_Click(object sender, EventArgs e)
        {
            datv_reporter.ShowSettings();
        }

        private void checkDATVReporter_CheckedChanged(object sender, EventArgs e)
        {
            _settings.enable_datvreporter_checkbox = checkDATVReporter.Checked;
        }

        private void LinkDatvReportMoreInfo_Click(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.zr6tg.co.za/opentuner-datv-reporter/");
        }

        private void ExtraToolsTab_DrawItem(object sender, DrawItemEventArgs e)
        {

        }

        private void splitContainer3_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            splitContainer3.SplitterDistance = (int)(splitContainer3.Height * 0.5);
            if (splitContainer4.Panel2Collapsed == false)
                splitContainer4.SplitterDistance = (int)(splitContainer4.Width * 0.5);
            if (splitContainer5.Panel2Collapsed == false)
                splitContainer5.SplitterDistance = (int)(splitContainer5.Width * 0.5);
        }

        private void splitContainer4_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            splitContainer3.SplitterDistance = (int)(splitContainer3.Height * 0.5);
            splitContainer4.SplitterDistance = (int)(splitContainer4.Width * 0.5);
            if (splitContainer5.Panel2Collapsed == false)
                splitContainer5.SplitterDistance = (int)(splitContainer5.Width * 0.5);
        }

        private void splitContainer5_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            splitContainer3.SplitterDistance = (int)(splitContainer3.Height * 0.5);
            if (splitContainer4.Panel2Collapsed == false)
                splitContainer4.SplitterDistance = (int)(splitContainer4.Width * 0.5);
            splitContainer5.SplitterDistance = (int)(splitContainer5.Width * 0.5);
        }

        private void hidePanelToolStripMenuItem_Click(object sender, EventArgs e)
        {
            TogglePropertiesPanel(!properties_hidden);
        }

        private void hideExtraToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ToggleExtraToolPanel(!ExtraTool_hidden);
        }
    }
}
