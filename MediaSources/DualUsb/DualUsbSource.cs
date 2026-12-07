using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using opentuner.MediaPlayers;
using opentuner.MediaSources.Minitiouner;
using opentuner.Utilities;
using Serilog;

namespace opentuner.MediaSources.DualUsb
{
    public class DualUsbSettings
    {
        public int Version = 1;
        // Which device gives RX A / B: 1 = MiniTiouner (FTDI), 2 = PicoTuner (USB). The other gives RX C / D.
        public int FirstInterface = 1;
    }

    /// <summary>
    /// Two USB receivers at once: a MiniTiouner (FTDI) and a PicoTuner on USB, four receivers.
    /// RX A / B come from the first device and RX C / D from the second. Each device is a normal
    /// MinitiounerSource with its own settings (LO, LNB, volume): "minitiouner_settings" for the
    /// first and "minitiouner2_settings" for the second.
    /// </summary>
    public class DualUsbSource : OTSource
    {
        private readonly SettingsManager<DualUsbSettings> _settingsManager = new SettingsManager<DualUsbSettings>("dualusb_settings");
        private DualUsbSettings _settings;
        private MinitiounerSource _a, _b;
        private bool _bRunning;
        private Panel _hiddenProperties;
        private readonly CircularBuffer _empty = new CircularBuffer(GlobalDefines.CircularBufferStartingCapacity);

        public override event SourceDataChange OnSourceData;

        public DualUsbSource()
        {
            _settings = _settingsManager.LoadSettings(new DualUsbSettings());
            if (_settings.FirstInterface != 1 && _settings.FirstInterface != 2) _settings.FirstInterface = 1;
        }

        private static string InterfaceName(int i) { return i == 2 ? "PicoTuner (USB)" : "MiniTiouner (FTDI)"; }
        private int SecondInterface => _settings.FirstInterface == 1 ? 2 : 1;

        public MinitiounerSource First => _a;
        public MinitiounerSource Second => _bRunning ? _b : null;

        public override string GetName() { return "Two USB receivers (MiniTiouner + PicoTuner)"; }

        public override string GetDeviceName()
        {
            string a = _a?.GetDeviceName() ?? InterfaceName(_settings.FirstInterface);
            string b = _bRunning ? _b.GetDeviceName() : InterfaceName(SecondInterface) + " not connected";
            return a + " + " + b;
        }

        public override string GetDescription()
        {
            return "Two USB receivers at once (4 RX)" + Environment.NewLine + Environment.NewLine +
                   "RX A / B: " + InterfaceName(_settings.FirstInterface) + Environment.NewLine +
                   "RX C / D: " + InterfaceName(SecondInterface) + Environment.NewLine + Environment.NewLine +
                   "Choose which device is RX A / B in Settings";
        }

        public override string GetMoreInfoLink() { return "https://github.com/makidoja/open_tuner"; }

        // ---- mapping: RX 0/1 -> first device, RX 2/3 -> second device
        private MinitiounerSource Unit(int device, out int local)
        {
            local = device < 2 ? device : device - 2;
            MinitiounerSource s = device < 2 ? _a : (_bRunning ? _b : null);
            if (s == null || local < 0 || local >= s.GetVideoSourceCount()) return null;
            return s;
        }

        public override int Initialize(VideoChangeCallback VideoChangeCB, Control Parent)
        {
            _a = new MinitiounerSource("minitiouner_settings") { ForcedInterface = _settings.FirstInterface, Unit = 0 };
            _b = new MinitiounerSource("minitiouner2_settings") { ForcedInterface = SecondInterface, Unit = 1, QuietErrors = true };
            _bRunning = false;

            int na = _a.Initialize(VideoChangeCB, Parent);
            if (na < 0)
            {
                Log.Error("[DUAL-USB] First device ({Kind}) not found", InterfaceName(_settings.FirstInterface));
                return -1;
            }

            // The second device's legacy properties page is not shown (the modern window has its own).
            _hiddenProperties = new Panel { Visible = false };
            int nb = -1;
            try
            {
                nb = _b.Initialize((video, start) => VideoChangeCB?.Invoke(video + 2, start), _hiddenProperties);
            }
            catch (Exception ex) { Log.Warning(ex, "[DUAL-USB] Second device failed to start"); }
            _bRunning = nb > 0;

            _a.OnSourceData += (nr, data, desc) => OnSourceData?.Invoke(nr, data, desc);
            if (_bRunning)
                _b.OnSourceData += (nr, data, desc) => { if (data != null) data.video_number = nr + 2; OnSourceData?.Invoke(nr + 2, data, "Tuner " + (nr + 3)); };

            Log.Information("[DUAL-USB] RX A/B: {A} ({Na} TS), RX C/D: {B}",
                _a.GetDeviceName(), na, _bRunning ? _b.GetDeviceName() + " (" + nb + " TS)" : InterfaceName(SecondInterface) + " not found");
            if (!_bRunning)
                MessageBox.Show("The second USB receiver (" + InterfaceName(SecondInterface) + ") was not found.\n\n" +
                    "Running with RX A / B only. Check it is plugged in, then DISCONNECT and CONNECT again.",
                    "Two USB receivers", MessageBoxButtons.OK, MessageBoxIcon.Warning);

            return GetVideoSourceCount();
        }

        // Four receivers when both devices run (RX A / B even if the first has a single TS).
        public override int GetVideoSourceCount() { return _bRunning ? 4 : (_a == null ? 2 : Math.Max(1, _a.GetVideoSourceCount())); }

        public void StartReceiverThreadsAfterConfiguration()
        {
            _a?.StartReceiverThreadsAfterConfiguration();
            if (_bRunning) _b.StartReceiverThreadsAfterConfiguration();
        }

        private static List<T> Slice<T>(List<T> list, int start, int count)
        {
            if (list == null) return new List<T>();
            return list.Skip(start).Take(Math.Max(0, count)).ToList();
        }

        public override void ConfigureVideoPlayers(List<OTMediaPlayer> MediaPlayers)
        {
            _a.ConfigureVideoPlayers(Slice(MediaPlayers, 0, _a.GetVideoSourceCount()));
            if (_bRunning) _b.ConfigureVideoPlayers(Slice(MediaPlayers, 2, _b.GetVideoSourceCount()));
        }

        public override void ConfigureTSRecorders(List<TSRecorder> TSRecorders)
        {
            _a.ConfigureTSRecorders(Slice(TSRecorders, 0, _a.GetVideoSourceCount()));
            if (_bRunning) _b.ConfigureTSRecorders(Slice(TSRecorders, 2, _b.GetVideoSourceCount()));
        }

        public override void ConfigureTSStreamers(List<TSUdpStreamer> TSStreamers)
        {
            _a.ConfigureTSStreamers(Slice(TSStreamers, 0, _a.GetVideoSourceCount()));
            if (_bRunning) _b.ConfigureTSStreamers(Slice(TSStreamers, 2, _b.GetVideoSourceCount()));
        }

        public override void ConfigureMediaPath(string MediaPath)
        {
            _a?.ConfigureMediaPath(MediaPath);
            _b?.ConfigureMediaPath(MediaPath);
        }

        public override bool DeviceConnected => _a != null && _a.DeviceConnected;

        public override void SetFrequency(int device, uint frequency, uint symbol_rate, bool offset_included)
        {
            int l; var s = Unit(device, out l); s?.SetFrequency(l, frequency, symbol_rate, offset_included);
        }

        public override long GetFrequency(int device, bool offset_included)
        {
            int l; var s = Unit(device, out l); return s == null ? 0 : s.GetFrequency(l, offset_included);
        }

        public override int GetVolume(int device) { int l; var s = Unit(device, out l); return s == null ? -1 : s.GetVolume(l); }
        public override void UpdateVolume(int device, int volume_delta) { int l; var s = Unit(device, out l); s?.UpdateVolume(l, volume_delta); }
        public override void ToggleMute(int device) { int l; var s = Unit(device, out l); s?.ToggleMute(l); }
        public override void ModernApplyVolume(int device, int volume) { int l; var s = Unit(device, out l); s?.ModernApplyVolume(l, volume); }

        public override Dictionary<string, string> GetSignalData(int device)
        {
            int l; var s = Unit(device, out l);
            return s == null ? new Dictionary<string, string>() : s.GetSignalData(l);
        }

        public override void StartStreaming(int device) { int l; var s = Unit(device, out l); s?.StartStreaming(l); }
        public override void StopStreaming(int device) { int l; var s = Unit(device, out l); s?.StopStreaming(l); }

        public override CircularBuffer GetVideoDataQueue(int device)
        {
            int l; var s = Unit(device, out l);
            return s == null ? _empty : s.GetVideoDataQueue(l);
        }

        public override void RegisterTSConsumer(int device, CircularBuffer ts_buffer_queue)
        {
            int l; var s = Unit(device, out l); s?.RegisterTSConsumer(l, ts_buffer_queue);
        }

        public override void OverrideDefaultMuted(bool Override)
        {
            _a?.OverrideDefaultMuted(Override);
            if (_bRunning) _b.OverrideDefaultMuted(Override);
        }

        public override void UpdateFrequencyPresets(List<StoredFrequency> FrequencyPresets)
        {
            _a?.UpdateFrequencyPresets(FrequencyPresets);
            _b?.UpdateFrequencyPresets(FrequencyPresets);
        }

        public override void Close()
        {
            try { _b?.Close(); } catch (Exception ex) { Log.Warning(ex, "[DUAL-USB] Closing second device"); }
            try { _a?.Close(); } catch (Exception ex) { Log.Warning(ex, "[DUAL-USB] Closing first device"); }
            _bRunning = false;
            try { _hiddenProperties?.Dispose(); } catch { }
            _hiddenProperties = null;
        }

        // ---- modern window bridges: tuner / LNB output 0..3
        public bool ModernSupportsLnbPower => _a != null && _a.ModernSupportsLnbPower;

        public int ModernGetLnbVoltage(int output)
        {
            if (output < 2) return _a == null ? 0 : _a.ModernGetLnbVoltage(output);
            return _bRunning ? _b.ModernGetLnbVoltage(output - 2) : 0;
        }

        public void ModernSetLnbVoltage(int output, int volts)
        {
            if (output < 2) _a?.ModernSetLnbVoltage(output, volts);
            else if (_bRunning) _b.ModernSetLnbVoltage(output - 2, volts);
        }

        public string ModernGetRfInput(int tuner) { int l; var s = Unit(tuner, out l); return s == null ? "—" : s.ModernGetRfInput(l); }
        public void ModernSetRfInput(int tuner, int input) { int l; var s = Unit(tuner, out l); s?.ModernSetRfInput(l, input); }
        public long ModernGetOffset(int tuner) { int l; var s = Unit(tuner, out l); return s == null ? 0 : s.ModernGetOffset(l); }
        public void ModernSetOffset(int tuner, long offsetKHz) { int l; var s = Unit(tuner, out l); s?.ModernSetOffset(l, offsetKHz); }

        // ---- settings: which device is RX A / B, plus each device's own MiniTiouner settings
        public override void ShowSettings()
        {
            using (var f = new Form
            {
                Text = "Two USB receivers",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false,
                ClientSize = new System.Drawing.Size(440, 210),
                Font = new System.Drawing.Font("Segoe UI", 9.5f)
            })
            {
                var label = new Label { Text = "RX A / B come from:", Left = 16, Top = 20, AutoSize = true };
                var combo = new ComboBox { Left = 160, Top = 16, Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
                combo.Items.Add("MiniTiouner (FTDI)   —  RX C / D: PicoTuner");
                combo.Items.Add("PicoTuner (USB)   —  RX C / D: MiniTiouner");
                combo.SelectedIndex = _settings.FirstInterface == 2 ? 1 : 0;
                var hint = new Label
                {
                    Text = "LO, LNB supply and RF input defaults are set per device:",
                    Left = 16, Top = 62, AutoSize = true
                };
                var first = new Button { Text = "RX A / B device settings…", Left = 16, Top = 88, Width = 200, Height = 30 };
                var second = new Button { Text = "RX C / D device settings…", Left = 220, Top = 88, Width = 200, Height = 30 };
                first.Click += (s, e) => new MinitiounerSource("minitiouner_settings").ShowSettings();
                second.Click += (s, e) => new MinitiounerSource("minitiouner2_settings").ShowSettings();
                var note = new Label { Text = "Changes apply at the next CONNECT.", Left = 16, Top = 130, AutoSize = true };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 244, Top = 166, Width = 84, Height = 30 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 336, Top = 166, Width = 84, Height = 30 };
                f.Controls.AddRange(new Control[] { label, combo, hint, first, second, note, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog() == DialogResult.OK)
                {
                    _settings.FirstInterface = combo.SelectedIndex == 1 ? 2 : 1;
                    _settingsManager.SaveSettings(_settings);
                }
            }
        }
    }
}
