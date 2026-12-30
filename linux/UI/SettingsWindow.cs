using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenTuner.Linux.Core;
using OpenTuner.Linux.Core.Usb;

namespace OpenTuner.Linux.UI
{
    /// <summary>Receiver, player and app settings. Returns true when saved.</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly LinuxSettings _s;
        private readonly TextBox _host, _port, _localIp, _media, _host2, _port2;
        private readonly TextBlock _error;
        private readonly ComboBox _receivers, _player;
        private readonly CheckBox _fsBar, _softDraw;
        private readonly CheckBox _discover, _rememberMute, _autoConnect, _second, _autoMove, _streamReconnect;
        private readonly ComboBox _streamWindows, _streamExtra;
        private Control[] _extraSections;
        private readonly TextBox _streamBuffer;
        private Control[] _streamSections = new Control[0];
        private readonly PicoTunerIp _pico;
        private CheckBox _checkUpdates;
        /// <summary>Set by the main window: show its UPDATE button for a build found here.</summary>
        public Action<Updater.Available> UpdateFound;
        private readonly ComboBox _type, _usbInterface, _defaultSr, _defaultRf, _defaultLnbA, _defaultLnbB;
        private readonly TextBox _defaultFreq, _defaultLoA, _defaultLoB;
        private readonly CheckBox _useDefaults;
        private readonly TextBlock _usbFound, _usbAccess;
        private readonly Control[] _ipSections, _usbSections, _whSections, _secondSections, _combinedSections;
        private readonly ComboBox _combinedNet;
        private readonly TextBox _whHost, _whPort, _whLocalIp;
        private readonly ComboBox _sdrDevice, _sdrReceivers, _sdrRollOff, _sdrWhich;
        // SDR 2-4: each its own band (its own script and base port)
        private readonly CheckBox[] _moreOn = new CheckBox[LinuxSettings.MoreSdrs];
        private readonly ComboBox[] _moreDevice = new ComboBox[LinuxSettings.MoreSdrs];
        private readonly ComboBox[] _moreWhich = new ComboBox[LinuxSettings.MoreSdrs];
        private readonly ComboBox[] _moreRx = new ComboBox[LinuxSettings.MoreSdrs];
        private readonly TextBox[] _moreGain = new TextBox[LinuxSettings.MoreSdrs];
        private static readonly string[] WhichOnes = { "1st", "2nd", "3rd", "4th" };
        private readonly TextBox _sdrGain, _sdrFolder;
        private readonly TextBlock _sdrGainLabelNote, _sdrKitFound;
        private Control[] _sdrSections = new Control[0];
        private readonly TextBox[] _udpHost = new TextBox[LinuxSettings.MaxReceivers], _udpPort = new TextBox[LinuxSettings.MaxReceivers];
        // ---- receivers 5-8 (a third unit with the PicoTuners)
        private ComboBox _thirdKind, _thirdSdrRx;
        private TextBox _thirdHost, _thirdPort;
        private Control[] _thirdSections = new Control[0];

        public SettingsWindow(LinuxSettings settings, PicoTunerIp pico = null)
        {
            _s = settings;
            _pico = pico;
            Title = "DATV-OT - Settings";
            Icon = LTheme.AppIcon();
            Width = 660; Height = 760;
            MinWidth = 560; MinHeight = 400;
            // Never taller than the screen: SAVE / CANCEL are pinned at the bottom either way.
            Opened += (s, e) =>
            {
                var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
                if (screen == null) return;
                double h = screen.WorkingArea.Height / screen.Scaling - 60;
                if (Height > h) { Height = Math.Max(MinHeight, h); Position = new PixelPoint(Position.X, screen.WorkingArea.Y + 10); }
            };
            Background = LTheme.B(LTheme.Bg);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            // ---- receiver type
            var typeGrid = new LTheme.FieldGrid(220);
            _type = LTheme.Combo();
            _type.Items.Add("PicoTuner over IP (WinterHill mode, network)");
            _type.Items.Add("MiniTiouner on USB (FTDI module or PicoTuner)");
            _type.Items.Add("BATC WinterHill, 4 receivers (Raspberry Pi, network)");
            _type.Items.Add("Two receivers: USB (RX A/B) + network or second USB (RX C/D)");
            _type.Items.Add("Network streams: BATC streams and URLs (no tuner)");
            _type.Items.Add("SDR on this PC: RTL-SDR, SDRplay, HackRF, Pluto, Lime (up to 4 receivers)");
            _type.SelectedIndex = _s.ReceiverType;
            typeGrid.Add("Receiver", _type);

            // ---- MiniTiouner (USB)
            var usb = new LTheme.FieldGrid(220);
            _usbInterface = LTheme.Combo();
            _usbInterface.Items.Add("Automatic (PicoTuner, then FTDI)");
            _usbInterface.Items.Add("FTDI module (Express / S / Pro 2 / V2)");
            _usbInterface.Items.Add("PicoTuner (USB)");
            _usbInterface.SelectedIndex = _s.UsbInterface;
            _usbInterface.MaxWidth = 380;
            usb.Add("Hardware interface", _usbInterface);
            _usbFound = LTheme.Label("", 12, true, LTheme.Text);
            _usbFound.TextWrapping = TextWrapping.Wrap;
            _usbFound.VerticalAlignment = VerticalAlignment.Center;
            usb.Add("Found", _usbFound, 40);
            _usbAccess = LTheme.Label("", 12, false, LTheme.Muted);
            _usbAccess.TextWrapping = TextWrapping.Wrap;
            _usbAccess.VerticalAlignment = VerticalAlignment.Center;
            usb.Add("USB access", _usbAccess, 40);
            var detect = LTheme.Button("DETECT"); detect.Width = 80; detect.Height = 30;
            detect.Click += (s, e) => RefreshUsb();
            var setup = LTheme.Button("SET UP ACCESS…"); setup.Width = 130; setup.Height = 30;
            setup.Click += async (s, e) => await SetUpUsbAccess();
            var copyCmd = LTheme.Button("COPY COMMAND"); copyCmd.Width = 132; copyCmd.Height = 30;
            copyCmd.Click += async (s, e) =>
            {
                string m; var found = UsbNimInterface.Detect(_usbInterface.SelectedIndex, out m);
                try { if (Clipboard != null) await Clipboard.SetTextAsync(UsbAccess.Command(found)); } catch { }
                _usbAccess.Text = "Command copied: paste it into a terminal, then replug the MiniTiouner.";
            };
            var usbButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            usbButtons.Children.Add(detect); usbButtons.Children.Add(setup); usbButtons.Children.Add(copyCmd);
            usb.Add("", usbButtons, 40);
            _usbInterface.SelectionChanged += (s, e) => RefreshUsb();

            // ---- MiniTiouner default tuner settings (as Windows)
            var defaults = new LTheme.FieldGrid(220);
            _useDefaults = LTheme.Check("Start with these settings at every CONNECT");
            _useDefaults.IsChecked = _s.UsbUseDefaults;
            ToolTip.SetTip(_useDefaults, "Untick to start with the frequency, LO, RF input and LNB supplies you last used");
            defaults.Add("", _useDefaults);
            _defaultFreq = LTheme.TextBox();
            _defaultFreq.Text = (_s.UsbDefaultFrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
            _defaultSr = LTheme.Combo();
            foreach (int sr in ReceiverPanel.SymbolRates) _defaultSr.Items.Add(sr.ToString(CultureInfo.InvariantCulture));
            _defaultSr.SelectedIndex = Math.Max(0, Array.IndexOf(ReceiverPanel.SymbolRates, _s.UsbDefaultSymbolRate));
            var freqRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,110") };
            Grid.SetColumn(_defaultSr, 2);
            freqRow.Children.Add(_defaultFreq); freqRow.Children.Add(_defaultSr);
            defaults.Add("Start frequency (MHz), SR (kS)", freqRow);
            _defaultLoA = LTheme.TextBox(); _defaultLoA.Text = (_s.UsbDefaultLoKHz[0] / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            _defaultLoB = LTheme.TextBox(); _defaultLoB.Text = (_s.UsbDefaultLoKHz[1] / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            var loRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
            Grid.SetColumn(_defaultLoB, 2);
            loRow.Children.Add(_defaultLoA); loRow.Children.Add(_defaultLoB);
            defaults.Add("LNB LO (MHz): RX A, RX B", loRow);
            _defaultRf = LTheme.Combo();
            _defaultRf.Items.Add("Both receivers on input A");
            _defaultRf.Items.Add("RX A on input A, RX B on input B");
            _defaultRf.Items.Add("RX A on input B, RX B on input A");
            _defaultRf.Items.Add("Both receivers on input B");
            _defaultRf.SelectedIndex = _s.UsbDefaultRfInput;
            defaults.Add("RF inputs", _defaultRf);
            _defaultLnbA = LnbCombo(_s.UsbDefaultLnbVolts[0]);
            _defaultLnbB = LnbCombo(_s.UsbDefaultLnbVolts[1]);
            defaults.Add("LNB A supply", _defaultLnbA);
            defaults.Add("LNB B supply", _defaultLnbB);
            _useDefaults.IsCheckedChanged += (s, e) =>
            {
                bool on = _useDefaults.IsChecked == true;
                _defaultFreq.IsEnabled = _defaultSr.IsEnabled = _defaultLoA.IsEnabled = _defaultLoB.IsEnabled =
                    _defaultRf.IsEnabled = _defaultLnbA.IsEnabled = _defaultLnbB.IsEnabled = on;
            };

            // ---- USB + network: which network receiver gives RX C / D
            var combined = new LTheme.FieldGrid(220);
            _combinedNet = LTheme.PlaceInWindow(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
            _combinedNet.Items.Add("PicoTuner (WinterHill mode, network)");
            _combinedNet.Items.Add("BATC WinterHill (Raspberry Pi, network)");
            _combinedNet.Items.Add("Second MiniTiouner / PicoTuner on USB");
            _combinedNet.SelectedIndex = _s.CombinedNetType == 2 ? 1 : _s.CombinedNetType == 1 ? 2 : 0;
            _combinedNet.SelectionChanged += (s2, e2) => ShowType();
            combined.Add("Receiver for RX C / D", _combinedNet);
            var combinedNote = LTheme.Label("RX A / B: the MiniTiouner / PicoTuner on USB (settings below). RX C / D: receivers 1 and 2 " +
                "of the second receiver. With two USB devices, RX A / B take the one chosen below and RX C / D the other.", 11);
            combinedNote.TextWrapping = TextWrapping.Wrap;
            combinedNote.MaxWidth = 370;
            combined.Add("", combinedNote, 46);

            // ---- BATC WinterHill (Raspberry Pi), 4 receivers: own address and base port
            // ---- SDR (virtual Winter Hill on this PC)
            var sdr = new LTheme.FieldGrid(220);
            _sdrDevice = LTheme.Combo();
            foreach (var n in SdrService.DeviceNames) _sdrDevice.Items.Add(n);
            _sdrDevice.SelectedIndex = Math.Max(0, Math.Min(SdrService.DeviceNames.Length - 1, _s.SdrDevice));
            sdr.Add("SDR", _sdrDevice);
            _sdrWhich = LTheme.Combo();
            foreach (var n in WhichOnes) _sdrWhich.Items.Add(n);
            _sdrWhich.SelectedIndex = Math.Max(0, Math.Min(3, _s.SdrDeviceIndex));
            sdr.Add("Which one (two of a make)", _sdrWhich);
            _sdrReceivers = LTheme.Combo();
            foreach (var n in new[] { "1", "2", "3", "4" }) _sdrReceivers.Items.Add(n);
            _sdrReceivers.SelectedIndex = Math.Max(0, Math.Min(3, _s.SdrReceivers - 1));
            sdr.Add("Receivers", _sdrReceivers);
            _sdrRollOff = LTheme.Combo();
            _sdrRollOff.Items.Add("0.35 (most stations)");
            _sdrRollOff.Items.Add("0.25");
            _sdrRollOff.Items.Add("0.20 (DATV TX default)");
            _sdrRollOff.SelectedIndex = Math.Max(0, Math.Min(2, _s.SdrRollOff));
            sdr.Add("Roll-off", _sdrRollOff);
            _sdrGain = LTheme.TextBox();
            sdr.Add("Gain", _sdrGain);
            _sdrGainLabelNote = LTheme.Label("", 11);
            _sdrGainLabelNote.TextWrapping = TextWrapping.Wrap;
            _sdrGainLabelNote.MaxWidth = 370;
            sdr.Add("", _sdrGainLabelNote, 40);
            _sdrFolder = LTheme.TextBox(); _sdrFolder.Text = _s.SdrFolder;
            _sdrFolder.Watermark = "the one that comes with DATV-OT";
            sdr.Add("SDR kit folder (optional)", _sdrFolder);
            _sdrKitFound = LTheme.Label("", 11);
            _sdrKitFound.TextWrapping = TextWrapping.Wrap;
            _sdrKitFound.MaxWidth = 370;
            sdr.Add("", _sdrKitFound, 36);
            // More SDRs, each on its own band (QO-100 on one, 70 cm on another): 8 receivers in all.
            var moreHead = LTheme.Label("SDR  ·  which one  ·  receivers  ·  gain (SDRplay: LNA state)", 11);
            sdr.Add("More SDRs, each its own band", moreHead, 26);
            for (int i = 0; i < LinuxSettings.MoreSdrs; i++)
            {
                int k = i;
                _moreOn[i] = LTheme.Check("");
                _moreOn[i].IsChecked = _s.SdrMoreEnabled[i];
                _moreDevice[i] = LTheme.Combo(); _moreDevice[i].Width = 130;
                foreach (var n in SdrService.DeviceNames) _moreDevice[i].Items.Add(n);
                _moreDevice[i].SelectedIndex = Math.Max(0, Math.Min(SdrService.DeviceNames.Length - 1, _s.SdrMoreDevice[i]));
                _moreWhich[i] = LTheme.Combo(); _moreWhich[i].Width = 66;
                foreach (var n in WhichOnes) _moreWhich[i].Items.Add(n);
                _moreWhich[i].SelectedIndex = Math.Max(0, Math.Min(3, _s.SdrMoreIndex[i]));
                _moreRx[i] = LTheme.Combo(); _moreRx[i].Width = 56;
                foreach (var n in new[] { "1", "2", "3", "4" }) _moreRx[i].Items.Add(n);
                _moreRx[i].SelectedIndex = Math.Max(0, Math.Min(3, _s.SdrMoreReceivers[i] - 1));
                _moreGain[i] = LTheme.TextBox(); _moreGain[i].Width = 50;
                _moreGain[i].Watermark = "auto";
                if (_s.SdrMoreGain[i] >= 0) _moreGain[i].Text = _s.SdrMoreGain[i].ToString(CultureInfo.InvariantCulture);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                row.Children.Add(_moreOn[i]); row.Children.Add(_moreDevice[i]); row.Children.Add(_moreWhich[i]);
                row.Children.Add(_moreRx[i]); row.Children.Add(_moreGain[i]);
                void Enable() { bool on = _moreOn[k].IsChecked == true; _moreDevice[k].IsEnabled = _moreWhich[k].IsEnabled = _moreRx[k].IsEnabled = _moreGain[k].IsEnabled = on; }
                _moreOn[i].IsCheckedChanged += (o, e) => Enable();
                Enable();
                sdr.Add("SDR " + (i + 2), row, 38);
            }
            var moreNote = LTheme.Label("Each SDR has its own receivers (RX A onwards are SDR 1's, then SDR 2's ...) and its own base port " +
                "(base + 100, + 200, + 300). Which one: the 1st, 2nd ... of that make found, e.g. two RTL-SDRs.", 11);
            moreNote.TextWrapping = TextWrapping.Wrap;
            moreNote.MaxWidth = 370;
            sdr.Add("", moreNote, 50);
            var sdrNote = LTheme.Label("CONNECT starts the SDR kit's virtual Winter Hill (sdr-winterhill.py) and tunes it here; " +
                "DISCONNECT stops it. One SDR captures 2.4 MHz (RTL-SDR), about 9 MHz (SDRplay) or 6 MHz (the others): receivers must be within that of " +
                "each other. From an LNB put a 10 dB attenuator and a DC block in front of the SDR. Setup of each SDR: HELP, section 12. " +
                "DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev (via HB9IIU's SDR-Tiouner).", 11);
            sdrNote.TextWrapping = TextWrapping.Wrap;
            sdrNote.MaxWidth = 370;
            sdr.Add("", sdrNote, 120);
            ShowSdrGain(true);
            _sdrDevice.SelectionChanged += (o, e) => ShowSdrGain(false);
            _sdrFolder.TextChanged += (o, e) => ShowSdrKit();
            ShowSdrKit();

            var wh = new LTheme.FieldGrid(220);
            _whHost = LTheme.TextBox(); _whHost.Text = _s.WinterHillHost;
            _whHost.Watermark = "e.g. 192.168.1.50";
            wh.Add("WinterHill address", _whHost);
            _whPort = LTheme.TextBox(); _whPort.Text = _s.WinterHillBasePort.ToString(CultureInfo.InvariantCulture);
            wh.Add("UDP base port", _whPort);
            _whLocalIp = LTheme.TextBox(); _whLocalIp.Text = _s.LocalIp;
            _whLocalIp.Watermark = "automatic";
            wh.Add("This PC's address (for the TS)", _whLocalIp);
            var whNote = LTheme.Label("The WinterHill sends each receiver's TS to the PC that last tuned it. Its base port ends in 00 " +
                "(9900 by default) and must differ from any PicoTuner's by at least 100. It does not broadcast, so enter its address. " +
                "Firewall: sudo ufw allow 9901,9941:9944/udp", 11);
            whNote.TextWrapping = TextWrapping.Wrap;
            whNote.MaxWidth = 370;
            wh.Add("", whNote, 62);

            var receiver = new LTheme.FieldGrid(220);
            _host = LTheme.TextBox(); _host.Text = _s.Host;
            receiver.Add("PicoTuner / WinterHill address", _host);
            _discover = LTheme.Check("Find the PicoTuner automatically (UDP 9997 broadcasts)");
            _discover.IsChecked = _s.AutoDiscover;
            receiver.Add("", _discover);
            _port = LTheme.TextBox(); _port.Text = _s.BasePort.ToString(CultureInfo.InvariantCulture);
            receiver.Add("UDP base port", _port);
            _receivers = LTheme.Combo();
            _receivers.Items.Add("1"); _receivers.Items.Add("2");
            _receivers.SelectedIndex = _s.Receivers == 1 ? 0 : 1;
            receiver.Add("Receivers", _receivers);
            _localIp = LTheme.TextBox(); _localIp.Text = _s.LocalIp;
            _localIp.Watermark = "automatic: " + string.Join(", ", PicoTunerIp.LocalAddresses(_s.Host));
            receiver.Add("This PC's address (for the TS)", _localIp);

            // ---- second PicoTuner (Winter Hill mode): RX C and D
            var second = new LTheme.FieldGrid(220);
            _second = LTheme.Check("Use a second PicoTuner for RX C and D (4 receivers)");
            _second.IsChecked = _s.SecondPicoTuner;
            second.Add("", _second);
            _host2 = LTheme.TextBox(); _host2.Text = _s.SecondHost;
            _host2.Watermark = "e.g. 192.168.1.92 (found automatically if blank)";
            second.Add("Second PicoTuner address", _host2);
            _port2 = LTheme.TextBox(); _port2.Text = _s.SecondBasePort.ToString(CultureInfo.InvariantCulture);
            second.Add("Second UDP base port", _port2);
            _autoMove = LTheme.Check("If both start on the same base port (9900 at power-up), move the second one to this base port automatically");
            _autoMove.IsChecked = _s.AutoMoveSecondBasePort;
            if (_autoMove.Content is string amText) _autoMove.Content = new TextBlock { Text = amText, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            second.Add("", _autoMove, 40);
            var secondNote = LTheme.Label("Set the second PicoTuner's own base port to match (default 10000); it must be at least 100 " +
                "away from the first. Firewall: sudo ufw allow 10001,10041:10042/udp", 11);
            secondNote.TextWrapping = TextWrapping.Wrap;
            secondNote.MaxWidth = 370;
            second.Add("", secondNote, 46);
            var tools = LTheme.Button("PICOTUNER TOOLS…  (find units, set base port)"); tools.Height = 30;
            tools.HorizontalAlignment = HorizontalAlignment.Left;
            tools.IsEnabled = _pico != null;
            tools.Click += async (s, e) =>
            {
                var w = new PicoTunerToolsWindow(_pico, unit => CurrentPort(unit), (unit, ip, port) =>
                {
                    if (unit == 0)
                    {
                        _host.Text = ip;
                        _port.Text = port.ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        _second.IsChecked = true;
                        _host2.Text = ip;
                        _port2.Text = port.ToString(CultureInfo.InvariantCulture);
                    }
                    _error.Text = "";
                });
                await w.ShowDialog(this);
            };
            second.Add("", tools, 40);
            void SyncSecond()
            {
                bool on = _second.IsChecked == true;
                _host2.IsEnabled = _port2.IsEnabled = _autoMove.IsEnabled = on;
                _receivers.IsEnabled = !on;
                if (on) _receivers.SelectedIndex = 1;
            }
            _second.IsCheckedChanged += (s, e) => SyncSecond();
            SyncSecond();

            var app = new LTheme.FieldGrid(220);
            _player = LTheme.Combo();
            _player.Items.Add("VLC");
            _player.Items.Add("MPV (H.264 / H.265 / H.266)");
            _player.Items.Add("FFmpeg (as Windows: needs ffmpeg installed)");
            _player.SelectedIndex = _s.Player == "MPV" ? 1 : _s.Player == "FFmpeg" ? 2 : 0;
            app.Add("Video player", _player);
            _rememberMute = LTheme.Check("Remember MUTE when DATV-OT is closed");
            _rememberMute.IsChecked = _s.RememberMute;
            app.Add("", _rememberMute);
            _fsBar = LTheme.Check("Show the \"Exit full screen (Esc / F11)\" bar in full screen");
            _fsBar.IsChecked = _s.ShowFullScreenBar;
            app.Add("", _fsBar);
            _softDraw = LTheme.Check("Software drawing: use if the window flickers or dials and buttons go blank (restart DATV-OT)");
            _softDraw.IsChecked = _s.SoftwareRendering;
            if (_softDraw.Content is string sdText) _softDraw.Content = new TextBlock { Text = sdText, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            app.Add("", _softDraw, 40);
            _autoConnect = LTheme.Check("Connect when DATV-OT starts");
            _autoConnect.IsChecked = _s.AutoConnect;
            app.Add("", _autoConnect);
            _media = LTheme.TextBox(); _media.Text = _s.MediaPath;
            _media.Watermark = "~/Pictures/OpenTuner";
            app.Add("Snapshots folder", _media);

            var note = LTheme.Label("Video: VLC (sudo apt install vlc) or MPV, which is built in and plays H.266 too. " +
                "Settings are saved in " + LinuxSettings.FilePath + ".", 11.5);
            note.Margin = new Thickness(0, 10, 0, 0);

            var save = LTheme.Button("SAVE", true); save.Width = 110; save.Height = 34;
            var cancel = LTheme.Button("CANCEL"); cancel.Width = 110; cancel.Height = 34;
            save.Click += (s, e) => { if (Apply()) Close(true); };
            cancel.Click += (s, e) => Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);

            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(Section("RECEIVER TYPE"));
            stack.Children.Add(LTheme.Card(typeGrid.Grid));
            var ipHead = Section("RECEIVER  (PicoTuner over IP, WinterHill mode)");
            var ipCard = LTheme.Card(receiver.Grid);
            var secondHead = Section("SECOND PICOTUNER  (Winter Hill mode, RX C / D)");
            var secondCard = LTheme.Card(second.Grid);
            var usbHead = Section("MINITIOUNER  (USB)");
            var usbCard = LTheme.Card(usb.Grid);
            var defHead = Section("MINITIOUNER DEFAULT TUNER SETTINGS");
            var defCard = LTheme.Card(defaults.Grid);
            var whHead = Section("BATC WINTERHILL  (Raspberry Pi)");
            var whCard = LTheme.Card(wh.Grid);
            var sdrHead = Section("SDR  (virtual Winter Hill on this PC)");
            var sdrCard = LTheme.Card(sdr.Grid);
            _sdrSections = new Control[] { sdrHead, sdrCard };
            // ---- network streams
            var streams = new LTheme.FieldGrid(220);
            _streamWindows = LTheme.Combo();
            _streamWindows.Items.Add("1"); _streamWindows.Items.Add("2"); _streamWindows.Items.Add("4"); _streamWindows.Items.Add("8 (4 x 2 tiles)");
            _streamWindows.SelectedIndex = _s.StreamWindows == 1 ? 0 : _s.StreamWindows == 2 ? 1 : _s.StreamWindows == 8 ? 3 : 2;
            streams.Add("Windows", _streamWindows);
            _streamBuffer = LTheme.TextBox(); _streamBuffer.Text = _s.StreamCachingMs.ToString(CultureInfo.InvariantCulture);
            streams.Add("Network buffer (ms)", _streamBuffer);
            _streamReconnect = LTheme.Check("Reconnect a stream that drops");
            _streamReconnect.IsChecked = _s.StreamAutoReconnect;
            streams.Add("", _streamReconnect);
            var streamNote = LTheme.Label("Choose what each window plays with the STREAMS button: BATC's live list, favourites, " +
                "or any URL (rtmp, srt, rtsp, http / HLS, udp, a file).", 11);
            streamNote.TextWrapping = TextWrapping.Wrap;
            streamNote.MaxWidth = 370;
            streams.Add("", streamNote, 46);
            var streamHead = Section("NETWORK STREAMS");
            var streamCard = LTheme.Card(streams.Grid);
            _streamSections = new Control[] { streamHead, streamCard };

            // ---- stream output: each receiver's TS by UDP (the UDP button on each receiver)
            var udp = new LTheme.FieldGrid(220);
            for (int i = 0; i < LinuxSettings.MaxReceivers; i++)
            {
                _udpHost[i] = LTheme.TextBox(); _udpHost[i].Text = _s.UdpOutHost[i];
                _udpPort[i] = LTheme.TextBox(); _udpPort[i].Text = _s.UdpOutPort[i].ToString(CultureInfo.InvariantCulture);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,90") };
                Grid.SetColumn(_udpPort[i], 2);
                row.Children.Add(_udpHost[i]); row.Children.Add(_udpPort[i]);
                udp.Add("RX " + (char)('A' + i) + ": address, port", row);
            }
            var udpNote = LTheme.Label("The UDP button on a receiver sends its transport stream, untouched, here: 127.0.0.1 for this PC " +
                "(VLC: udp://@:5000, OBS: Media Source udp://127.0.0.1:5000), another PC's address, or a multicast group (239.x.x.x).", 11);
            udpNote.TextWrapping = TextWrapping.Wrap;
            udpNote.MaxWidth = 370;
            udp.Add("", udpNote, 62);
            var udpHead = Section("STREAM OUTPUT  (UDP)");
            var udpCard = LTheme.Card(udp.Grid);

            // ---- stream windows beside the receivers (any tuner type)
            var extra = new LTheme.FieldGrid(220);
            _streamExtra = LTheme.Combo();
            _streamExtra.Items.Add("None"); _streamExtra.Items.Add("1"); _streamExtra.Items.Add("2");
            _streamExtra.SelectedIndex = Math.Max(0, Math.Min(2, _s.StreamExtraWindows));
            extra.Add("Extra stream windows", _streamExtra);
            var extraNote = LTheme.Label("With 1 or 2 receivers: windows beside them for BATC / network streams " +
                "(2 receivers + 2 streams = RX A/B live, RX C/D streams). Any receiver window can also show a stream: " +
                "STREAMS → PLAY in that window; STOP gives it back to the receiver.", 11);
            extraNote.TextWrapping = TextWrapping.Wrap;
            extraNote.MaxWidth = 370;
            extra.Add("", extraNote, 62);
            var extraHead = Section("STREAM WINDOWS  (beside the receivers)");
            var extraCard = LTheme.Card(extra.Grid);
            _extraSections = new Control[] { extraHead, extraCard };

            // ---- receivers 5-8: a BATC Winter Hill on the network, or the SDR on this PC (as the Windows 2.0.0)
            var third = new LTheme.FieldGrid(220);
            _thirdKind = LTheme.Combo();
            _thirdKind.Items.Add("None");
            _thirdKind.Items.Add("BATC Winter Hill on the network (4 receivers)");
            _thirdKind.Items.Add("SDR on this PC (1-4 receivers)");
            _thirdKind.SelectedIndex = Math.Max(0, Math.Min(2, _s.ThirdUnitKind));
            third.Add("Receivers 5-8", _thirdKind);
            _thirdHost = LTheme.TextBox(); _thirdHost.Text = _s.ThirdUnitHost;
            _thirdHost.Watermark = "Winter Hill address, e.g. 192.168.1.50 (found automatically if blank)";
            third.Add("Winter Hill address", _thirdHost);
            _thirdPort = LTheme.TextBox(); _thirdPort.Text = _s.ThirdUnitBasePort.ToString(CultureInfo.InvariantCulture);
            third.Add("UDP base port", _thirdPort);
            _thirdSdrRx = LTheme.Combo();
            foreach (var n in new[] { "1", "2", "3", "4" }) _thirdSdrRx.Items.Add(n);
            _thirdSdrRx.SelectedIndex = Math.Max(0, Math.Min(3, _s.ThirdUnitSdrReceivers - 1));
            third.Add("SDR receivers", _thirdSdrRx);
            var thirdNote = LTheme.Label("After RX A-B (or A-D with a second PicoTuner) come the third unit's receivers, up to RX H: " +
                "5-8 receivers show as 4 x 2 tiles, with SIGNAL and INFO of the tile you click above them. Its base port must be at " +
                "least 100 away from the PicoTuners' (default 10100; set the Winter Hill to it). The SDR uses the device, gain and " +
                "kit set under SDR below.", 11);
            thirdNote.TextWrapping = TextWrapping.Wrap;
            thirdNote.MaxWidth = 370;
            third.Add("", thirdNote, 78);
            var thirdHead = Section("RECEIVERS 5-8  (with the PicoTuners: RX E-H)");
            var thirdCard = LTheme.Card(third.Grid);
            _thirdSections = new Control[] { thirdHead, thirdCard };
            void SyncThird()
            {
                int k = _thirdKind.SelectedIndex;
                _thirdHost.IsEnabled = k == 1;
                _thirdPort.IsEnabled = k != 0;
                _thirdSdrRx.IsEnabled = k == 2;
                ShowType();
            }
            _thirdKind.SelectionChanged += (o, e) => SyncThird();

            var combinedHead = Section("TWO RECEIVERS  (RX A / B on USB, RX C / D on the second)");
            var combinedCard = LTheme.Card(combined.Grid);
            foreach (var c in new Control[] { streamHead, streamCard, udpHead, udpCard, extraHead, extraCard, combinedHead, combinedCard, ipHead, ipCard, secondHead, secondCard, thirdHead, thirdCard, whHead, whCard, sdrHead, sdrCard, usbHead, usbCard, defHead, defCard }) stack.Children.Add(c);
            _ipSections = new Control[] { ipHead, ipCard };
            _secondSections = new Control[] { secondHead, secondCard };
            _whSections = new Control[] { whHead, whCard };
            _combinedSections = new Control[] { combinedHead, combinedCard };
            _usbSections = new Control[] { usbHead, usbCard, defHead, defCard };
            _type.SelectionChanged += (s, e) => ShowType();
            SyncThird();
            stack.Children.Add(Section("APPLICATION"));
            stack.Children.Add(LTheme.Card(app.Grid));

            // ---- updates from GitHub
            var updates = new LTheme.FieldGrid(220);
            updates.Add("This version", LTheme.Label(Updater.Version + (Updater.Commit.Length > 0 ? "  (build " + Updater.Short(Updater.Commit) + ")" : "  (local build)"), 12, true, LTheme.Text));
            _checkUpdates = LTheme.Check("Check GitHub for a newer build when DATV-OT starts");
            _checkUpdates.IsChecked = _s.CheckUpdates;
            updates.Add("", _checkUpdates);
            var checkNow = LTheme.Button("CHECK NOW"); checkNow.Width = 110; checkNow.Height = 30;
            var updateResult = LTheme.Label("", 12, false, LTheme.Muted);
            updateResult.TextWrapping = TextWrapping.Wrap;
            updateResult.VerticalAlignment = VerticalAlignment.Center;
            checkNow.Click += async (s, e) =>
            {
                checkNow.IsEnabled = false;
                updateResult.Text = "Checking…";
                updateResult.Foreground = LTheme.B(LTheme.Muted);
                var found = await Updater.CheckAsync();
                checkNow.IsEnabled = true;
                if (found != null)
                {
                    updateResult.Text = found.Title + " is available: press UPDATE at the top of the main window.";
                    updateResult.Foreground = LTheme.B(LTheme.Green);
                    UpdateFound?.Invoke(found);
                }
                else updateResult.Text = Updater.Commit.Length == 0 ? "This is a local build; updates are offered to installed builds." : "Up to date (or GitHub not reachable).";
            };
            var updRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            updRow.Children.Add(checkNow); updRow.Children.Add(updateResult);
            updates.Add("", updRow, 40);
            stack.Children.Add(Section("UPDATES"));
            stack.Children.Add(LTheme.Card(updates.Grid));
            stack.Children.Add(note);
            _error = LTheme.Label("", 12, true, LTheme.Red);
            _error.TextWrapping = TextWrapping.Wrap;
            var footer = new Border
            {
                Background = LTheme.B(LTheme.Surface),
                BorderBrush = LTheme.B(LTheme.Border),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10),
                Child = new DockPanel { Children = { buttons, _error } }
            };
            DockPanel.SetDock(buttons, Dock.Right);
            _error.VerticalAlignment = VerticalAlignment.Center;
            _error.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(footer, Dock.Bottom);
            var root = new DockPanel();
            root.Children.Add(footer);
            root.Children.Add(new ScrollViewer { Content = stack, Padding = new Thickness(16), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
            Content = root;
        }

        private static ComboBox LnbCombo(int volts)
        {
            var c = LTheme.Combo();
            c.Items.Add("Off"); c.Items.Add("13 V (vertical)"); c.Items.Add("18 V (horizontal)");
            c.SelectedIndex = volts == 13 ? 1 : volts == 18 ? 2 : 0;
            return c;
        }

        private static int Volts(ComboBox c) { return c.SelectedIndex == 1 ? 13 : c.SelectedIndex == 2 ? 18 : 0; }

        /// <summary>SDRplay: LNA state; the others: gain in dB.</summary>
        private void ShowSdrGain(bool fromSettings)
        {
            bool rsp = _sdrDevice.SelectedIndex == 1;
            if (rsp)
            {
                _sdrGain.Text = _s.SdrLnaState.ToString(CultureInfo.InvariantCulture);
                _sdrGainLabelNote.Text = "SDRplay: LNA state, 0 = most gain (RSP1 0-3, RSP1A 0-9). 2 with a 10 dB attenuator suits an LNB.";
            }
            else
            {
                _sdrGain.Text = _s.SdrGain >= 0 ? _s.SdrGain.ToString(CultureInfo.InvariantCulture) : "";
                _sdrGain.Watermark = "40";
                _sdrGainLabelNote.Text = "Gain in dB (empty = 40). From an LNB start low and raise it while the MER improves.";
            }
        }

        private void ShowSdrKit()
        {
            var probe = new LinuxSettings { SdrFolder = (_sdrFolder.Text ?? "").Trim() };
            string kit = SdrService.FindKit(probe);
            _sdrKitFound.Text = kit != null ? "Found: " + kit : "Not found: reinstall DATV-OT, or enter the folder of an SDR kit.";
            _sdrKitFound.Foreground = LTheme.B(kit != null ? LTheme.Green : LTheme.Amber);
        }

        private void ShowType()
        {
            int type = _type.SelectedIndex;
            bool combined = type == 3;
            bool usb = type == 1 || combined;
            bool winterHill = type == 2 || (combined && _combinedNet.SelectedIndex == 1);
            bool pico = type == 0 || (combined && _combinedNet.SelectedIndex == 0);   // index 2: second USB, no network section
            foreach (var c in _combinedSections) c.IsVisible = combined;
            foreach (var c in _streamSections) c.IsVisible = type == 4;
            if (_extraSections != null) foreach (var c in _extraSections) c.IsVisible = type != 4;
            foreach (var c in _ipSections) c.IsVisible = pico;
            foreach (var c in _secondSections) c.IsVisible = type == 0;   // two PicoTuners: PicoTuner type only
            foreach (var c in _usbSections) c.IsVisible = usb;
            foreach (var c in _whSections) c.IsVisible = winterHill;
            foreach (var c in _thirdSections) c.IsVisible = type == 0;
            bool thirdSdr = type == 0 && _thirdKind != null && _thirdKind.SelectedIndex == 2;
            foreach (var c in _sdrSections) c.IsVisible = type == 5 || thirdSdr;
            if (_sdrReceivers != null) _sdrReceivers.IsEnabled = type == 5;   // the third unit has its own count
            if (usb) RefreshUsb();
        }

        /// <summary>What is plugged in, and whether this user may open it.</summary>
        private void RefreshUsb()
        {
            string message;
            var found = UsbNimInterface.Detect(_usbInterface.SelectedIndex, out message);
            _usbFound.Text = found != null ? found.ToString() : message;
            _usbFound.Foreground = LTheme.B(found != null ? LTheme.Green : LTheme.Amber);
            if (found == null)
            {
                _usbAccess.Text = UsbAccess.RuleInstalled ? "USB access is set up." : "Plug the MiniTiouner in, then press DETECT.";
                return;
            }
            bool ok = UsbAccess.CanOpen(found.Main) && (found.Second == null || UsbAccess.CanOpen(found.Second));
            _usbAccess.Text = ok ? "OK: this user can open it." : "Needs a one-time setup so this user can open it: press SET UP ACCESS.";
            _usbAccess.Foreground = LTheme.B(ok ? LTheme.Green : LTheme.Amber);
        }

        private async System.Threading.Tasks.Task SetUpUsbAccess()
        {
            string m;
            var found = UsbNimInterface.Detect(_usbInterface.SelectedIndex, out m);
            _usbAccess.Text = "Asking for your password…";
            string message = "";
            bool ok = await System.Threading.Tasks.Task.Run(() => UsbAccess.Install(found, out message));
            _usbAccess.Text = message;
            _usbAccess.Foreground = LTheme.B(ok ? LTheme.Green : LTheme.Amber);
        }

        private int CurrentPort(int unit)
        {
            int p;
            var box = unit == 0 ? _port : _port2;
            if (unit == 1 && _second.IsChecked != true) return -1000;
            return int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) ? p : -1000;
        }

        private static TextBlock Section(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Muted), Margin = new Thickness(2, 4, 0, 0) };
        }

        private bool Apply()
        {
            int port;
            if (!int.TryParse(_port.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 1024 || port > 65000)
            {
                _error.Text = "The UDP base port must be a number between 1024 and 65000.";
                _port.Focus();
                return false;
            }
            bool dual = _second.IsChecked == true;
            int port2 = _s.SecondBasePort;
            string host2 = (_host2.Text ?? "").Trim();
            if (dual)
            {
                if (!int.TryParse(_port2.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port2) || port2 < 1024 || port2 > 65000)
                {
                    _error.Text = "The second base port must be a number between 1024 and 65000.";
                    _port2.Focus();
                    return false;
                }
                if (!LinuxSettings.BasePortsCompatible(port, port2))
                {
                    _error.Text = "The two base ports must be at least 100 apart (for example 9900 and 10000).";
                    _port2.Focus();
                    return false;
                }
                System.Net.IPAddress ip;
                if (host2.Length > 0 && !System.Net.IPAddress.TryParse(host2, out ip))
                {
                    _error.Text = "The second PicoTuner address must be an IP address (or blank to find it automatically).";
                    _host2.Focus();
                    return false;
                }
                if (host2.Length > 0 && host2 == (_host.Text ?? "").Trim())
                {
                    _error.Text = "The second PicoTuner needs a different address from the first.";
                    _host2.Focus();
                    return false;
                }
            }
            bool usesWinterHill = _type.SelectedIndex == 2 || (_type.SelectedIndex == 3 && _combinedNet.SelectedIndex == 1);
            if (usesWinterHill)
            {
                int whPort;
                System.Net.IPAddress whIp;
                string whHost = (_whHost.Text ?? "").Trim();
                if (!System.Net.IPAddress.TryParse(whHost, out whIp))
                { _error.Text = "Enter the WinterHill's IP address, e.g. 192.168.1.50."; _whHost.Focus(); return false; }
                if (!int.TryParse(_whPort.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out whPort) ||
                    whPort < 1024 || whPort > 65000 || whPort % 100 != 0)
                { _error.Text = "The WinterHill base port must end in 00, e.g. 9900."; _whPort.Focus(); return false; }
                _s.WinterHillHost = whHost;
                _s.WinterHillBasePort = whPort;
            }
            long defaultKHz, loA, loB;
            if (_type.SelectedIndex == 1 || _type.SelectedIndex == 3)
            {
                if (!ReceiverPanel.TryMHzToKHz(_defaultFreq.Text, out defaultKHz) || defaultKHz < 100000)
                { _error.Text = "Enter the MiniTiouner start frequency in MHz, e.g. 10491.500."; _defaultFreq.Focus(); return false; }
                if (!ReceiverPanel.TryMHzToKHz(_defaultLoA.Text, out loA) || !ReceiverPanel.TryMHzToKHz(_defaultLoB.Text, out loB))
                { _error.Text = "Enter the LNB LO in MHz, e.g. 9750 (0 for no LNB)."; _defaultLoA.Focus(); return false; }
                _s.UsbDefaultFrequencyKHz = defaultKHz;
                _s.UsbDefaultLoKHz = new[] { loA, loB };
            }
            int thirdKind = _type.SelectedIndex == 0 ? _thirdKind.SelectedIndex : _s.ThirdUnitKind;
            int thirdPort = _s.ThirdUnitBasePort;
            string thirdHost = (_thirdHost.Text ?? "").Trim();
            if (_type.SelectedIndex == 0 && thirdKind != 0)
            {
                if (!int.TryParse(_thirdPort.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out thirdPort) || thirdPort < 1024 || thirdPort > 65000)
                { _error.Text = "Receivers 5-8: the base port must be a number between 1024 and 65000."; _thirdPort.Focus(); return false; }
                if (!LinuxSettings.BasePortsCompatible(port, thirdPort) || (dual && !LinuxSettings.BasePortsCompatible(port2, thirdPort)))
                { _error.Text = "Receivers 5-8: the base port must be at least 100 away from the PicoTuners' (for example 10100)."; _thirdPort.Focus(); return false; }
                System.Net.IPAddress tip;
                if (thirdKind == 1 && thirdHost.Length > 0 && !System.Net.IPAddress.TryParse(thirdHost, out tip))
                { _error.Text = "Receivers 5-8: the Winter Hill address must be an IP address (or blank to find it automatically)."; _thirdHost.Focus(); return false; }
            }
            if (_type.SelectedIndex == 5 || (_type.SelectedIndex == 0 && thirdKind == 2))
            {
                string g = (_sdrGain.Text ?? "").Trim();
                double gain;
                if (_sdrDevice.SelectedIndex == 1)
                {
                    int lna;
                    if (!int.TryParse(g, NumberStyles.Integer, CultureInfo.InvariantCulture, out lna) || lna < 0 || lna > 9)
                    { _error.Text = "Enter the SDRplay LNA state, 0 to 9 (2 suits an LNB with a 10 dB attenuator)."; _sdrGain.Focus(); return false; }
                    _s.SdrLnaState = lna;
                }
                else if (g.Length == 0) _s.SdrGain = -1;
                else if (double.TryParse(g, NumberStyles.Float, CultureInfo.InvariantCulture, out gain) && gain >= 0 && gain <= 120)
                    _s.SdrGain = gain;
                else { _error.Text = "Enter the SDR gain in dB, e.g. 40 (or leave it empty)."; _sdrGain.Focus(); return false; }
                _s.SdrDevice = _sdrDevice.SelectedIndex;
                if (_type.SelectedIndex == 5)
                {
                    int all = _sdrReceivers.SelectedIndex + 1;
                    var gains = new double[LinuxSettings.MoreSdrs];
                    for (int i = 0; i < LinuxSettings.MoreSdrs; i++)
                    {
                        gains[i] = -1;
                        if (_moreOn[i].IsChecked != true) continue;
                        all += _moreRx[i].SelectedIndex + 1;
                        string mg = (_moreGain[i].Text ?? "").Trim();
                        if (mg.Length > 0 && (!double.TryParse(mg, NumberStyles.Float, CultureInfo.InvariantCulture, out gains[i]) || gains[i] < 0 || gains[i] > 120))
                        { _error.Text = "SDR " + (i + 2) + " gain: dB (SDRplay: the LNA state 0-9), or empty for the default."; _moreGain[i].Focus(); return false; }
                    }
                    if (all > LinuxSettings.MaxReceivers)
                    { _error.Text = "The SDRs have " + all + " receivers between them: 8 at most."; return false; }
                    for (int i = 0; i < LinuxSettings.MoreSdrs; i++)
                    {
                        _s.SdrMoreEnabled[i] = _moreOn[i].IsChecked == true;
                        _s.SdrMoreDevice[i] = Math.Max(0, _moreDevice[i].SelectedIndex);
                        _s.SdrMoreIndex[i] = Math.Max(0, _moreWhich[i].SelectedIndex);
                        _s.SdrMoreReceivers[i] = _moreRx[i].SelectedIndex + 1;
                        if (_moreOn[i].IsChecked == true) _s.SdrMoreGain[i] = gains[i];
                    }
                    _s.SdrDeviceIndex = Math.Max(0, _sdrWhich.SelectedIndex);
                    _s.SdrReceivers = _sdrReceivers.SelectedIndex + 1;
                }
                _s.SdrRollOff = _sdrRollOff.SelectedIndex;
                _s.SdrFolder = (_sdrFolder.Text ?? "").Trim();
            }
            for (int i = 0; i < LinuxSettings.MaxReceivers; i++)
            {
                System.Net.IPAddress uip;
                int uport;
                string h = (_udpHost[i].Text ?? "").Trim();
                if (!System.Net.IPAddress.TryParse(h, out uip) || uip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                { _error.Text = "Stream output RX " + (char)('A' + i) + ": enter an IPv4 address, e.g. 127.0.0.1."; _udpHost[i].Focus(); return false; }
                if (!int.TryParse(_udpPort[i].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uport) || uport < 1024 || uport > 65535)
                { _error.Text = "Stream output RX " + (char)('A' + i) + ": port 1024-65535, e.g. " + (5000 + i) + "."; _udpPort[i].Focus(); return false; }
                _s.UdpOutHost[i] = h;
                _s.UdpOutPort[i] = uport;
            }
            _s.CheckUpdates = _checkUpdates.IsChecked == true;
            _s.ReceiverType = _type.SelectedIndex;
            _s.StreamWindows = _streamWindows.SelectedIndex == 0 ? 1 : _streamWindows.SelectedIndex == 1 ? 2 : _streamWindows.SelectedIndex == 3 ? 8 : 4;
            if (_type.SelectedIndex == 0)
            {
                _s.ThirdUnitKind = thirdKind;
                _s.ThirdUnitHost = thirdHost;
                _s.ThirdUnitBasePort = thirdPort;
                _s.ThirdUnitSdrReceivers = _thirdSdrRx.SelectedIndex + 1;
            }
            _s.StreamExtraWindows = Math.Max(0, _streamExtra.SelectedIndex);
            int buffer;
            if (int.TryParse(_streamBuffer.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out buffer))
                _s.StreamCachingMs = Math.Max(200, Math.Min(20000, buffer));
            _s.StreamAutoReconnect = _streamReconnect.IsChecked == true;
            _s.CombinedNetType = _combinedNet.SelectedIndex == 1 ? 2 : _combinedNet.SelectedIndex == 2 ? 1 : 0;
            _s.UsbInterface = _usbInterface.SelectedIndex;
            _s.UsbUseDefaults = _useDefaults.IsChecked == true;
            _s.UsbDefaultSymbolRate = ReceiverPanel.SymbolRates[Math.Max(0, _defaultSr.SelectedIndex)];
            _s.UsbDefaultRfInput = Math.Max(0, _defaultRf.SelectedIndex);
            _s.UsbDefaultLnbVolts = new[] { Volts(_defaultLnbA), Volts(_defaultLnbB) };
            _s.SecondPicoTuner = dual;
            _s.SecondHost = host2;
            _s.SecondBasePort = port2;
            _s.AutoMoveSecondBasePort = _autoMove.IsChecked == true;
            _s.Host = (_host.Text ?? "").Trim();
            _s.AutoDiscover = _discover.IsChecked == true;
            _s.BasePort = port;
            _s.Receivers = _receivers.SelectedIndex == 0 ? 1 : 2;
            _s.LocalIp = ((usesWinterHill ? _whLocalIp.Text : _localIp.Text) ?? "").Trim();
            _s.Player = _player.SelectedIndex == 1 ? "MPV" : _player.SelectedIndex == 2 ? "FFmpeg" : "VLC";
            _s.RememberMute = _rememberMute.IsChecked == true;
            _s.ShowFullScreenBar = _fsBar.IsChecked == true;
            _s.SoftwareRendering = _softDraw.IsChecked == true;
            _s.AutoConnect = _autoConnect.IsChecked == true;
            _s.MediaPath = (_media.Text ?? "").Trim();
            return true;
        }
    }
}
