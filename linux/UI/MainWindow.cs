using System.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenTuner.Linux.Core;
using OpenTuner.Linux.Player;
using Serilog;

namespace OpenTuner.Linux.UI
{
    public sealed class MainWindow : Window
    {
        private readonly LinuxSettings _settings;
        private readonly PicoTunerIp _pico = new PicoTunerIp();
        private readonly OpenTuner.Linux.Core.Usb.MinitiounerUsb _usb = new OpenTuner.Linux.Core.Usb.MinitiounerUsb();
        // A second USB receiver for RX C / D (USB + USB): never takes the device the first has.
        private readonly OpenTuner.Linux.Core.Usb.MinitiounerUsb _usb2 = new OpenTuner.Linux.Core.Usb.MinitiounerUsb(1);
        private IReceiverSource _active;

        /// <summary>The connected back end, or the one CONNECT will start (IP or MiniTiouner USB).</summary>
        // USB (RX A/B) + network receiver (RX C/D) at once.
        private readonly CombinedSource _combined;
        private readonly NetworkStreamSource _net = new NetworkStreamSource();
        /// <summary>SDR receiver type: the virtual Winter Hill this PC runs.</summary>
        private readonly SdrService _sdr = new SdrService();
        /// <summary>SDR 2-4 (the SDR receiver type with more SDRs): each its own script and unit.</summary>
        private readonly List<SdrService> _moreSdr = new List<SdrService>();

        private void StopMoreSdrs()
        {
            var all = _moreSdr.ToArray();
            _moreSdr.Clear();
            System.Threading.Tasks.Parallel.ForEach(all, m => { try { m.Stop(); } catch { } });
        }
        /// <summary>Stream output: each receiver's TS by UDP (the UDP button).</summary>
        private readonly UdpTsOutput[] _udpOut = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(i => new UdpTsOutput()).ToArray();
        private IReceiverSource Current => _active ?? (_settings.StreamMode ? _net : _settings.CombinedMode ? _combined : _settings.UsbMode ? (IReceiverSource)_usb : _pico);
        private readonly ReceiverPanel[] _panels = new ReceiverPanel[LinuxSettings.MaxReceivers];
        private readonly IVideoPlayer[] _players = new IVideoPlayer[LinuxSettings.MaxReceivers];
        private readonly QuickTuneView _spectrum = new QuickTuneView();
        private readonly Border _spectrumCard, _topBar, _statusBar;
        private readonly Grid _receiversGrid;
        private readonly Button _connect;
        private readonly ComboBox _lnbA, _lnbB, _lnbC, _lnbD;
        private TextBlock _specTitle;
        private readonly AutoScan _scan = new AutoScan();
        private readonly ReceiverStatus[] _lastStatus = new ReceiverStatus[LinuxSettings.MaxReceivers];
        private readonly CheckBox[] _scanChecks = new CheckBox[LinuxSettings.MaxReceivers], _rotateChecks = new CheckBox[LinuxSettings.MaxReceivers];
        private readonly TextBlock[] _scanStatus = new TextBlock[LinuxSettings.MaxReceivers];
        private readonly Control[] _scanRow = new Control[LinuxSettings.MaxReceivers];
        private bool _syncingScan;
        private readonly TextBlock _hw, _statusText;
        // SPECTRUM: a button, green when the spectrum is open, red when closed (as on Windows).
        private readonly Button _spectrumButton;
        private static readonly Color SpectrumOn = Color.FromRgb(17, 91, 59), SpectrumOff = Color.FromRgb(112, 30, 38);
        private readonly DispatcherTimer _timer, _tsTimer;
        private readonly bool _demo;
        private int _fullScreenRx = -1;
        private X11Keys _x11Keys;
        private DispatcherTimer _fullScreenKeyTimer;
        private bool _exitKeyWasDown;
        /// <summary>Full screen quad turned into a normal, resizable window by W (still video only).</summary>
        private bool _quadWindowed;
        private string _titleBeforeQuadWindow;

        /// <summary>
        /// W in full screen quad: the four videos in a normal, resizable window, and back to full
        /// screen. Esc leaves (the usual layout comes back); F11 or W goes full screen again.
        /// </summary>
        private void ToggleQuadWindowed()
        {
            if (_fullScreenRx != AllWindows) return;
            _quadWindowed = !_quadWindowed;
            if (_quadWindowed)
            {
                _fullScreenKeyTimer?.Stop();
                for (int i = 0; i < _settings.ScreenWindows; i++) _panels[i].ShowExitStripFor5s(false);
                _titleBeforeQuadWindow = Title;
                Title = "DATV-OT - all receivers   (W or F11 full screen, Esc back)";
                WindowState = WindowState.Normal;
                Log.Information("Full screen quad -> window");
            }
            else
            {
                if (_titleBeforeQuadWindow != null) Title = _titleBeforeQuadWindow;
                WindowState = WindowState.FullScreen;
                for (int i = 0; i < _settings.ScreenWindows; i++) _panels[i].ShowExitStripFor5s(_settings.ShowFullScreenBar);
                Log.Information("Quad window -> full screen");
                StartFullScreenKeyWatch();
            }
            Activate();
            Focus();
        }

        /// <summary>
        /// In full screen, watch the keyboard state directly: the video window
        /// can take the key events, so Esc / F11 would otherwise never arrive.
        /// Waits for the key to be released first, so the F11 that entered full
        /// screen does not immediately leave it.
        /// </summary>
        private void StartFullScreenKeyWatch()
        {
            if (_x11Keys == null) _x11Keys = new X11Keys();
            if (!_x11Keys.Available) return;
            _exitKeyWasDown = true;
            if (_fullScreenKeyTimer == null)
            {
                _fullScreenKeyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                _fullScreenKeyTimer.Tick += (s, e) =>
                {
                    if (_fullScreenRx < 0 || _quadWindowed) { _fullScreenKeyTimer.Stop(); return; }
                    bool down = _x11Keys.ExitKeyDown();
                    if (down && !_exitKeyWasDown)
                    {
                        Log.Information("Esc/F11 seen by keyboard polling: leaving full screen");
                        ExitFullScreen();
                    }
                    _exitKeyWasDown = down;
                };
            }
            _fullScreenKeyTimer.Start();
        }
        private StackPanel _topLeft, _topRight;
        private Button _help;
        private int _topStage = -1;

        /// <summary>
        /// The top bar on one line, as Windows: step down until it fits. 1 hide the HW label;
        /// 2 short LNB labels ("1A: 18 V"); 3 short button labels, ♥ for DONATE; 4 hide the
        /// DATV-OT name, narrower LNB boxes, "?" for HELP, tighter buttons.
        /// </summary>
        private void ApplyTopStage(int stage, bool fourLnbs, bool narrowPanels)
        {
            _hw.IsVisible = stage < 1;
            bool compact = fourLnbs && stage >= 2;
            if (compact != _lnbCompact) { _lnbCompact = compact; LabelLnbs(fourLnbs); }
            _lnbA.Width = _lnbB.Width = _lnbC.Width = _lnbD.Width =
                fourLnbs ? (compact ? (stage >= 4 ? 100 : 118) : 172) : stage >= 4 ? 124 : stage >= 2 ? 136 : 150;
            bool shortLabels = stage >= 3;
            _snapshotsButton.Content = shortLabels ? "SNAPS" : "SNAPSHOTS";
            _chatButton.Content = shortLabels ? "CHAT" : "BATC CHAT";
            if (_quadButton != null) _quadButton.Content = shortLabels ? "FULL" : "FULL SCREEN";
            _donate.Content = shortLabels ? "♥" : "♥ DONATE";
            _brand.IsVisible = stage < 4;
            _help.Content = stage >= 4 ? "?" : "HELP";
            double minW = stage >= 4 ? 44 : stage >= 3 ? 70 : 90;
            var pad = stage >= 4 ? new Thickness(8, 0) : new Thickness(14, 0);
            foreach (var c in _topLeft.Children.Concat(_topRight.Children))
            {
                var b = c as Button;
                if (b == null || b == _connect) continue;
                b.MinWidth = minW;
                b.Padding = pad;
            }
            _topLeft.Spacing = stage >= 4 ? 4 : 6;
            _connect.MinWidth = stage >= 4 ? 120 : 150;
        }
        private Button _settingsButton, _snapshotsButton, _chatButton;
        private ChatWindow _chat;
        private Button _donate, _update;
        private Updater.Available _available;
        private DispatcherTimer _updateTimer;
        public const string DonateUrl = "https://ko-fi.com/m0cke";
        private TextBlock _brand;

        /// <summary>
        /// Narrow windows (small screens, high scaling): hide the hardware
        /// label, shorten labels and narrow the LNB boxes so nothing hides
        /// behind HELP / CONNECT; compact receiver headers.
        /// </summary>
        private void FitToWidth(double width)
        {
            if (_brand == null) return;   // still building the window
            bool narrow = width < 1350, tight = width < 1150;
            _spectrumButton.Content = "SPECTRUM";
            bool four = _settings.ScreenWindows == 4;
            bool fourLnbs = _settings.DualPico || _settings.CombinedMode;   // a BATC WinterHill has 4 receivers but 2 LNB supplies
            // The first stage that fits: measured, not guessed from the width.
            double room = width - 20 - 24 - 8;     // card margins and padding
            int chosen = 4;
            for (int stage = 0; stage <= 4; stage++)
            {
                ApplyTopStage(stage, fourLnbs, narrow);
                var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
                _topLeft.Measure(inf); _topRight.Measure(inf);
                if (_topLeft.DesiredSize.Width + _topRight.DesiredSize.Width <= room) { chosen = stage; break; }
            }
            if (chosen != _topStage) { _topStage = chosen; Log.Information("Top bar fit: width {Width}, compact stage {Stage}", (int)width, chosen); }
            double panel = width / (four ? 2 : Math.Max(1, _settings.ScreenWindows));
            if (four)
            {
                // Tabs / tune column left of each video; the header shares what is left.
                double side = Math.Max(310, Math.Min(340, panel * 0.36));
                foreach (var p in _panels) p.SetSideWidth(side);
                panel -= side + 10;
            }
            foreach (var p in _panels) p.SetCompact(panel < 700);
        }
        private WindowState _stateBeforeFull;

        public MainWindow() : this(false) { }

        public MainWindow(bool demo)
        {
            _demo = demo;
            _settings = demo ? new LinuxSettings() : LinuxSettings.Load();
            // Each run starts with no streams chosen (favourites and recent stay): cleared at start,
            // so a crash clears them too.
            if (!demo)
            {
                for (int i = 0; i < LinuxSettings.MaxReceivers; i++) { _settings.StreamAssigned[i] = null; _settings.StreamOverride[i] = false; }
                // A saved default setup: start with it (its receiver type, tuning and streams).
                _startup = StartupSetup.Load();
                if (_startup.Saved)
                {
                    _startup.ApplyTo(_settings);
                    _keepStreamOverridesOnce = _settings.StreamOverride.Any(o => o);
                    Log.Information("Default setup: receiver type {Type}, connect {Connect}, streams {Streams}", _startup.ReceiverType, _startup.Connect,
                        string.Join(",", Enumerable.Range(0, LinuxSettings.MaxReceivers).Where(i => _settings.StreamAssigned[i] != null).Select(i => "RX " + (char)('A' + i))));
                }
            }
            Title = "DATV-OT " + Program.Version + " - Linux";
            Icon = LTheme.AppIcon();
            Background = LTheme.B(LTheme.Bg);
            Width = _settings.WindowWidth;
            Height = _settings.WindowHeight;
            MinWidth = 900;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            // The saved / default size can be larger than a small screen, which
            // put the title bar off the top edge: fit to the screen on open.
            Opened += (s, e) => FitToScreen();
            Opened += (s, e) => StartUpdateChecks();

            // ---- top bar
            var brand = new TextBlock { Text = "DATV-OT", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 18, 0) };
            ToolTip.SetTip(brand, "DATV-OT " + Program.Version + " by M0CKE, based on OpenTuner by ZR6TG\n" +
                "SDR receiver's DVB-S2 decoder: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev\n" +
                "OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md (via HB9IIU's SDR-Tiouner)");
            var settingsButton = TopButton("SETTINGS");
            settingsButton.Click += async (s, e) =>
            {
                var w = new SettingsWindow(_settings, _pico);
                w.UpdateFound = ShowUpdate;
                if (await w.ShowDialog<bool>(this)) ApplySettingsChange();
            };
            _chatButton = TopButton("BATC CHAT");
            _chatButton.Click += (s, e) => OpenChat();
            ToolTip.SetTip(_chatButton, "BATC Chat (key: C)");
            var snapshotsButton = TopButton("SNAPSHOTS");
            snapshotsButton.Click += (s, e) => OpenFolder(SnapshotFolder);
            _spectrumButton = TopButton("SPECTRUM");
            _spectrumButton.Foreground = LTheme.B(Colors.White);
            ToolTip.SetTip(_spectrumButton, "Show or hide the BATC wideband QO-100 spectrum (key: Q)");
            _spectrumButton.Click += (s, e) => ShowSpectrum(!_settings.ShowSpectrum);
            _hw = new TextBlock { FontSize = 12.5, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0), Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(_hw, "Click to switch receiver type (PicoTuner, WinterHill, USB, SDR): each keeps its own address");
            _hw.PointerPressed += (s, e) => ShowReceiverTypeMenu();
            _lnbA = LnbCombo("LNB A"); _lnbB = LnbCombo("LNB B");
            _lnbA.SelectedIndex = LnbIndex(_settings.LnbVoltage[0]);
            _lnbB.SelectedIndex = LnbIndex(_settings.LnbVoltage[1]);
            _lnbA.SelectionChanged += (s, e) => SetLnb(0, _lnbA.SelectedIndex);
            _lnbB.SelectionChanged += (s, e) => SetLnb(1, _lnbB.SelectedIndex);
            // Second PicoTuner: its inputs A/B are LNB C/D here.
            _lnbC = LnbCombo("LNB C"); _lnbD = LnbCombo("LNB D");
            _lnbC.SelectedIndex = LnbIndex(_settings.LnbVoltage[2]);
            _lnbD.SelectedIndex = LnbIndex(_settings.LnbVoltage[3]);
            _lnbC.SelectionChanged += (s, e) => SetLnb(2, _lnbC.SelectedIndex);
            _lnbD.SelectionChanged += (s, e) => SetLnb(3, _lnbD.SelectedIndex);
            // Newer build on GitHub (hidden until one is found).
            _update = LTheme.Button("UPDATE", true);
            _update.Height = 32; _update.MinWidth = 90; _update.FontSize = 12;
            _update.VerticalAlignment = VerticalAlignment.Center;
            _update.Background = LTheme.B(LTheme.Green);
            _update.IsVisible = false;
            _update.Click += async (s, e) => await ApplyUpdate();

            // Support the project (Ko-fi).
            _donate = TopButton("♥ DONATE");
            _donate.Foreground = LTheme.B(Color.FromRgb(255, 120, 130));
            ToolTip.SetTip(_donate, "Support DATV-OT development: ko-fi.com/m0cke");
            _donate.Click += (s, e) => OpenUrl(DonateUrl);
            _streamsButton = TopButton("STREAMS");
            ToolTip.SetTip(_streamsButton, "BATC streams and network streams: choose what each window plays");
            _streamsButton.Click += (s, e) => OpenStreams();
            _quadButton = TopButton("FULL SCREEN");
            ToolTip.SetTip(_quadButton, "Every receiver's video full screen (key: F; Esc or F11 to go back)");
            _quadButton.Click += (s, e) => ToggleFullScreen(AllWindows);
            var help = _help = TopButton("HELP");
            help.Click += (s, e) => OpenManual();
            _connect = LTheme.Button("CONNECT", true);
            _connect.MinWidth = 150; _connect.Height = 34; _connect.FontSize = 13;
            _connect.Click += (s, e) => ToggleConnection();

            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            left.Children.Add(brand);
            left.Children.Add(settingsButton);
            left.Children.Add(snapshotsButton);
            left.Children.Add(_chatButton);
            left.Children.Add(_spectrumButton);
            left.Children.Add(_streamsButton);
            left.Children.Add(_quadButton);
            left.Children.Add(_hw);
            left.Children.Add(_lnbA);
            left.Children.Add(_lnbB);
            left.Children.Add(_lnbC);
            left.Children.Add(_lnbD);
            var right = _topRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            right.Children.Add(_update);
            right.Children.Add(_donate);
            right.Children.Add(help);
            right.Children.Add(_connect);
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 40 };
            top.Children.Add(left);
            Grid.SetColumn(right, 1); top.Children.Add(right);
            _topBar = LTheme.Card(top, new Thickness(12, 6));
            _topBar.Margin = new Thickness(10, 10, 10, 0);

            // ---- spectrum
            _spectrum.Height = 150;
            _spectrum.SignalPicked += (rx, khz, sr) => TuneFromSpectrum(rx, khz, sr);
            _specTitle = new TextBlock { Text = "BATC WIDEBAND QUICK TUNE", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
            // QO-100 | SDR: which spectrum the strip shows (the switch is there with the SDR receiver type).
            _specQo = LTheme.Button("QO-100"); _specSdr = LTheme.Button("SDR");
            foreach (var b in new[] { _specQo, _specSdr }) { b.FontSize = 10.5; b.Padding = new Thickness(8, 1); b.Height = 22; b.MinWidth = 54; }
            ToolTip.SetTip(_specQo, "BATC's QO-100 wideband spectrum (10490.5-10499.5 MHz)");
            ToolTip.SetTip(_specSdr, "The SDR's own spectrum: what it receives, wherever it is tuned (also away from QO-100)");
            _specQo.Click += (o, e) => SetSpectrumSource(false);
            _specSdr.Click += (o, e) => SetSpectrumSource(true);
            _specSwitch = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 4) };
            // The SDR's learned LNB error (from the QO-100 beacon or a lock) and RESET to forget it.
            _lnbText = new TextBlock { FontSize = 11, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            ToolTip.SetTip(_lnbText, "The LNB's frequency error the SDR has found (from the QO-100 beacon, or a station it locked to): it tunes and draws its spectrum with it");
            _lnbReset = LTheme.Button("RESET");
            _lnbReset.FontSize = 10.5; _lnbReset.Padding = new Thickness(8, 1); _lnbReset.Height = 22; _lnbReset.MinWidth = 0;
            ToolTip.SetTip(_lnbReset, "Forget the LNB error: the SDR measures it again from the QO-100 beacon");
            _lnbReset.Click += (o, e) => { _sdr.ResetLnb(_settings); _statusText.Text = "SDR: LNB error reset, measuring it again from the beacon"; };
            _specSwitch.Children.Add(_lnbText); _specSwitch.Children.Add(_lnbReset);
            _specSwitch.Children.Add(_specQo); _specSwitch.Children.Add(_specSdr);
            // SDR 2-4: a spectrum button each (shown when they are set up).
            for (int i = 0; i < _specMore.Length; i++)
            {
                int unit = i + 1;
                var b = LTheme.Button("SDR " + (i + 2));
                b.FontSize = 10.5; b.Padding = new Thickness(8, 1); b.Height = 22; b.MinWidth = 54; b.IsVisible = false;
                ToolTip.SetTip(b, "The spectrum of SDR " + (i + 2) + " on this PC (click a signal to tune a receiver to it)");
                b.Click += (o, e) => SetSpectrumSource(true, unit);
                _specMore[i] = b;
                _specSwitch.Children.Add(b);
            }
            // HEARD: Last heard and MER history (after DH1RK's OpenReceiver), always shown.
            var heard = LTheme.Button("HEARD");
            heard.FontSize = 10.5; heard.Padding = new Thickness(8, 1); heard.Height = 22; heard.MinWidth = 54;
            ToolTip.SetTip(heard, "Last heard: the stations received, and each receiver's MER over the last 10 minutes");
            heard.Click += (o, e) => LastHeardWindow.ShowFor(this);
            var specRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 4) };
            _specSwitch.Margin = new Thickness(0);
            specRight.Children.Add(heard); specRight.Children.Add(_specSwitch);
            var specTitle = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            specTitle.Children.Add(_specTitle);
            Grid.SetColumnSpan(_specTitle, 2);
            Grid.SetColumn(specRight, 1);
            specTitle.Children.Add(specRight);
            var specStack = new DockPanel();
            DockPanel.SetDock(specTitle, Dock.Top);
            specStack.Children.Add(specTitle);
            var scanStrip = BuildScanStrip();
            DockPanel.SetDock(scanStrip, Dock.Right);
            specStack.Children.Add(scanStrip);
            specStack.Children.Add(_spectrum);
            _scan.TuneRequested += (rx, khz, sr) => TuneFromSpectrum(rx, khz, sr);
            _scan.StateChanged += (rx, state) =>
            {
                _scanStatus[rx].Text = state;
                _scanStatus[rx].Foreground = LTheme.B(state == "OFF" ? LTheme.Muted : state == "LOCKED" || state.StartsWith("ROTATE ", StringComparison.Ordinal) ? LTheme.Green : LTheme.Accent);
                _syncingScan = true;
                _scanChecks[rx].IsChecked = _scan.Enabled[rx];
                _rotateChecks[rx].IsChecked = _scan.Rotate[rx];
                _syncingScan = false;
                PaintStripButtons(rx);
            };
            // 5-8 receivers: SPECTRUM | SIGNAL | INFO above the spectrum (as the Windows 2.0.0);
            // SIGNAL and INFO show the receiver whose tile header was clicked, its callsign large.
            _topTabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 0, 6), IsVisible = false };
            string[] pages = { "SPECTRUM", "SIGNAL", "INFO" };
            for (int i = 0; i < 3; i++)
            {
                int page = i;
                var b = _topTabButtons[i] = LTheme.Button(pages[i]);
                b.FontSize = 11; b.Padding = new Thickness(12, 2); b.Height = 26; b.MinWidth = 84;
                b.Click += (o, e) => ShowTopPage(page);
                _topTabs.Children.Add(b);
            }
            ToolTip.SetTip(_topTabButtons[1], "Tuner Data and the signal meters of the receiver picked (click a tile's header)");
            ToolTip.SetTip(_topTabButtons[2], "Current, TS Info, PIDs and the tune box of the receiver picked (click a tile's header)");
            // AUDIO FOLLOWS (latch): picking a receiver by its header gives it the sound, the rest mute.
            _audioFollow = LTheme.Button("AUDIO FOLLOWS");
            _audioFollow.FontSize = 11; _audioFollow.Padding = new Thickness(10, 2); _audioFollow.Height = 26;
            _audioFollow.Margin = new Thickness(8, 0, 0, 0);
            ToolTip.SetTip(_audioFollow, "On: clicking a receiver's header gives it the sound and mutes the others");
            _audioFollow.Click += (o, e) =>
            {
                _settings.AudioFollowsPick = !_settings.AudioFollowsPick;
                PaintAudioFollow();
                if (_settings.AudioFollowsPick && Tiles) GiveSoundTo(_detailsRx);
            };
            _topTabs.Children.Add(_audioFollow);
            PaintAudioFollow();
            _topCallsign = new TextBlock { FontSize = 22, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            _topTabs.Children.Add(_topCallsign);
            _specStack = specStack;
            _detailsHost = new Border { IsVisible = false, Height = 196 };
            var topStack = new DockPanel();
            DockPanel.SetDock(_topTabs, Dock.Top);
            topStack.Children.Add(_topTabs);
            var topPages = new Grid();               // SPECTRUM or SIGNAL / INFO, full width
            topPages.Children.Add(_detailsHost);
            topPages.Children.Add(specStack);
            topStack.Children.Add(topPages);
            _spectrumCard = LTheme.Card(topStack, new Thickness(10, 6, 10, 8));
            _spectrumCard.Margin = new Thickness(10, 10, 10, 0);

            // ---- receivers
            _receiversGrid = new Grid { Margin = new Thickness(10, 10, 10, 0) };
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                var p = new ReceiverPanel(rx);
                _panels[rx] = p;
                p.LoadTuning(_settings.FrequencyKHz[rx], _settings.SymbolRate[rx], _settings.OffsetKHz[rx], _settings.RfPort[rx]);
                p.SetVolume(_settings.Volume[rx]);
                p.SetMuted(_settings.RememberMute && _settings.Muted[rx], false);
                p.TuneRequested += (r, khz, sr) => { _channelScan.Stop(r, "TUNE"); Tune(r, khz, sr); };
                p.ScanClicked += r => ToggleChannelScan(r);
                p.ScanListRequested += r => EditScanList(r);
                p.VolumeChanged += (r, v) => { _settings.Volume[r] = v; _players[r]?.SetVolume(v); };
                p.MuteChanged += (r, m) => { _settings.Muted[r] = m; _players[r]?.SetMute(m); };
                p.SnapshotRequested += r => Snapshot(r);
                p.UdpRequested += r => ToggleUdp(r);
                p.StopStreamRequested += r => { StopStreamIn(r); _streams?.Refresh(); };
                p.FullScreenRequested += r => ToggleFullScreen(r);
                p.PopOutRequested += r => PopOut(r);
                p.RecordRequested += r => ToggleRecord(r);
                p.SetInfoHidden(_settings.InfoHidden[rx]);
                p.InfoToggled += (r, hidden) => { _settings.InfoHidden[r] = hidden; try { _settings.Save(); } catch { } };
                p.HistoryRequested += r => LastHeardWindow.ShowFor(this);
                p.ExitFullScreenRequested += r => ExitFullScreen();
                p.RfPortChanged += (r, port) => _settings.RfPort[r] = port;
                p.OffsetChanged += (r, lo) => _settings.OffsetKHz[r] = lo;
                p.TileSelected += r => SelectTile(r);
                p.WindowMenuRequested += (r, anchor) => ShowWindowMenu(r, anchor);
                p.StreamsRequested += r => OpenStreams(r);
            }

            // ---- status bar
            _statusText = new TextBlock { FontSize = 12, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center };
            _statusBar = LTheme.Card(_statusText, new Thickness(12, 6));
            _statusBar.Margin = new Thickness(10, 10, 10, 10);

            var root = new DockPanel();
            DockPanel.SetDock(_topBar, Dock.Top);
            DockPanel.SetDock(_spectrumCard, Dock.Top);
            DockPanel.SetDock(_statusBar, Dock.Bottom);
            root.Children.Add(_topBar);
            root.Children.Add(_spectrumCard);
            root.Children.Add(_statusBar);
            root.Children.Add(_receiversGrid);
            Content = root;

            DetectUsbReceivers();
            LayoutReceivers();
            ShowSpectrum(_settings.ShowSpectrum);
            CreatePlayers();
            _topLeft = left;
            _settingsButton = settingsButton;
            _snapshotsButton = snapshotsButton;
            _brand = brand;
            SizeChanged += (s, e) => FitToWidth(e.NewSize.Width);
            // Catch Esc / F11 before any control handles them (tunnel), even in full screen.
            AddHandler(KeyDownEvent, OnWindowKey, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);

            // ---- receiver events (background threads -> UI thread)
            _usb2.Exclude = () => _usb.ClaimedPaths;
            _combined = new CombinedSource(_usb, _pico, _usb2);
            // Every receiver's TS passes a pipe: the UDP stream output copies it from there.
            foreach (var src in new IReceiverSource[] { _pico, _usb, _usb2, _net })
                foreach (var pipe in src.Pipes) pipe.Tap = OnTsTap;
            _net.Bind(_settings);
            foreach (IReceiverSource source in new IReceiverSource[] { _pico, _usb, _combined, _net })
            {
                var src = source;
                src.StatusChanged += (rx, st) => Dispatcher.UIThread.Post(() => { if (Routes(src, rx)) OnStatus(rx, st); });
                src.LockChanged += (rx, locked) => Dispatcher.UIThread.Post(() => { if (Routes(src, rx)) OnLock(rx, locked); });
            }
            _usb.Bind(_settings);
            _sdr.Line += line =>
            {
                // What the SDR is doing, in the status bar: stations found, pictures, problems.
                string l = System.Text.RegularExpressions.Regex.Replace(line, @"^\d\d:\d\d:\d\d ", "");
                string low = l.ToLowerInvariant();
                if (!(low.Contains("found") || low.Contains("picture") || low.Contains("lnb error") || low.Contains("overflow") ||
                      low.Contains("dropped") || low.Contains("error") || low.Contains("could not") || low.Contains("ended") ||
                      low.Contains("not found") || low.Contains("stopped") || low.Contains("outside") ||
                      low.Contains("overloaded") || low.Contains("level ok"))) return;
                if (low.Contains(" debug:")) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_settings.SdrMode && !_settings.ThirdUnitSdr) return;
                    _statusText.Text = "SDR: " + l;
                    if (low.Contains("ended") || low.Contains("overloaded") || low.Contains("level ok")) UpdateHardwareLabel();
                });
            };
            _pico.HostLearned += (unit, ip) => Dispatcher.UIThread.Post(() =>
            {
                if (PicoTunerIp.IsThird(_settings, unit)) { if (_settings.ThirdUnitKind == 1) _settings.ThirdUnitHost = ip; }
                else if (unit == 1) _settings.SecondHost = ip;
                else if (_settings.SdrMode) { }
                else if (_settings.UsesWinterHill) _settings.WinterHillHost = ip;
                else _settings.Host = ip;
                UpdateHardwareLabel();
            });

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (s, e) => RefreshConnectionState();
            _channelScan.TuneRequested += (rx, ch) => ScanTuneTo(rx, ch);
            _channelScan.StateChanged += (rx, state) => { if (rx < _panels.Length && _panels[rx] != null) _panels[rx].SetScanState(state); };
            _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _scanTimer.Tick += (s, e) => ChannelScanTick();
            _scanTimer.Start();
            _tsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tsTimer.Tick += (s, e) =>
            {
                ScanTick();
                ShowSdrState();
                ShowRecording();
                for (int rx = 0; rx < _settings.ScreenWindows; rx++)
                {
                    var statsSource = _settings.IsStreamWindow(rx) ? _net : Current;
                    if (rx >= statsSource.Stats.Length) continue;
                    // A URL stream bypasses the TS counters: the player says what comes in.
                    StreamStats ss = _settings.IsStreamWindow(rx) ? (_players[rx] as IStreamStatsSource)?.StreamStats() : null;
                    if (ss != null) statsSource.Stats[rx].AddBytes((long)ss.InputBytesPerSec);
                    _panels[rx].ShowStreamStats(_settings.IsStreamWindow(rx) ? (ss ?? new StreamStats()) : null);
                    statsSource.Stats[rx].Tick();
                    _panels[rx].ShowTsStats(statsSource.Stats[rx]);
                    string size = "", audio = "";
                    _players[rx]?.MediaInfo(out size, out audio);
                    _panels[rx].ShowMediaInfo(size, audio);
                    // Network streams: picture up = playing; stream ended = reconnect later.
                    if (_active != null && _settings.IsStreamWindow(rx) && _players[rx] != null)
                    {
                        if (_players[rx].StreamEnded) _net.Ended(rx);
                        else if (size.Length > 0) _net.MarkPlaying(rx, _players[rx].VideoCodecName, size, audio);
                    }
                }
            };

            if (!_demo)
            {
                _pico.StartDiscovery();
                _timer.Start();
                _tsTimer.Start();
                if (_settings.AutoConnect || (_startup != null && _startup.Saved && _startup.Connect))
                    Dispatcher.UIThread.Post(ToggleConnection, DispatcherPriority.Background);
            }
            UpdateHardwareLabel();
            RefreshConnectionState();
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++) _panels[rx].ShowStatus(new ReceiverStatus { FrequencyKHz = _settings.FrequencyKHz[rx] }, false);
            _statusText.Text = "DATV-OT for Linux " + Updater.Version + "  •  Receiver: " + (_settings.CombinedMode ? "MiniTiouner (USB) + " + (_settings.CombinedNetType == 1 ? "second USB device" : (_settings.CombinedNetType == 2 ? "BATC WinterHill" : "PicoTuner") + " (IP)")
                    : _settings.UsbMode ? "MiniTiouner (USB)" : _settings.SdrMode ? "SDR (" + SdrService.DeviceNames[Math.Max(0, Math.Min(4, _settings.SdrDevice))] + ")"
                    : _settings.WinterHillMode ? "BATC WinterHill (IP, 4 RX)" : "PicoTuner (IP)") + "  •  Player: " + _settings.Player +
                "  •  Log: " + Program.LogFolder;
        }

        // ------------------------------------------------------------------ layout

        private void FitToScreen()
        {
            try
            {
                var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
                if (screen == null) return;
                double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
                var area = screen.WorkingArea;                       // physical pixels
                double maxW = area.Width / scale, maxH = area.Height / scale;
                Log.Information("Screen {Bounds}, working area {Area}, scaling {Scale}, render scaling {Render}, session {Session}",
                    screen.Bounds, area, scale, RenderScaling, Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "?");
                if (Width <= maxW && Height <= maxH) return;
                MinWidth = Math.Min(MinWidth, maxW);
                MinHeight = Math.Min(MinHeight, maxH);
                if (Width > maxW * 0.98 || Height > maxH * 0.98)
                {
                    Width = Math.Min(Width, maxW);
                    Height = Math.Min(Height, maxH);
                    WindowState = WindowState.Maximized;
                }
                Position = new PixelPoint(area.X + (int)Math.Max(0, (area.Width - Width * scale) / 2),
                                          area.Y + (int)Math.Max(0, (area.Height - Height * scale) / 2));
                Log.Information("Window fitted to screen {W}x{H} (scale {Scale})", (int)maxW, (int)maxH, scale);
            }
            catch (Exception ex) { Log.Warning(ex, "Could not fit window to screen"); }
        }

        private Button TopButton(string text)
        {
            var b = LTheme.Button(text);
            b.Height = 32; b.MinWidth = 90; b.FontSize = 12;
            b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }

        private static ComboBox LnbCombo(string name)
        {
            var c = LTheme.Combo();
            c.Width = 150; c.Height = 32; c.FontSize = 12;
            c.Items.Add(name + ": OFF");
            c.Items.Add(name + ": 13 V (V)");
            c.Items.Add(name + ": 18 V (H)");
            return c;
        }

        private bool _relabelling;

        /// <summary>Four receivers: name the inputs per PicoTuner, as Windows (1 LNB A ... 2 LNB B).</summary>
        private bool _lnbCompact;

        private void LabelLnbs(bool four)
        {
            _relabelling = true;
            bool compact = four && _lnbCompact;
            var names = !four ? new[] { "LNB A", "LNB B", "LNB C", "LNB D" }
                : _settings.CombinedMode && _settings.CombinedNetType == 1
                    ? (compact ? new[] { "1A", "1B", "2A", "2B" } : new[] { "USB1 LNB A", "USB1 LNB B", "USB2 LNB A", "USB2 LNB B" })
                : _settings.CombinedMode ? (compact ? new[] { "USB A", "USB B", "NET A", "NET B" } : new[] { "USB LNB A", "USB LNB B", "NET LNB A", "NET LNB B" })
                : compact ? new[] { "1A", "1B", "2A", "2B" } : new[] { "1 LNB A", "1 LNB B", "2 LNB A", "2 LNB B" };
            var combos = new[] { _lnbA, _lnbB, _lnbC, _lnbD };
            string[] suffix = compact ? new[] { ": OFF", ": 13 V", ": 18 V" } : new[] { ": OFF", ": 13 V (V)", ": 18 V (H)" };
            for (int i = 0; i < 4; i++)
            {
                int sel = combos[i].SelectedIndex;
                combos[i].Items.Clear();
                foreach (var s in suffix) combos[i].Items.Add(names[i] + s);
                combos[i].SelectedIndex = sel;
            }
            _relabelling = false;
        }

        // AUTO SCAN (OFF, ALL, WIDE, NARROW) and ROTATE (OFF, 30s, 60s, 120s) as buttons, a colour per state (as Windows).
        private readonly Button[] _scanBtn = new Button[LinuxSettings.MaxReceivers], _rotateBtn = new Button[LinuxSettings.MaxReceivers];
        private static readonly int[] RotateSteps = { 0, 30, 60, 120 };
        private static readonly Color StateOff = Color.FromRgb(19, 40, 62);

        private static Color ScanColour(int state) => state switch
        {
            1 => Color.FromRgb(30, 136, 229), 2 => Color.FromRgb(126, 87, 194), 3 => Color.FromRgb(0, 150, 136), _ => StateOff
        };

        private static Color RotateColour(int seconds) => seconds switch
        {
            30 => Color.FromRgb(200, 120, 20), 60 => Color.FromRgb(230, 81, 0), 120 => Color.FromRgb(173, 20, 87), _ => StateOff
        };

        private void PaintStripButtons(int rx)
        {
            if (_scanBtn[rx] == null) return;
            bool on = _scan.Enabled[rx];
            int band = _settings.AutoScanBand[rx];
            _scanBtn[rx].Content = on ? AutoScan.BandNames[band] : "OFF";
            var sc = ScanColour(on ? 1 + band : 0);
            LTheme.Paint(_scanBtn[rx], sc, on ? sc : LTheme.Border);
            bool rot = on && _scan.Rotate[rx];
            int secs = rot ? _settings.RotateSeconds[rx] : 0;
            _rotateBtn[rx].Content = rot ? secs + "s" : "OFF";
            var rc = RotateColour(secs);
            LTheme.Paint(_rotateBtn[rx], rc, rot ? rc : LTheme.Border);
        }

        private Button StripButton(string tip)
        {
            var b = LTheme.Button("OFF");
            b.FontSize = 9.5; b.Padding = new Thickness(2, 0); b.Height = 18; b.MinWidth = 0; b.Width = 64;
            b.HorizontalAlignment = HorizontalAlignment.Center; b.VerticalAlignment = VerticalAlignment.Center;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Foreground = LTheme.B(Colors.White);
            ToolTip.SetTip(b, tip);
            return b;
        }

        /// <summary>RX | AUTO SCAN | ROTATE | STATUS, right of the spectrum (as Windows).</summary>
        private Control BuildScanStrip()
        {
            var g = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("64,74,74,*"),
                RowDefinitions = new RowDefinitions("20,24,24,24,24,24,24,24,24"),
                Width = 400, Margin = new Thickness(14, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top
            };
            string[] heads = { "", "AUTO SCAN", "ROTATE", "STATUS" };
            _scan.Band = _settings.AutoScanBand;
            _scan.RotateSeconds = _settings.RotateSeconds;
            for (int c = 1; c < 4; c++)
            {
                var h = LTheme.Label(heads[c], 10, true, LTheme.Muted);
                h.HorizontalAlignment = HorizontalAlignment.Center;
                Grid.SetColumn(h, c); g.Children.Add(h);
            }
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                int r = rx;
                var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                name.Children.Add(new Border { Width = 11, Height = 11, Background = LTheme.B(QuickTuneView.ReceiverColour(rx)) });
                name.Children.Add(LTheme.Label("RX " + (char)('A' + rx), 11.5, true, LTheme.Text));
                _scanChecks[rx] = SmallCheck();
                _rotateChecks[rx] = SmallCheck();
                ToolTip.SetTip(_scanChecks[rx], "RX " + (char)('A' + rx) + ": Auto Scan QO-100 for a free signal");
                ToolTip.SetTip(_rotateChecks[rx], "RX " + (char)('A' + rx) + ": rotate between stations every 30 s");
                _scanChecks[rx].IsCheckedChanged += (s, e) => { if (!_syncingScan) _scan.SetEnabled(r, _scanChecks[r].IsChecked == true); };
                _rotateChecks[rx].IsCheckedChanged += (s, e) => { if (!_syncingScan) _scan.SetRotate(r, _rotateChecks[r].IsChecked == true); };
                _scanStatus[rx] = LTheme.Label("OFF", 10.5, true, LTheme.Muted);
                _scanStatus[rx].HorizontalAlignment = HorizontalAlignment.Center;
                _scanStatus[rx].VerticalAlignment = VerticalAlignment.Center;
                _scanStatus[rx].TextTrimming = TextTrimming.CharacterEllipsis;
                char letter = (char)('A' + rx);
                var scanB = _scanBtn[rx] = StripButton("RX " + letter + " Auto Scan, click: OFF, ALL, WIDE (1 MS and above) or NARROW (500 kS and below)");
                scanB.Click += (s, e) =>
                {
                    int state = _scan.Enabled[r] ? 1 + _settings.AutoScanBand[r] : 0;
                    int next = (state + 1) % 4;
                    if (next == 0) _scan.SetEnabled(r, false);
                    else
                    {
                        _settings.AutoScanBand[r] = next - 1;
                        Log.Information("Auto Scan RX {Rx}: scans for {Band}", letter, AutoScan.BandNames[next - 1]);
                        if (!_scan.Enabled[r]) _scan.SetEnabled(r, true);
                    }
                    _settings.Save();
                    PaintStripButtons(r);
                };
                var rotB = _rotateBtn[rx] = StripButton("RX " + letter + " Rotate, click: OFF, or move to another station every 30, 60 or 120 s (turns Auto Scan on)");
                rotB.Click += (s, e) =>
                {
                    int now = _scan.Enabled[r] && _scan.Rotate[r] ? _settings.RotateSeconds[r] : 0;
                    int next = RotateSteps[(Array.IndexOf(RotateSteps, now) + 1) % RotateSteps.Length];
                    if (next == 0) _scan.SetRotate(r, false);
                    else
                    {
                        _settings.RotateSeconds[r] = next;
                        Log.Information("Rotate RX {Rx}: every {Seconds} s", letter, next);
                        if (!_scan.Rotate[r]) _scan.SetRotate(r, true);
                    }
                    _settings.Save();
                    PaintStripButtons(r);
                };
                var row = new Control[] { name, scanB, rotB, _scanStatus[rx] };
                for (int c = 0; c < 4; c++) { Grid.SetRow(row[c], rx + 1); Grid.SetColumn(row[c], c); g.Children.Add(row[c]); }
                PaintStripButtons(rx);
                _scanRow[rx] = name;
            }
            _scanGrid = g;
            return g;
        }

        private Grid _scanGrid;

        // ---- 5-8 receivers: the top panel's tabs
        private StackPanel _topTabs;
        private readonly Button[] _topTabButtons = new Button[3];
        private TextBlock _topCallsign;
        private Control _specStack;
        private Border _detailsHost;
        private int _topPage, _detailsRx;
        private bool Tiles => _settings.ScreenWindows > 4;

        /// <summary>0 SPECTRUM, 1 SIGNAL (Tuner Data + Signal), 2 INFO (Current + TS Info + PIDs + tune box).</summary>
        private void ShowTopPage(int page)
        {
            if (!Tiles) page = 0;
            _topPage = page;
            for (int i = 0; i < 3; i++)
                LTheme.Paint(_topTabButtons[i], i == page ? LTheme.Accent : LTheme.Surface2, i == page ? LTheme.Accent : LTheme.Border);
            foreach (var p in _panels) p.ReturnDetails();
            _detailsHost.Child = null;
            int rx = Math.Max(0, Math.Min(_settings.ScreenWindows - 1, _detailsRx));
            if (page > 0) _detailsHost.Child = _panels[rx].LendDetails(page);
            _detailsHost.IsVisible = page > 0;
            _specStack.IsVisible = page == 0;
            ShowTopCallsign();
        }

        private Button _audioFollow;

        private void PaintAudioFollow()
        {
            bool on = _settings.AudioFollowsPick;
            LTheme.Paint(_audioFollow, on ? Color.FromRgb(17, 91, 59) : LTheme.Surface2, on ? Color.FromRgb(38, 140, 86) : LTheme.Border);
            _audioFollow.Foreground = on ? Brushes.White : LTheme.B(LTheme.Text);
        }

        /// <summary>The picked receiver gets the sound, the others mute.</summary>
        private void GiveSoundTo(int rx)
        {
            for (int i = 0; i < _settings.ScreenWindows && i < _panels.Length; i++)
                _panels[i].SetMuted(i != rx, true);
            Log.Information("Audio follows the picked receiver: RX {Rx}", (char)('A' + rx));
        }

        private void SelectTile(int rx)
        {
            if (_settings.IsStreamWindow(rx)) _streamRx = rx;
            if (_settings.AudioFollowsPick && Tiles) GiveSoundTo(rx);
            _detailsRx = rx;
            for (int i = 0; i < _panels.Length; i++) _panels[i].SetSelected(Tiles && i == rx);
            ShowTopPage(_topPage);
        }

        /// <summary>The picked receiver's callsign, large and in its colour, so it is clear whose figures these are.</summary>
        private void ShowTopCallsign()
        {
            if (_topCallsign == null) return;
            int rx = _detailsRx;
            var st = rx >= 0 && rx < _lastStatus.Length ? _lastStatus[rx] : null;
            string name = st == null ? "" : st.StreamState != null ? (st.Service ?? "").Trim() : st.Locked ? (st.Service ?? "").Trim() : "";
            _topCallsign.Text = "RX " + (char)('A' + rx) + (name.Length > 0 ? "   " + name : st != null && st.StreamState == null ? "   no lock" : "");
            _topCallsign.Foreground = LTheme.B(QuickTuneView.ReceiverColour(rx));
        }

        /// <summary>Tick box for the 24 px scan rows. The Fluent CheckBox wants 32 px of height,
        /// which clipped the bottom edge, so it is laid out at 28 px and scaled to 75 % (≈15 px box).</summary>
        private static CheckBox SmallCheck() => new CheckBox
        {
            MinHeight = 0, MinWidth = 0, Height = 28, Width = 28, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        private static Control Shrink(Control c) => new LayoutTransformControl
        {
            LayoutTransform = new ScaleTransform(0.75, 0.75), Child = c,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>Only the rows for receivers in use.</summary>
        private void ShowScanRows(int n)
        {
            // Up to 4 rows of 24 px; 5-8 rows of 21 px (the spectrum grows to match).
            double h = n > 4 ? 21 : 24;
            for (int i = 1; i < _scanGrid.RowDefinitions.Count; i++) _scanGrid.RowDefinitions[i].Height = new GridLength(h);
            _spectrum.Height = n > 4 ? 20 + n * h + 2 : 150;
            foreach (Control c in _scanGrid.Children)
            {
                int row = Grid.GetRow(c);
                if (row > 0) c.IsVisible = row <= n;
            }
        }

        private void ScanTick()
        {
            _scan.Band = _settings.AutoScanBand;
            List<ScanSignal> signals;
            bool have = _spectrum.TryGetSignals(out signals);
            var tuned = new long[LinuxSettings.MaxReceivers];
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++) tuned[rx] = _settings.FrequencyKHz[rx];
            _scan.Tick(DateTime.UtcNow, Current.Running && Current.Live, _settings.ActiveReceivers, have ? signals : null, _lastStatus, tuned, _settings.SymbolRate);
        }

        // ------------------------------------------------------------ updates

        private void StartUpdateChecks()
        {
            if (_demo || !_settings.CheckUpdates) return;
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(6);
                if (!_settings.CheckUpdates) return;
                var found = await Updater.CheckAsync();
                if (found != null) ShowUpdate(found);
            };
            _updateTimer.Start();
        }

        private void ShowUpdate(Updater.Available found)
        {
            _available = found;
            _update.IsVisible = true;
            ToolTip.SetTip(_update, found.Title + " is available (you have " + Updater.Version + "). Click to update.");
        }

        private async System.Threading.Tasks.Task ApplyUpdate()
        {
            var found = _available;
            if (found == null) return;
            if (!Updater.Installed)
            {
                // AppImage / tarball: no in-place install, show the release.
                OpenUrl(Updater.ReleasePage);
                return;
            }
            bool go = await Dialogs.Confirm(this, "Update DATV-OT",
                found.Title + " is available.\n\nOpenTuner will download it, close, install the update and open again. Your settings are kept.",
                "UPDATE NOW", "LATER");
            if (!go) return;
            _update.IsEnabled = false;
            try
            {
                var progress = new Progress<int>(p => { _update.Content = p >= 0 ? "DOWNLOADING " + p + "%" : "DOWNLOADING…"; });
                await Updater.DownloadAndStartAsync(found, progress);
                _update.Content = "INSTALLING…";
                Log.Information("Update: closing for the installer");
                Close();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Update failed");
                _update.Content = "UPDATE";
                _update.IsEnabled = true;
                _statusText.Text = "Update failed: " + ex.Message + "  (download it from " + Updater.ReleasePage + ")";
            }
        }

        private ChatWindow Chat()
        {
            if (_chat == null)
                _chat = new ChatWindow(_settings, rx =>
                {
                    var st = rx >= 0 && rx < LinuxSettings.MaxReceivers ? _lastStatus[rx] : null;
                    if (st != null) try { st.TsErrors = rx < Current.Stats.Length ? Current.Stats[rx].Errors : -1; } catch { st.TsErrors = -1; }
                    return st;
                }, () => _settings.ScreenWindows);
            return _chat;
        }

        private void OpenChat()
        {
            var chat = Chat();
            if (_demo) { chat.Demo(); return; }
            chat.Connect();
            chat.Show();
            chat.Activate();
        }

        /// <summary>Screenshots: the chat window with sample lines.</summary>
        public ChatWindow DemoChat() { var c = Chat(); c.Demo(); return c; }

        /// <summary>USB mode: how many receivers the plugged-in board has (sysfs; no permission needed).</summary>
        private void DetectUsbReceivers()
        {
            if (!(_settings.UsbMode || _settings.CombinedMode) || _demo) return;
            string message;
            var found = OpenTuner.Linux.Core.Usb.UsbNimInterface.Detect(_settings.UsbInterface, out message);
            if (found != null) _settings.UsbDetectedReceivers = found.Receivers;
            Log.Information("MiniTiouner USB at start-up: {Message}", message);
        }

        private void ConnectUsb()
        {
            int before = _settings.ScreenWindows;
            if (_settings.UsbUseDefaults)
            {
                _settings.ApplyUsbDefaults();
                for (int rx = 0; rx < 2; rx++)
                    _panels[rx].LoadTuning(_settings.FrequencyKHz[rx], _settings.SymbolRate[rx], _settings.OffsetKHz[rx], _settings.RfPort[rx]);
                _relabelling = true;
                _lnbA.SelectedIndex = LnbIndex(_settings.LnbVoltage[0]);
                _lnbB.SelectedIndex = LnbIndex(_settings.LnbVoltage[1]);
                _relabelling = false;
            }
            try
            {
                _usb.Start(_settings);
                _active = _usb;
                Log.Information("Connected to {Device} on USB ({Count} receiver(s))", _usb.DeviceName, _usb.Receivers);
                _statusText.Text = "Connected to " + _usb.DeviceName + " on USB";
            }
            catch (Exception ex)
            {
                Log.Error(ex, "MiniTiouner USB connect failed");
                _usb.Stop();
                _active = null;
                _statusText.Text = "Could not connect: " + ex.Message;
            }
            if (_settings.ScreenWindows != before)
            {
                LayoutReceivers();
                CreatePlayers();
            }
            UpdateHardwareLabel();
        }

        /// <summary>USB (RX A/B) + network receiver (RX C/D); either side may fail, the other keeps going.</summary>
        private void ConnectCombined()
        {
            if (_settings.UsbUseDefaults)
            {
                _settings.ApplyUsbDefaults();   // RX A / B and LNB A / B only
                for (int rx = 0; rx < 2; rx++)
                    _panels[rx].LoadTuning(_settings.FrequencyKHz[rx], _settings.SymbolRate[rx], _settings.OffsetKHz[rx], _settings.RfPort[rx]);
                _relabelling = true;
                _lnbA.SelectedIndex = LnbIndex(_settings.LnbVoltage[0]);
                _lnbB.SelectedIndex = LnbIndex(_settings.LnbVoltage[1]);
                _relabelling = false;
            }
            try
            {
                _combined.Start(_settings);
                _active = _combined;
                string usb = _combined.UsbRunning ? _usb.DeviceName + " (RX A/B)" : "USB not connected (" + _combined.UsbError + ")";
                string net = _combined.NetRunning
                    ? (_settings.CombinedNetType == 1 ? _usb2.DeviceName : _settings.CombinedNetType == 2 ? "WinterHill" : "PicoTuner") + " (RX C/D)"
                    : (_settings.CombinedNetType == 1 ? "second USB device" : "network receiver") + " not connected (" + _combined.NetError + ")";
                _statusText.Text = "Connected: " + usb + "  +  " + net;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Combined connect failed");
                _combined.Stop();
                _active = null;
                _statusText.Text = "Could not connect: " + ex.Message;
            }
            UpdateHardwareLabel();
        }

        private static int LnbIndex(int volts) { return volts == 13 ? 1 : volts == 18 ? 2 : 0; }

        private void LayoutReceivers()
        {
            _receiversGrid.Children.Clear();
            _receiversGrid.ColumnDefinitions.Clear();
            _receiversGrid.RowDefinitions.Clear();
            foreach (var panel in _panels) { Grid.SetColumn(panel, 0); Grid.SetColumnSpan(panel, 1); Grid.SetRow(panel, 0); Grid.SetRowSpan(panel, 1); }
            int n = _settings.ScreenWindows;
            // 1 or 2 receivers side by side; 4 (two PicoTuners) as a 2 x 2 grid: A B / C D;
            // 5-8 (two PicoTuners and a third unit) as 4 x 2 tiles: A B C D / E F G H.
            int cols = n > 4 ? 4 : n == 4 ? 2 : n, rows = n > 4 ? 2 : n == 4 ? 2 : 1;
            for (int c = 0; c < cols; c++) _receiversGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            for (int r = 0; r < rows; r++) _receiversGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            for (int i = 0; i < n; i++)
            {
                int c = i % cols, r = i / cols;
                var p = _panels[i];
                p.Margin = new Thickness(c == 0 ? 0 : 5, r == 0 ? 0 : 5, c == cols - 1 ? 0 : 5, r == rows - 1 ? 0 : 5);
                Grid.SetColumn(p, c);
                Grid.SetRow(p, r);
                _receiversGrid.Children.Add(p);
                p.SetLayout(n);
                p.SetStreamOnly(_settings.IsStreamWindow(p.Rx));   // a stream: no tuning panel
            }
            int tuners = Math.Min(n, _settings.ActiveReceivers);   // quick tune: receivers only, not stream windows
            _spectrum.Receivers = tuners;
            // Two units (two PicoTuners, or USB + network): four LNB supplies. WinterHill: LNB A / B only.
            _lnbC.IsVisible = _lnbD.IsVisible = _settings.DualPico || _settings.CombinedMode;
            LabelLnbs(_settings.DualPico || _settings.CombinedMode);
            ShowScanRows(tuners);
            _topTabs.IsVisible = n > 4;
            if (_detailsRx >= n) _detailsRx = 0;
            for (int i = 0; i < _panels.Length; i++) _panels[i].SetSelected(n > 4 && i == _detailsRx);
            ShowTopPage(n > 4 ? _topPage : 0);
            ApplySpectrumSource();
            FitToWidth(Bounds.Width > 0 ? Bounds.Width : Width);
        }

        private Button _specQo, _specSdr;
        private readonly Button[] _specMore = new Button[LinuxSettings.MoreSdrs];
        private volatile int _specUnit;
        private StackPanel _specSwitch;
        private TextBlock _lnbText;
        private Button _lnbReset;

        /// <summary>"LNB −260 kHz (beacon)" by the spectrum switch; tiles of SDR receivers warn when this PC drops samples.</summary>
        private void ShowSdrState()
        {
            bool sdr = (_settings.SdrMode || _settings.ThirdUnitSdr) && _sdr.Running;
            double lnb = _sdr.LnbErrorKhz;
            _lnbText.IsVisible = _lnbReset.IsVisible = sdr && !double.IsNaN(lnb);
            if (_lnbText.IsVisible)
                _lnbText.Text = "LNB " + (lnb > 0 ? "+" : lnb < 0 ? "\u2212" : "") + Math.Abs(lnb).ToString("0", CultureInfo.InvariantCulture) + " kHz" + (_sdr.LnbFromBeacon ? " (beacon)" : "");
            int first = _settings.ThirdUnitSdr ? PicoTunerIp.FirstOf(_settings, PicoTunerIp.UnitCount(_settings) - 1) : 0;
            bool slow = sdr && _sdr.TooSlow;
            for (int rx = 0; rx < _panels.Length; rx++)
                _panels[rx].SetWarning(slow && rx >= first && rx < _settings.ActiveReceivers && !_settings.IsStreamWindow(rx)
                    ? "SDR: this PC is not keeping up (samples lost): try fewer SDR receivers" : null);
        }

        private void SetSpectrumSource(bool sdr, int unit = 0)
        {
            _settings.SpectrumSdr = sdr;
            if (sdr) _settings.SpectrumSdrUnit = unit;
            try { _settings.Save(); } catch { }
            ApplySpectrumSource();
        }

        /// <summary>QO-100 (BATC) or SDR spectrum: the switch shows with the SDR receiver type.</summary>
        private void ApplySpectrumSource()
        {
            bool hasSdr = _settings.SdrMode || _settings.ThirdUnitSdr;
            bool sdr = hasSdr && _settings.SpectrumSdr;
            _specSwitch.IsVisible = hasSdr;
            _spectrum.SdrSource = sdr;
            int[] more = _settings.MoreSdrsInUse;
            int unit = _settings.SpectrumSdrUnit;
            if (unit > 0 && Array.IndexOf(more, unit - 1) < 0) unit = 0;    // that SDR is no longer set up
            _specUnit = unit;
            _specSdr.Content = more.Length > 0 ? "SDR 1" : "SDR";
            LTheme.Paint(_specQo, sdr ? LTheme.Surface2 : LTheme.Accent, sdr ? LTheme.Border : LTheme.Accent);
            bool on0 = sdr && unit == 0;
            LTheme.Paint(_specSdr, on0 ? LTheme.Accent : LTheme.Surface2, on0 ? LTheme.Accent : LTheme.Border);
            for (int i = 0; i < _specMore.Length; i++)
            {
                _specMore[i].IsVisible = Array.IndexOf(more, i) >= 0;
                bool on = sdr && unit == i + 1;
                LTheme.Paint(_specMore[i], on ? LTheme.Accent : LTheme.Surface2, on ? LTheme.Accent : LTheme.Border);
            }
            int tuners = _settings.ActiveReceivers;
            string name = sdr ? (more.Length > 0 ? "SDR " + (unit + 1) + " SPECTRUM" : "SDR SPECTRUM") : "BATC WIDEBAND QUICK TUNE";
            _specTitle.Text = tuners > 4 ? name + "  •  click a signal: the row you click (A to " + (char)('A' + tuners - 1) + " from the top) picks the receiver"
                : tuners == 4 ? name + "  •  click a signal: the row you click (A, B, C, D from the top) picks the receiver"
                : tuners == 2 ? name + "  •  click a signal: top half tunes RX A, bottom half RX B"
                : name + "  •  click a signal to tune";
        }

        // ---- the SDR programs' spectrum (UDP base+50 on this PC; SDR 2-4 on base + 100 x n + 50):
        //      every SDR's is received, the chosen one's is drawn.
        private readonly List<System.Net.Sockets.UdpClient> _sdrSpecSocks = new List<System.Net.Sockets.UdpClient>();

        private void StartSdrSpectrum()
        {
            StopSdrSpectrum();
            var ports = new List<KeyValuePair<int, int>> { new KeyValuePair<int, int>(0, SdrService.SdrBase(_settings) + 50) };
            if (_settings.SdrMode)
                foreach (int row in _settings.MoreSdrsInUse) ports.Add(new KeyValuePair<int, int>(row + 1, _settings.SdrBasePort + 100 * (row + 1) + 50));
            foreach (var up in ports)
            {
                int unit = up.Key;
                try
                {
                    var sock = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, up.Value));
                    _sdrSpecSocks.Add(sock);
                    new System.Threading.Thread(() =>
                    {
                        var from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        while (true)
                        {
                            byte[] d;
                            try { d = sock.Receive(ref from); } catch { return; }
                            if (_specUnit != unit) continue;
                            if (d.Length < 22 || d[0] != (byte)'S' || d[1] != (byte)'D' || d[2] != (byte)'R' || d[3] != (byte)'S') continue;
                            double centre = BitConverter.ToDouble(d, 4), span = BitConverter.ToDouble(d, 12);
                            int n = BitConverter.ToUInt16(d, 20);
                            if (n < 16 || d.Length < 22 + 2 * n) continue;
                            var levels = new ushort[n];
                            for (int i = 0; i < n; i++) levels[i] = BitConverter.ToUInt16(d, 22 + 2 * i);
                            _spectrum.OnSdrFrame(centre, span, levels);
                        }
                    }) { IsBackground = true, Name = "SDR spectrum " + (unit + 1) }.Start();
                }
                catch (Exception ex) { Log.Warning("SDR {N} spectrum: {Msg}", unit + 1, ex.Message); }
            }
        }

        private void StopSdrSpectrum()
        {
            foreach (var sock in _sdrSpecSocks) { try { sock.Dispose(); } catch { } }
            _sdrSpecSocks.Clear();
        }

        private void ShowSpectrum(bool on)
        {
            _settings.ShowSpectrum = on;
            try { _settings.Save(); } catch { }   // remembered for next start
            _spectrumButton.Background = LTheme.B(on ? SpectrumOn : SpectrumOff);
            _spectrumButton.BorderBrush = LTheme.B(on ? Color.FromRgb(38, 140, 86) : Color.FromRgb(168, 52, 62));
            _spectrumCard.IsVisible = on && _fullScreenRx < 0;
            if (_demo) { _spectrum.ShowDemo(); return; }
            if (on) _spectrum.Start(); else _spectrum.Stop();
        }

        private void CreatePlayers()
        {
            CloseAllPopOuts();
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                _players[rx]?.Dispose();
                _players[rx] = null;
                if (rx >= _settings.ScreenWindows) continue;
                _players[rx] = _demo ? new NullPlayer("") : Players.Create(_settings.Player, rx);
                HookVideoInput(_players[rx], rx);
                _players[rx].SetVolume(_settings.Volume[rx]);
                _players[rx].SetMute(_panels[rx].Muted);
                _panels[rx].SetPlayerView(_players[rx].View);
            }
        }

        private void UpdateHardwareLabel()
        {
            // The label's length changes what fits on the top bar.
            if (_brand != null) Dispatcher.UIThread.Post(() => FitToWidth(Bounds.Width > 0 ? Bounds.Width : Width), DispatcherPriority.Background);
            bool overload = (_settings.SdrMode || _settings.ThirdUnitSdr) && ((_sdr.Running && _sdr.Overloaded) || _moreSdr.Any(m => m.Running && m.Overloaded));
            _hw.Foreground = LTheme.B(overload ? LTheme.Amber : LTheme.Muted);
            ToolTip.SetTip(_hw, overload
                ? "The SDR is overloaded: its input reaches full scale, so stations break up.\nLower the SDR gain (SDRplay: a higher LNA state) in SETTINGS, or add an attenuator (about 10 dB).\n\nClick to switch receiver type."
                : "Click to switch receiver type (PicoTuner, WinterHill, USB, SDR): each keeps its own address");
            if (_settings.StreamMode) { _hw.Text = "Network streams (BATC, URL)"; return; }
            if (_settings.CombinedMode)
            {
                string usbName = _usb.Running ? _usb.DeviceName : "MiniTiouner (USB)";
                string net = _settings.CombinedNetType == 1 ? (_usb2.Running ? _usb2.DeviceName : "second USB device") :
                             (_settings.CombinedNetType == 2 ? "WinterHill " : "PicoTuner ") +
                             (string.IsNullOrWhiteSpace(_pico.Host) ? (string.IsNullOrWhiteSpace(_settings.IpHost) ? "?" : _settings.IpHost) : _pico.Host);
                _hw.Text = "HW: " + usbName + " + " + net;
                return;
            }
            if (_settings.UsbMode)
            {
                string[] kinds = { "MiniTiouner (USB)", "MiniTiouner FTDI module", "PicoTuner (USB)" };
                _hw.Text = "HW: " + (_usb.Running ? _usb.DeviceName : kinds[_settings.UsbInterface]);
                return;
            }
            string first = string.IsNullOrWhiteSpace(_pico.Host) ? _settings.IpHost : _pico.Host;
            if (_settings.SdrMode)
            {
                int[] more = _settings.MoreSdrsInUse;
                _hw.Text = "HW: SDR " + SdrService.DeviceNames[Math.Max(0, Math.Min(4, _settings.SdrDevice))] +
                           string.Concat(more.Select(i => " + " + SdrService.DeviceNames[Math.Max(0, Math.Min(4, _settings.SdrMoreDevice[i]))])) +
                           (_sdr.Running ? (overload ? " · OVERLOAD" : "") : " (not running)");
                return;
            }
            if (_settings.WinterHillMode)
            {
                _hw.Text = "HW: WinterHill " + (string.IsNullOrWhiteSpace(first) ? "?" : first);
                return;
            }
            if (_settings.DualPico)
            {
                string second = string.IsNullOrWhiteSpace(_pico.HostOf(1)) ? _settings.SecondHost : _pico.HostOf(1);
                _hw.Text = "HW: PicoTuner " + first + " + " + (string.IsNullOrWhiteSpace(second) ? "?" : second);
            }
            else _hw.Text = "HW: PicoTuner " + first;
            if (_settings.ThirdUnit)
                _hw.Text += _settings.ThirdUnitSdr ? " + SDR " + SdrService.DeviceNames[Math.Max(0, Math.Min(4, _settings.SdrDevice))] + (_sdr.Running ? (overload ? " · OVERLOAD" : "") : " (not running)")
                    : " + WinterHill " + (string.IsNullOrWhiteSpace(_settings.ThirdUnitHost) ? "?" : _settings.ThirdUnitHost);
        }

        // ------------------------------------------------------------------ connection

        private void ToggleConnection()
        {
            if (Current.Running)
            {
                for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++) { _players[rx]?.Stop(); _lastStatus[rx] = null; }
                Current.Stop();
                if (_net.Running) _net.Stop();
                _sdr.Stop();
                StopMoreSdrs();
                StopSdrSpectrum();
                _active = null;
                _settings.Save();
                UpdateHardwareLabel();
            }
            else
            {
                // A receiver window switched to a stream is for this session only: every CONNECT
                // starts with all receiver windows on the receiver (extra stream windows keep theirs).
                if (_keepStreamOverridesOnce) { _keepStreamOverridesOnce = false; Log.Information("Stream windows: the default setup's receiver windows keep their streams"); }
                else if (_settings.StreamOverride != null && _settings.StreamOverride.Any(o => o))
                {
                    for (int i = 0; i < _settings.StreamOverride.Length; i++) _settings.StreamOverride[i] = false;
                    _settings.Save();
                    Log.Information("Stream windows: receiver windows back on the receiver at connect");
                }
                if (_settings.UsbMode) { ConnectUsb(); StartStreamWindows(); RefreshConnectionState(); return; }
                if (_settings.CombinedMode) { ConnectCombined(); StartStreamWindows(); RefreshConnectionState(); return; }
                if (_settings.StreamMode)
                {
                    _net.Start(_settings);
                    _active = _net;
                    _statusText.Text = "Network streams: open STREAMS to choose what each window plays";
                    UpdateHardwareLabel();
                    RefreshConnectionState();
                    return;
                }
                if (_settings.SdrMode || _settings.ThirdUnitSdr)
                {
                    string sdrError;
                    _sdr.Name = _settings.MoreSdrsInUse.Length > 0 ? "SDR 1" : "SDR";
                    if (!_sdr.Start(_settings, out sdrError))
                    {
                        _statusText.Text = sdrError;
                        RefreshConnectionState();
                        return;
                    }
                    // More SDRs: one script each, on its own base port (its own band).
                    for (int u = 1; _settings.SdrMode && u <= _settings.MoreSdrsInUse.Length; u++)
                    {
                        var m = new SdrService { Name = "SDR " + (u + 1) };
                        string err;
                        if (_settings.SdrUnitReceivers(u) <= 0) { Log.Warning("SDR {N}: no receivers left (8 in all)", u + 1); continue; }
                        if (!m.Start(_settings, SdrService.MoreArguments(_settings, u), out err)) { Log.Error("SDR {N}: {Err}", u + 1, err); _statusText.Text = "SDR " + (u + 1) + ": " + err; continue; }
                        _moreSdr.Add(m);
                    }
                    StartSdrSpectrum();
                    _statusText.Text = "SDR starting: tune a receiver (the first lock can take up to 30 s while it finds your LNB's offset)";
                }
                try
                {
                    _pico.Start(_settings);
                    _active = _pico;
                    if (_settings.SdrMode || _settings.ThirdUnitSdr)
                    {
                        // The SDR program starts with nothing tuned (a real Winter Hill remembers):
                        // send each receiver its last station once the program is listening. D to A,
                        // so if they do not all fit in the SDR's capture, A's station wins.
                        var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                        once.Tick += (o, e) =>
                        {
                            once.Stop();
                            if ((!_settings.SdrMode && !_settings.ThirdUnitSdr) || _active != _pico || !_pico.Running) return;
                            int firstSdr = _settings.ThirdUnitSdr ? PicoTunerIp.FirstOf(_settings, PicoTunerIp.UnitCount(_settings) - 1) : 0;
                            for (int r = _settings.ActiveReceivers - 1; r >= firstSdr; r--)
                                if (!_settings.IsStreamWindow(r) && _settings.FrequencyKHz[r] > 0 && _settings.SymbolRate[r] > 0)
                                    Tune(r, _settings.FrequencyKHz[r], _settings.SymbolRate[r]);
                        };
                        once.Start();
                    }
                    if (_settings.ThirdUnit)
                        Log.Information("Connected: {Units} units, {N} receivers (RX E-{Last} from {Third})", PicoTunerIp.UnitCount(_settings),
                            _settings.ActiveReceivers, (char)('A' + _settings.ActiveReceivers - 1), _settings.ThirdUnitSdr ? "the SDR" : "a BATC WinterHill");
                    else if (_settings.DualPico)
                        Log.Information("Connected to two PicoTuners: {Host} base {Port} (RX A/B), {Host2} base {Port2} (RX C/D)",
                            _pico.Host, _settings.BasePort, _pico.HostOf(1), _settings.SecondBasePort);
                    else
                        Log.Information("Connected to {Kind} at {Host}, base port {Port}",
                            _settings.SdrMode ? "SDR (virtual WinterHill)" : _settings.WinterHillMode ? "BATC WinterHill (4 RX)" : "PicoTuner",
                            _pico.Host, _settings.IpBasePort);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Connect failed");
                    _pico.Stop();
                    _active = null;
                    _statusText.Text = "Could not connect: " + ex.Message;
                }
                StartStreamWindows();
            }
            RefreshConnectionState();
        }

        /// <summary>
        /// Which source a window follows: the tuner, or the stream player for stream windows
        /// (extra windows beside the receivers, or a receiver window switched to a stream).
        /// </summary>
        private bool Routes(IReceiverSource src, int rx)
        {
            if (_active == null) return false;
            if (src == _net) return _net.Running && _settings.IsStreamWindow(rx);
            return src == _active && !_settings.IsStreamWindow(rx);
        }

        /// <summary>A tuner is connected: start the stream windows alongside it.</summary>
        private void StartStreamWindows()
        {
            if (_active == null || _active == _net || _settings.StreamMode) return;
            bool any = false;
            for (int rx = 0; rx < _settings.ScreenWindows; rx++) any |= _settings.IsStreamWindow(rx);
            if (!any) return;
            _net.Start(_settings);
            Log.Information("Stream windows beside the receivers: {List}", string.Join(",",
                Enumerable.Range(0, _settings.ScreenWindows).Where(_settings.IsStreamWindow).Select(i => "RX " + (char)('A' + i))));
        }

        /// <summary>Stream browser PLAY / CHOOSE: a stream in a window (a receiver window becomes a stream window).</summary>
        private void PlayStreamIn(int rx, StreamEntry entry)
        {
            if (rx < 0 || rx >= _settings.ScreenWindows) return;
            if (!_settings.StreamMode && rx < _settings.ActiveReceivers && !_settings.StreamOverride[rx])
            {
                _settings.StreamOverride[rx] = true;
                _players[rx]?.Stop();
                _panels[rx]?.SetStreamOnly(true);
                Log.Information("RX {Rx}: receiver window now plays a stream", (char)('A' + rx));
            }
            if (_active != null && _active != _net && !_net.Running) _net.Start(_settings);
            _net.Play(rx, entry);
            if (_active == null && _settings.StreamMode)
            {
                // Network streams chosen but not connected: PLAY connects and plays, and the
                // browser is done (it used to need close, CONNECT, STREAMS, PLAY again).
                Log.Information("Stream browser: PLAY with nothing connected, connecting Network streams");
                ToggleConnection();
                if (_active != null)
                {
                    _streams?.Close();
                    // Make sure it plays (connecting restores the chosen streams, but not always in time).
                    var once = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
                    once.Tick += (o, e) =>
                    {
                        once.Stop();
                        string st = _net.State(rx);
                        if (_active == _net && st != "Playing" && st != "Connecting") { Log.Information("Streams: playing {Title} in RX {Rx} after connecting", entry.Title, (char)('A' + rx)); _net.Play(rx, entry); }
                    };
                    once.Start();
                }
            }
        }

        /// <summary>Stream browser STOP: a receiver window goes back to the receiver.</summary>
        private void StopStreamIn(int rx)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers) return;
            _net.StopWindow(rx);
            if (!_settings.StreamMode && rx < _settings.ActiveReceivers && _settings.StreamOverride[rx])
            {
                _settings.StreamOverride[rx] = false;
                _settings.Save();
                _panels[rx]?.SetStreamOnly(false);
                Log.Information("RX {Rx}: back to the receiver", (char)('A' + rx));
                if (_active != null && _active != _net && _players[rx] != null)
                {
                    var st = Current.GetStatus(rx);
                    if (st != null) OnStatus(rx, st);
                    if (st != null && st.Locked)
                    {
                        _players[rx].SetVolume(_settings.Volume[rx]);
                        _players[rx].SetMute(_panels[rx].Muted);
                        _players[rx].Play(Current.Pipes[rx]);
                    }
                }
            }
        }

        /// <summary>CONNECT: grey while no receiver has been heard, blue when one is, green when status is flowing.</summary>
        private void RefreshConnectionState()
        {
            if (Current.Running)
            {
                bool live = Current.Live || _demo;
                _connect.Content = live ? "CONNECTED" : "CONNECTING";
                LTheme.Paint(_connect, live ? LTheme.GreenFill : Color.FromRgb(90, 70, 20), live ? LTheme.GreenBorder : LTheme.Amber);
                for (int rx = 0; rx < _settings.ActiveReceivers && !_demo; rx++)
                    if (!live) _panels[rx].ShowStatus(Current.GetStatus(rx), false);
            }
            else
            {
                bool seen = Current.Seen;
                _connect.Content = "CONNECT";
                LTheme.Paint(_connect, seen ? LTheme.Accent : LTheme.Grey, seen ? LTheme.Accent : LTheme.GreyBorder);
                if (_settings.CombinedMode)
                    ToolTip.SetTip(_connect, "Connect the MiniTiouner on USB (RX A/B) and the network receiver (RX C/D)");
                else if (_settings.UsbMode)
                    ToolTip.SetTip(_connect, seen ? "MiniTiouner found on USB" : "No MiniTiouner found on USB yet (check the cable, and SETTINGS > MiniTiouner)");
                else
                    ToolTip.SetTip(_connect, seen ? "PicoTuner found on the network" : "No PicoTuner broadcast heard yet; you can still connect to the address in SETTINGS");
            }
            _connect.Foreground = LTheme.B(LTheme.Text);
        }

        private void OnStatus(int rx, ReceiverStatus st)
        {
            if (rx < 0 || rx >= _settings.ScreenWindows) return;
            _lastStatus[rx] = st;
            LastHeard.Record(rx, st);
            _panels[rx].ShowStatus(st, true);
            _spectrum.SetReceiver(rx, st.FrequencyKHz / 1000.0, st.Locked, st.Service);
            if (rx == _detailsRx && Tiles) ShowTopCallsign();
        }

        private readonly int[] _webGen = new int[LinuxSettings.MaxReceivers];

        private void OnLock(int rx, bool locked)
        {
            if (rx < 0 || rx >= _settings.ScreenWindows || _players[rx] == null) return;
            if (_settings.IsStreamWindow(rx))
            {
                var entry = _net.Assigned(rx);
                if (locked && entry != null)
                {
                    _players[rx].SetVolume(_settings.Volume[rx]);
                    _players[rx].SetMute(_panels[rx].Muted);
                    if (WebStream.IsWebPage(entry.Url))
                    {
                        // YouTube / Twitch page: yt-dlp finds the stream address first.
                        int gen = ++_webGen[rx];
                        string page = entry.Url;
                        int caching = _settings.StreamCachingMs;
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            string direct = WebStream.Resolve(page, out string error);
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (gen != _webGen[rx] || _net.Assigned(rx)?.Url != page || _players[rx] == null) return;
                                if (direct != null) _players[rx].PlayUrl(direct, caching);
                                else _net.Failed(rx, error);
                            });
                        });
                    }
                    else _players[rx].PlayUrl(entry.Url, _settings.StreamCachingMs);
                }
                else { _webGen[rx]++; _players[rx].Stop(); }
                return;
            }
            if (locked)
            {
                _players[rx].SetVolume(_settings.Volume[rx]);
                _players[rx].SetMute(_panels[rx].Muted);
                _players[rx].Play(Current.Pipes[rx]);
            }
            else _players[rx].Stop();
        }

        // ---- Channel scan (a list of channels per receiver: Rob's terrestrial scan)
        private readonly ChannelScanner _channelScan = new ChannelScanner(LinuxSettings.MaxReceivers);
        private DispatcherTimer _scanTimer;
        private bool _scanWasRunning;
        private DateTime _scanConnectAt = DateTime.MinValue;
        private readonly bool[] _scanStartDone = new bool[LinuxSettings.MaxReceivers];

        /// <summary>A receiver that can be tuned (connected, a tuner behind it, not a stream window).</summary>
        private bool CanScan(int rx)
        {
            return rx >= 0 && rx < _settings.ActiveReceivers && Current.Running && Current.Live && !_settings.IsStreamWindow(rx) && !_settings.StreamMode;
        }

        private async void ToggleChannelScan(int rx)
        {
            if (_channelScan.IsScanning(rx)) { _channelScan.Stop(rx, "SCAN"); return; }
            if (_settings.ChannelScan.Lists[rx].Count == 0)
            {
                await EditScanListAsync(rx);
                if (_settings.ChannelScan.Lists[rx].Count == 0) return;
            }
            if (!CanScan(rx)) { Log.Information("Channel scan RX {Rx}: not connected to a tuner", (char)('A' + rx)); _statusText.Text = "Connect a receiver first: RX " + (char)('A' + rx) + " needs a tuner to scan."; return; }
            _channelScan.Start(rx, _settings.ChannelScan.Lists[rx], DateTime.UtcNow);
        }

        private async void EditScanList(int rx) { await EditScanListAsync(rx); }

        private ChannelScanWindow _scanEditor;

        private async System.Threading.Tasks.Task EditScanListAsync(int rx)
        {
            if (_scanEditor != null) { _scanEditor.Activate(); return; }   // one editor at a time
            var s = _settings.ChannelScan;
            var dlg = new ChannelScanWindow(rx, s.Lists[rx], s.AtStart[rx], () => new ScanChannel
            {
                FreqMHz = _settings.FrequencyKHz[rx] / 1000M, LoMHz = _settings.OffsetKHz[rx] / 1000M,
                SrKs = _settings.SymbolRate[rx], Rf = _settings.RfPort[rx] == 1 ? 1 : 0
            });
            _scanEditor = dlg;
            try { await dlg.ShowDialog(this); }
            finally { _scanEditor = null; }
            if (dlg.Result == null) return;
            s.Lists[rx] = dlg.Result;
            s.AtStart[rx] = dlg.AtStart;
            _settings.Save();
            Log.Information("Channel scan RX {Rx}: list saved, {Count} channels, start at connect {AtStart}", (char)('A' + rx), dlg.Result.Count, dlg.AtStart);
            if (_channelScan.IsScanning(rx)) { _channelScan.Stop(rx, "list changed"); if (dlg.Result.Count > 0) _channelScan.Start(rx, dlg.Result, DateTime.UtcNow); }
        }

        /// <summary>The scan tunes a channel: set its LO and RF input, then tune (the tune box shows it).</summary>
        private void ScanTuneTo(int rx, ScanChannel ch)
        {
            if (!CanScan(rx)) return;
            _settings.OffsetKHz[rx] = (long)Math.Round(ch.LoMHz * 1000M);
            _settings.RfPort[rx] = ch.Rf;
            long khz = (long)Math.Round(ch.FreqMHz * 1000M);
            Log.Information("Channel scan RX {Rx}: {Channel}, LO {Lo} MHz, {State}", (char)('A' + rx), ch, ch.LoMHz, _channelScan.State(rx));
            try { Tune(rx, khz, ch.SrKs); }
            catch (Exception ex) { Log.Warning(ex, "Channel scan RX {Rx}: tune failed", (char)('A' + rx)); }
        }

        private void ChannelScanTick()
        {
            DateTime now = DateTime.UtcNow;
            bool running = Current.Running && Current.Live;
            if (running && !_scanWasRunning) { _scanConnectAt = now; for (int i = 0; i < _scanStartDone.Length; i++) _scanStartDone[i] = false; }
            _scanWasRunning = running;
            for (int rx = 0; rx < _scanStartDone.Length; rx++)
            {
                if (_channelScan.IsScanning(rx) && !CanScan(rx)) _channelScan.Stop(rx, running ? "not a tuner now" : "disconnected");
                if (running && !_scanStartDone[rx] && (now - _scanConnectAt).TotalSeconds >= 3)
                {
                    _scanStartDone[rx] = true;
                    if (CanScan(rx) && _settings.ChannelScan.AtStart[rx] && _settings.ChannelScan.Lists[rx].Count > 0 && !_channelScan.IsScanning(rx))
                    {
                        Log.Information("Channel scan RX {Rx}: starting at connect", (char)('A' + rx));
                        _channelScan.Start(rx, _settings.ChannelScan.Lists[rx], now);
                    }
                }
            }
            _channelScan.Tick(now, rx => { var st = Current.GetStatus(rx); return st != null && st.Locked; });
        }

        private void Tune(int rx, long downlinkKHz, int sr)
        {
            if (rx >= _settings.ActiveReceivers) return;     // an extra stream window has no tuner
            _settings.FrequencyKHz[rx] = downlinkKHz;
            _settings.SymbolRate[rx] = sr;
            _panels[rx].LoadTuning(downlinkKHz, sr, _settings.OffsetKHz[rx], _settings.RfPort[rx]);
            if (Current.Running)
            {
                try { if (rx < Current.Stats.Length) Current.Stats[rx].ResetErrors(); } catch { }   // signal report: TS errors since this tune
                Current.Tune(rx, downlinkKHz, sr);
            }
            _spectrum.SetReceiver(rx, downlinkKHz / 1000.0, false, "");
        }

        private Button _streamsButton, _quadButton;
        /// <summary>ToggleFullScreen(AllWindows): every window's video, full screen (quad).</summary>
        private const int AllWindows = 4;
        private StreamBrowserWindow _streams;

        /// <summary>The BATC / network stream browser (browse any time; plays in Network streams mode).</summary>
        /// <summary>The window the stream browser plays in: the one last picked (its letter, its
        /// "Choose a stream", or the tile selected), so it isn't set back to RX A each time.</summary>
        private int _streamRx = -1;

        private void OpenStreams(int rx = -1)
        {
            if (rx >= 0) _streamRx = rx;
            int target = _streamRx >= 0 ? _streamRx : Tiles ? _detailsRx : FirstStreamWindow();
            if (_streams == null)
            {
                _streams = new StreamBrowserWindow(_settings, _net, () => _active != null, PlayStreamIn, StopStreamIn, SwitchToTuner);
                _streams.Closed += (s, e) => { _streams = null; _settings.Save(); };
                _streams.SelectWindow(target);
                _streams.Show(this);
            }
            else { _streams.SelectWindow(target); _streams.Activate(); }
        }

        private int FirstStreamWindow()
        {
            for (int i = 0; i < _settings.ScreenWindows; i++) if (_settings.IsStreamWindow(i)) return i;
            return 0;
        }

        /// <summary>Click on a window's letter: choose what it does.</summary>
        private void ShowWindowMenu(int rx, Control anchor)
        {
            _streamRx = rx;
            char l = (char)('A' + rx);
            bool stream = _settings.IsStreamWindow(rx);
            bool canBeReceiver = !_settings.StreamMode && rx < _settings.ActiveReceivers;
            var items = new List<MenuItem>();
            var choose = new MenuItem { Header = "Choose a stream for RX " + l + "…" };
            choose.Click += (s, e) => OpenStreams(rx);
            items.Add(choose);
            var asReceiver = new MenuItem { Header = (stream ? "   " : "✓ ") + "Receiver (live off air)", IsEnabled = canBeReceiver && stream };
            asReceiver.Click += (s, e) => { StopStreamIn(rx); _streams?.Refresh(); };
            var asStream = new MenuItem { Header = (stream ? "✓ " : "   ") + "Stream", IsEnabled = !stream };
            asStream.Click += (s, e) => OpenStreams(rx);
            items.Add(asReceiver); items.Add(asStream);
            if (stream && !string.IsNullOrEmpty(_net.State(rx)) && _net.State(rx) != "Idle")
            {
                var stop = new MenuItem { Header = "Stop the stream in RX " + l };
                stop.Click += (s, e) => { StopStreamIn(rx); _streams?.Refresh(); };
                items.Add(stop);
            }
            if (!_settings.StreamMode && rx >= _settings.ActiveReceivers) asReceiver.Header = "   Receiver (no receiver for RX " + l + ")";
            else if (_settings.StreamMode) asReceiver.Header = "   Receiver (connect a receiver, not Network streams)";
            var menu = new ContextMenu();
            foreach (var m in items) menu.Items.Add(m);
            menu.Open(anchor);
        }

        /// <summary>From the stream browser: change the receiver to Network streams and connect.</summary>
        private void SwitchToStreams()
        {
            if (_active == _net && _net.Running) return;
            if (Current.Running) ToggleConnection();
            if (!_settings.StreamMode)
            {
                Log.Information("Stream browser: receiver changed from type {Type} to Network streams", _settings.ReceiverType);
                _settings.TunerReceiverType = _settings.ReceiverType;
                _settings.ReceiverType = 4;
                _settings.Save();
                LayoutReceivers();
                CreatePlayers();
            }
            ToggleConnection();
            UpdateHardwareLabel();
        }

        /// <summary>The HW label's menu: another receiver type in one click. PicoTuner and WinterHill each
        /// keep their own address and base port (a PicoTuner for a repeater, a WinterHill for QO-100).</summary>
        private void ShowReceiverTypeMenu()
        {
            var menu = new MenuFlyout();
            menu.Items.Add(new MenuItem { Header = Current.Running ? "RECEIVER TYPE (switching reconnects)" : "RECEIVER TYPE", IsEnabled = false });
            void Item(int type, string text)
            {
                bool on = _settings.ReceiverType == type;
                var mi = new MenuItem { Header = (on ? "✓  " : "     ") + text };
                mi.Click += (s, e) => SwitchReceiverType(type);
                menu.Items.Add(mi);
            }
            string Addr(string host, int port) => (string.IsNullOrWhiteSpace(host) ? "address not set" : host) + ":" + port;
            Item(0, "PicoTuner over IP — " + Addr(_settings.Host, _settings.BasePort));
            Item(2, "BATC WinterHill, 4 receivers — " + Addr(_settings.WinterHillHost, _settings.WinterHillBasePort));
            Item(1, "MiniTiouner on USB");
            Item(5, "SDR on this PC — " + SdrService.DeviceNames[Math.Max(0, Math.Min(4, _settings.SdrDevice))]);
            menu.Items.Add(new Separator());
            var save = new MenuItem { Header = "     Save this setup as the default" };
            ToolTip.SetTip(save, "Start DATV-OT with this receiver type (connected if it is now), each receiver's frequency, and the stream in each stream window.");
            save.Click += (s, e) => SaveStartupSetup();
            menu.Items.Add(save);
            var clear = new MenuItem { Header = "     Clear the saved default", IsEnabled = StartupSetup.Load().Saved };
            clear.Click += (s, e) => ClearStartupSetup();
            menu.Items.Add(clear);
            menu.ShowAt(_hw);
        }

        private StartupSetup _startup;
        private bool _keepStreamOverridesOnce;

        private async void SaveStartupSetup()
        {
            bool connected = Current.Running;
            var d = StartupSetup.From(_settings, connected);
            var lines = new System.Collections.Generic.List<string>();
            for (int rx = 0; rx < _settings.ScreenWindows; rx++)
            {
                char l = (char)('A' + rx);
                if (_settings.IsStreamWindow(rx))
                {
                    var e = d.StreamAssigned[rx];
                    if (e != null) lines.Add("RX " + l + ": stream " + (string.IsNullOrWhiteSpace(e.Title) ? e.Url : e.Title));
                }
                else if (rx < _settings.ActiveReceivers)
                    lines.Add("RX " + l + ": " + (d.FrequencyKHz[rx] / 1000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " MHz, " + d.SymbolRate[rx] + " kS, RF " + (d.RfPort[rx] == 1 ? "B" : "A"));
            }
            try { _settings.Save(); d.Save(); }
            catch (Exception ex) { Log.Warning(ex, "Saving the default setup"); await Dialogs.Confirm(this, "Default setup", "The setup could not be saved:\n" + ex.Message, "OK", ""); return; }
            Log.Information("Default setup saved: type {Type}, connect {Connect}; {Lines}", d.ReceiverType, connected, string.Join("; ", lines));
            await Dialogs.Confirm(this, "Default setup saved", "DATV-OT will start with this setup:\n\n" + _hw.Text + (connected ? ", connected" : ", not connected") +
                (lines.Count > 0 ? "\n" + string.Join("\n", lines) : "") + "\n\nSave again at any time to change it, or HW menu → Clear the saved default.", "OK", "");
        }

        private async void ClearStartupSetup()
        {
            StartupSetup.Clear();
            Log.Information("Default setup cleared");
            await Dialogs.Confirm(this, "Default setup", "The saved default is cleared: DATV-OT starts as before (last receiver, no streams).", "OK", "");
        }

        private void SwitchReceiverType(int type)
        {
            if (_settings.ReceiverType == type) return;
            bool wasRunning = Current.Running;
            if (wasRunning) ToggleConnection();
            Log.Information("Receiver type {From} -> {To} (HW menu)", _settings.ReceiverType, type);
            _settings.ReceiverType = type;
            _settings.Save();
            DetectUsbReceivers();
            LayoutReceivers();
            CreatePlayers();
            UpdateHardwareLabel();
            bool needsAddress = (type == 0 && string.IsNullOrWhiteSpace(_settings.Host)) ||
                                (type == 2 && string.IsNullOrWhiteSpace(_settings.WinterHillHost));
            if (needsAddress)
                _statusText.Text = "Set this receiver's address once in SETTINGS; it is kept from then on";
            else if (wasRunning)
                ToggleConnection();
        }

        /// <summary>From the stream browser: back to the tuner used before streams, and connect.</summary>
        private void SwitchToTuner()
        {
            if (!_settings.StreamMode) return;
            bool wasRunning = Current.Running;
            if (wasRunning) ToggleConnection();
            int type = _settings.TunerReceiverType;
            _settings.ReceiverType = (type >= 0 && type <= 3) || type == 5 ? type : 0;
            Log.Information("Stream browser: receiver changed back to type {Type}", _settings.ReceiverType);
            _settings.Save();
            DetectUsbReceivers();
            LayoutReceivers();
            CreatePlayers();
            UpdateHardwareLabel();
            ToggleConnection();
        }

        private void TuneFromSpectrum(int rx, long khz, int sr)
        {
            // Snap to the nearest standard symbol rate, as the Windows Quick Tune does.
            int best = sr;
            int bestDelta = int.MaxValue;
            foreach (int s in ReceiverPanel.SymbolRates)
            {
                int d = Math.Abs(s - sr);
                if (d < bestDelta) { best = s; bestDelta = d; }
            }
            Log.Information("Quick Tune RX{Rx}: {Freq} kHz, {Sr} kS (detected {Detected})", rx + 1, khz, best, sr);
            Tune(rx, khz, best);
        }

        private void SetLnb(int input, int index)
        {
            if (_relabelling || index < 0) return;
            int volts = index == 1 ? 13 : index == 2 ? 18 : 0;
            _settings.LnbVoltage[input] = volts;
            if (Current.Running) Current.SetLnbVoltage(input, volts);
        }

        private void ApplySettingsChange()
        {
            _settings.Save();
            bool wasRunning = Current.Running;
            if (wasRunning) ToggleConnection();
            DetectUsbReceivers();
            LayoutReceivers();
            CreatePlayers();
            UpdateHardwareLabel();
            _statusText.Text = "Settings saved  •  Player: " + _settings.Player + "  •  Log: " + Program.LogFolder;
            if (wasRunning) ToggleConnection();
        }

        // ------------------------------------------------------------------ media-player shortcuts
        // Over a video (mpv's window takes the mouse and keys there): wheel / Up / Down volume,
        // M mute, F all receivers full screen, double-click full window and back. In the main
        // window the same keys act on the receiver last used.

        private int _lastShortcutRx;

        private void HookVideoInput(IVideoPlayer player, int rx)
        {
            if (player is MpvPlayer mp) mp.InputAction += action => OnVideoInput(rx, action);
        }

        private void OnVideoInput(int rx, string action)
        {
            if (rx < 0 || rx >= _settings.ScreenWindows) return;
            _lastShortcutRx = rx;
            switch (action)
            {
                case "vol+": StepVolume(rx, 10); break;
                case "vol-": StepVolume(rx, -10); break;
                case "mute": _panels[rx].SetMuted(!_panels[rx].Muted, true); break;
                case "quad": CloseAllPopOuts(); ToggleFullScreen(AllWindows); break;
                case "chat": ToggleChat(); break;
                case "spectrum": ShowSpectrum(!_settings.ShowSpectrum); break;
                case "record": ToggleRecord(rx); break;
                case "dbl":
                    if (_popOuts[rx] != null) _popOuts[rx].Close();
                    else if (_fullScreenRx >= 0) ExitFullScreen();
                    else ToggleFullScreen(rx);
                    break;
                case "esc":
                    if (_popOuts[rx] != null) _popOuts[rx].LeaveOrClose();
                    else if (_fullScreenRx >= 0) ExitFullScreen();
                    break;
                case "f11":
                    // Leaving full screen only: the X11 key watch also sees F11 there, and
                    // entering here could undo its exit.
                    if (_popOuts[rx] != null) _popOuts[rx].ToggleFull();
                    else if (_quadWindowed) ToggleQuadWindowed();
                    else if (_fullScreenRx >= 0) ExitFullScreen();
                    break;
                case "w":
                    if (_popOuts[rx] != null) _popOuts[rx].ToggleFull();
                    else if (_fullScreenRx == AllWindows) ToggleQuadWindowed();
                    else { if (_fullScreenRx >= 0) ExitFullScreen(); PopOut(rx); }
                    break;
            }
        }

        /// <summary>TS on its way to a player: to the UDP output of the window it feeds (any thread).</summary>
        private readonly TsRecorder[] _recorders = Enumerable.Range(0, LinuxSettings.MaxReceivers).Select(i => new TsRecorder()).ToArray();

        /// <summary>RECORD / R: the receiver's TS to "RX A_callsign_date.ts" in the snapshots folder.</summary>
        private void ToggleRecord(int rx)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers) return;
            var rec = _recorders[rx];
            string name = "RX " + (char)('A' + rx);
            if (rec.Recording)
            {
                rec.Stop();
                _panels[rx].SetRecording(false);
                _statusText.Text = name + ": recording saved, " + (rec.Bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB: " + rec.Path;
                return;
            }
            string call = (_lastStatus[rx]?.Service ?? "").Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) call = call.Replace(c, '_');
            call = call.Replace(' ', '_');
            string file = "RX" + (char)('A' + rx) + (call.Length > 0 ? "_" + call : "") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".ts";
            string error;
            if (!rec.Start(Path.Combine(SnapshotFolder, file), out error))
            {
                _statusText.Text = name + ": recording could not start: " + error;
                return;
            }
            _panels[rx].SetRecording(true);
            _statusText.Text = name + ": recording to " + rec.Path;
        }

        /// <summary>Once a second: the time on each RECORD button.</summary>
        private void ShowRecording()
        {
            for (int rx = 0; rx < _recorders.Length; rx++)
            {
                var rec = _recorders[rx];
                if (!rec.Recording) continue;
                var t = DateTime.Now - rec.Started;
                _panels[rx].SetRecording(true, "\u25CF " + ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + t.Seconds.ToString("00", CultureInfo.InvariantCulture));
            }
        }

        private void OnTsTap(TsPipe pipe, byte[] data, int offset, int length)
        {
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
            {
                var rec = _recorders[rx];
                if (rec.Recording)
                {
                    var pp = _settings.IsStreamWindow(rx) ? _net.Pipes : Current.Pipes;
                    if (rx < pp.Length && ReferenceEquals(pp[rx], pipe)) rec.Write(data, offset, length);
                }
                var o = _udpOut[rx];
                if (!o.Enabled) continue;
                var src = Current;
                var pipes = _settings.IsStreamWindow(rx) ? _net.Pipes : src.Pipes;
                if (rx < pipes.Length && ReferenceEquals(pipes[rx], pipe)) o.Write(data, offset, length);
            }
        }

        private void ToggleUdp(int rx)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers) return;
            var o = _udpOut[rx];
            string name = "RX " + (char)('A' + rx);
            if (o.Enabled)
            {
                o.Stop();
                _panels[rx].SetUdp(false, "");
                _statusText.Text = name + ": stream output stopped";
                Log.Information("{Rx}: UDP stream output stopped", name);
                return;
            }
            string error;
            if (!o.Start(_settings.UdpOutHost[rx], _settings.UdpOutPort[rx], out error))
            {
                _statusText.Text = name + ": stream output not started (" + error + "): check SETTINGS > Stream output";
                return;
            }
            _panels[rx].SetUdp(true, o.Target);
            _statusText.Text = name + ": streaming the TS to udp://" + o.Target + "  (VLC: udp://@" +
                               (o.Target.StartsWith("127.") ? ":" + _settings.UdpOutPort[rx] : o.Target) + ")";
            Log.Information("{Rx}: UDP stream output to {Target}", name, o.Target);
        }

        private void StepVolume(int rx, int step)
        {
            int v = Math.Max(0, Math.Min(100, _settings.Volume[rx] + step));
            _panels[rx].SetVolume(v);                 // the slider raises VolumeChanged -> player
            if (v > 0 && _panels[rx].Muted) _panels[rx].SetMuted(false, true);
        }

        /// <summary>M / F / Up / Down with the main window focused (not while typing).</summary>
        private bool MediaKey(Key key)
        {
            if (key != Key.M && key != Key.F && key != Key.C && key != Key.Q && key != Key.R && key != Key.Up && key != Key.Down) return false;
            var focus = FocusManager?.GetFocusedElement();
            if (focus is TextBox || focus is ComboBox || focus is NumericUpDown || focus is Slider || focus is ListBox ||
                focus is AutoCompleteBox) return false;
            int rx = _fullScreenRx >= 0 && _fullScreenRx != AllWindows ? _fullScreenRx : _lastShortcutRx;
            if (rx >= _settings.ScreenWindows) rx = 0;
            OnVideoInput(rx, KeyAction(key));
            return true;
        }

        private static string KeyAction(Key key)
        {
            switch (key)
            {
                case Key.M: return "mute";
                case Key.F: return "quad";
                case Key.C: return "chat";
                case Key.Q: return "spectrum";
                case Key.R: return "record";
                case Key.Up: return "vol+";
                default: return "vol-";
            }
        }

        /// <summary>C: BATC Chat open / hidden.</summary>
        private void ToggleChat()
        {
            if (_chat != null && _chat.IsVisible) _chat.Hide();
            else OpenChat();
        }

        // ------------------------------------------------------------------ pop-out windows

        private readonly PopOutWindow[] _popOuts = new PopOutWindow[LinuxSettings.MaxReceivers];
        private readonly IVideoPlayer[] _dockedPlayers = new IVideoPlayer[LinuxSettings.MaxReceivers];

        /// <summary>
        /// The receiver's video in its own resizable window: a new player there takes over the
        /// stream (the panel's player stops), and gives it back when the window closes.
        /// </summary>
        private void PopOut(int rx)
        {
            if (rx < 0 || rx >= _settings.ScreenWindows || _players[rx] == null || _demo) return;
            if (_popOuts[rx] != null) { _popOuts[rx].Activate(); return; }
            if (_fullScreenRx >= 0) ExitFullScreen();
            IVideoPlayer docked = _players[rx];
            IVideoPlayer popped;
            try { popped = Players.Create(_settings.Player, rx); }
            catch (Exception ex) { Log.Warning(ex, "RX{Rx}: pop-out player failed", rx + 1); return; }
            bool live = Current.Running && LiveNow(rx);
            docked.Stop();
            _dockedPlayers[rx] = docked;
            _players[rx] = popped;
            HookVideoInput(popped, rx);
            popped.SetVolume(_settings.Volume[rx]);
            popped.SetMute(_panels[rx].Muted);
            var win = new PopOutWindow(rx, popped.View, _settings.PopOutBounds[rx]);
            win.MediaKey = k =>
            {
                if (k != Key.M && k != Key.F && k != Key.C && k != Key.Q && k != Key.R && k != Key.Up && k != Key.Down) return false;
                OnVideoInput(rx, KeyAction(k));
                return true;
            };
            _popOuts[rx] = win;
            int r = rx;
            win.Closing += (s, e) =>
            {
                string b = win.Bounds();
                if (b != null) { _settings.PopOutBounds[r] = b; _settings.Save(); }
            };
            win.Closed += (s, e) => DockBack(r);
            _panels[rx].ShowPoppedOut(() => { if (_popOuts[r] != null) _popOuts[r].Close(); });
            win.Show(this);
            Log.Information("RX{Rx} video in a pop-out window", rx + 1);
            if (live) OnLock(rx, true);
        }

        private void DockBack(int rx)
        {
            if (_popOuts[rx] == null) return;
            _popOuts[rx] = null;
            IVideoPlayer popped = _players[rx];
            IVideoPlayer docked = _dockedPlayers[rx];
            _dockedPlayers[rx] = null;
            try { popped?.Stop(); popped?.Dispose(); } catch { }
            _players[rx] = docked;
            if (docked == null) return;
            docked.SetVolume(_settings.Volume[rx]);
            docked.SetMute(_panels[rx].Muted);
            _panels[rx].SetPlayerView(docked.View);
            Log.Information("RX{Rx} video back in the main window", rx + 1);
            if (Current.Running && LiveNow(rx)) OnLock(rx, true);
        }

        private void CloseAllPopOuts()
        {
            for (int rx = 0; rx < LinuxSettings.MaxReceivers; rx++)
                if (_popOuts[rx] != null) { var w = _popOuts[rx]; w.Close(); DockBack(rx); }
        }

        /// <summary>Is there something to play on this receiver right now (lock, or an assigned stream)?</summary>
        private bool LiveNow(int rx)
        {
            if (_settings.IsStreamWindow(rx)) return _net.Assigned(rx) != null;
            var st = Current.GetStatus(rx);
            return st != null && st.Locked;
        }

        // ------------------------------------------------------------------ snapshot / full screen

        private string SnapshotFolder =>
            !string.IsNullOrWhiteSpace(_settings.MediaPath) ? _settings.MediaPath :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OpenTuner");   // kept: existing snapshots

        private void Snapshot(int rx)
        {
            string name = "RX" + (char)('A' + rx) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string path = _players[rx]?.Snapshot(SnapshotFolder, name);
            _statusText.Text = path != null ? "Snapshot saved: " + path : "Snapshot: nothing playing on RX " + (char)('A' + rx);
        }

        private void ToggleFullScreen(int rx)
        {
            if (_fullScreenRx >= 0) { ExitFullScreen(); return; }
            _fullScreenRx = rx;
            _stateBeforeFull = WindowState;
            _topBar.IsVisible = false;
            _spectrumCard.IsVisible = false;
            _statusBar.IsVisible = false;
            if (rx == AllWindows)
            {
                // Every window's video in its usual grid place, nothing else.
                for (int i = 0; i < LinuxSettings.MaxReceivers; i++)
                {
                    _panels[i].IsVisible = i < _settings.ScreenWindows;
                    if (i < _settings.ScreenWindows) { _panels[i].ShowExitBar = _settings.ShowFullScreenBar; _panels[i].SetVideoOnly(true); _panels[i].Margin = new Thickness(1); }
                }
                _receiversGrid.Margin = new Thickness(0);
                WindowState = WindowState.FullScreen;
                Activate();
                Focus();
                Log.Information("Full screen, all windows (Esc or F11 to exit)");
                StartFullScreenKeyWatch();
                return;
            }
            for (int i = 0; i < _settings.ScreenWindows; i++) _panels[i].IsVisible = i == rx;
            _panels[rx].ShowExitBar = _settings.ShowFullScreenBar;
            _panels[rx].SetVideoOnly(true);
            _receiversGrid.Margin = new Thickness(0);
            // Keep the column definitions (the hidden panel still refers to its
            // column); the full-screen panel spans all of them.
            Grid.SetColumn(_panels[rx], 0);
            Grid.SetRow(_panels[rx], 0);
            Grid.SetColumnSpan(_panels[rx], Math.Max(1, _receiversGrid.ColumnDefinitions.Count));
            Grid.SetRowSpan(_panels[rx], Math.Max(1, _receiversGrid.RowDefinitions.Count));
            _panels[rx].Margin = new Thickness(0);
            WindowState = WindowState.FullScreen;
            // The full-screen button had the focus and is now hidden: give the
            // window the keyboard so Esc works.
            Activate();
            Focus();
            Log.Information("RX{Rx} full screen (Esc or F11 to exit)", rx + 1);
            StartFullScreenKeyWatch();
        }

        private void ExitFullScreen()
        {
            if (_fullScreenRx < 0) return;
            _fullScreenKeyTimer?.Stop();
            if (_quadWindowed)
            {
                _quadWindowed = false;
                if (_titleBeforeQuadWindow != null) Title = _titleBeforeQuadWindow;
            }
            if (_fullScreenRx == AllWindows) foreach (var p in _panels) p.SetVideoOnly(false);
            else _panels[_fullScreenRx].SetVideoOnly(false);
            _fullScreenRx = -1;
            foreach (var p in _panels) p.IsVisible = true;
            for (int i = 0; i < LinuxSettings.MaxReceivers; i++) _panels[i].SetLayout(_settings.ScreenWindows);
            _topBar.IsVisible = true;
            _statusBar.IsVisible = true;
            _spectrumCard.IsVisible = _settings.ShowSpectrum;
            _receiversGrid.Margin = new Thickness(10, 10, 10, 0);
            LayoutReceivers();
            WindowState = _stateBeforeFull == WindowState.FullScreen ? WindowState.Normal : _stateBeforeFull;
            Log.Information("Full screen closed");
        }

        private void OnWindowKey(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.None && MediaKey(e.Key)) { e.Handled = true; return; }
            if (e.Key == Key.Escape || e.Key == Key.F11)
                Log.Information("Key {Key} (full screen RX {Rx})", e.Key, _fullScreenRx + 1);
            if (_fullScreenRx == AllWindows && (e.Key == Key.W || (_quadWindowed && e.Key == Key.F11)))
            {
                ToggleQuadWindowed();
                e.Handled = true;
            }
            else if (_fullScreenRx >= 0 && _fullScreenRx != AllWindows && e.Key == Key.W)
            {
                int rxw = _fullScreenRx;
                ExitFullScreen();
                PopOut(rxw);
                e.Handled = true;
            }
            else if (_fullScreenRx >= 0 && (e.Key == Key.Escape || e.Key == Key.F11))
            {
                ExitFullScreen();
                e.Handled = true;
            }
            else if (_fullScreenRx < 0 && e.Key == Key.F11)
            {
                // F11: full screen for the first receiver that is playing (RX A otherwise).
                int rx = 0;
                for (int i = 0; i < _settings.ScreenWindows; i++) if (_players[i] != null && _players[i].Playing) { rx = i; break; }
                ToggleFullScreen(rx);
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------ helpers

        public const string OnlineManual = "https://github.com/makidoja/open_tuner/blob/linux-desktop/linux/packaging/OpenTuner-Linux-Manual.html";

        /// <summary>HELP: the user manual installed with OpenTuner, opened in the browser
        /// (online copy if it is missing, e.g. a development build).</summary>
        private static void OpenManual()
        {
            string local = Path.Combine(AppContext.BaseDirectory, "Help", "OpenTuner-Linux-Manual.html");
            OpenUrl(File.Exists(local) ? new Uri(local).AbsoluteUri : OnlineManual);
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false }); }
            catch (Exception ex) { Log.Warning(ex, "Could not open " + url); }
        }

        private static void OpenFolder(string folder)
        {
            try { Directory.CreateDirectory(folder); OpenUrl(folder); }
            catch (Exception ex) { Log.Warning(ex, "Could not open " + folder); }
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            LastHeard.Save();
            foreach (var rec in _recorders) rec.Stop();   // close the files properly
            if (_demo) return;
            if (WindowState == WindowState.Normal)
            {
                _settings.WindowWidth = (int)Width;
                _settings.WindowHeight = (int)Height;
            }
            if (!_settings.RememberMute) for (int i = 0; i < LinuxSettings.MaxReceivers; i++) _settings.Muted[i] = false;
            try { _chat?.Shutdown(); } catch { }
            try { _sdr.Stop(); } catch { }
            try { StopMoreSdrs(); } catch { }
            foreach (var o in _udpOut) o.Stop();
            _settings.Save();
            _timer.Stop();
            _tsTimer.Stop();
            _spectrum.Stop();
            foreach (var p in _players) p?.Dispose();
            _pico.Dispose();
            _usb.Dispose();
            _usb2.Dispose();
            _x11Keys?.Dispose();
        }

        // ------------------------------------------------------------------ screenshots

        /// <summary>Demo content for the CI screenshots (no hardware, no network).</summary>
        public void DemoLocked()
        {
            var a = new ReceiverStatus
            {
                ScanState = 2, FrequencyKHz = 10494750, SymbolRate = 333, Mer = "14.4", Margin = "9.6",
                Service = "GB3VL.LINCOLN", Provider = "BATC", Modcod = "QPSK 2/3", VideoType = "H.265", AudioType = "AAC",
                Frame = "Short", Pilots = "On", NullPercent = "12", RfPort = 0, TsAddress = "192.168.1.20", TsPort = "9941"
            };
            // Enhanced PicoTuneWH fields so the Signal tab shows every dial.
            a.Dstatus = 0x88 | (3 << 5); a.Ldi = 118; a.Tmg = 1900; a.Agc1 = 12000; a.Agc2 = 300;
            var r = new Random(7);
            a.Constellation = new byte[256, 2];
            for (int i = 0; i < 256; i++)
            {
                int q = r.Next(4);
                a.Constellation[i, 0] = unchecked((byte)(sbyte)((q & 1) == 0 ? 60 + r.Next(-9, 9) : -60 + r.Next(-9, 9)));
                a.Constellation[i, 1] = unchecked((byte)(sbyte)((q & 2) == 0 ? 60 + r.Next(-9, 9) : -60 + r.Next(-9, 9)));
            }
            var b = new ReceiverStatus { ScanState = 0, FrequencyKHz = 10499250, SymbolRate = 333 };
            Current.Stats[0].Demo();
            _panels[0].ShowTsStats(Current.Stats[0]);
            _panels[0].ShowMediaInfo("1280 x 720", "48,000 Hz, 2 channels");
            OnStatus(0, a);
            OnStatus(1, b);
            _panels[0].LoadTuning(a.FrequencyKHz, a.SymbolRate, 9750000, 0);
            _panels[1].LoadTuning(b.FrequencyKHz, b.SymbolRate, 9750000, 0);
            _connect.Content = "CONNECTED";
            LTheme.Paint(_connect, LTheme.GreenFill, LTheme.GreenBorder);
            _hw.Text = "HW: PicoTuner 192.168.1.91";
        }

        public void ScreenshotFullScreen(int rx, bool on)
        {
            if (on) ToggleFullScreen(rx); else ExitFullScreen();
        }

        public void SelectTunerDataForScreenshot(int rx) { SelectTabForScreenshot(rx, 2); }

        public void SelectTabForScreenshot(int rx, int index)
        {
            var tabs = FindTabs(_panels[rx]);
            if (tabs != null) tabs.SelectedIndex = index;
        }

        /// <summary>Two PicoTuners: four receivers, C locked, D searching.</summary>
        public void DemoQuad()
        {
            _settings.SecondPicoTuner = true;
            _settings.SecondHost = "192.168.1.92";
            LayoutReceivers();
            CreatePlayers();
            DemoLocked();
            var c = new ReceiverStatus
            {
                ScanState = 2, FrequencyKHz = 10496250, SymbolRate = 333, Mer = "11.2", Margin = "6.4",
                Service = "GB3HV", Provider = "BATC", Modcod = "QPSK 3/4", VideoType = "H.264", AudioType = "MPA"
            };
            OnStatus(2, c);
            OnStatus(3, new ReceiverStatus { ScanState = 0, FrequencyKHz = 10498750, SymbolRate = 250 });
            _panels[2].LoadTuning(c.FrequencyKHz, c.SymbolRate, 9750000, 0);
            _panels[3].LoadTuning(10498750, 250, 9750000, 1);
            UpdateHardwareLabel();
        }

        /// <summary>Screenshots: a receiver's info panel hidden (INFO).</summary>
        public void DemoInfoHidden(int rx) { _panels[rx].SetInfoHidden(true); }

        /// <summary>Screenshots: two PicoTuners and the SDR, 8 receivers as 4 x 2 tiles; page 0-2 on top.</summary>
        public void DemoEight(int page)
        {
            _settings.SecondPicoTuner = true;
            _settings.SecondHost = "192.168.1.92";
            _settings.ThirdUnitKind = 2;
            _settings.ThirdUnitSdrReceivers = 4;
            LayoutReceivers();
            CreatePlayers();
            DemoLocked();
            string[] calls = { "GB3HV", "", "M0CKE", "G8GKQ", "", "DH1RK", "G4EWJ", "" };
            for (int rx = 2; rx < 8; rx++)
            {
                bool locked = calls[rx].Length > 0;
                OnStatus(rx, new ReceiverStatus
                {
                    ScanState = locked ? 2 : 0, FrequencyKHz = 10491500 + rx * 750, SymbolRate = rx % 2 == 0 ? 333 : 250,
                    Mer = locked ? (7.5 + rx).ToString("0.0", CultureInfo.InvariantCulture) : "", Margin = locked ? (2.1 + rx / 2.0).ToString("0.0", CultureInfo.InvariantCulture) : "",
                    Service = calls[rx], Provider = "QO-100", Modcod = locked ? "QPSK 2/3" : "", VideoType = locked ? (rx % 3 == 0 ? "H.264" : "H.265") : "", AudioType = locked ? "AAC" : ""
                });
            }
            SelectTile(5);
            ShowTopPage(page);
            UpdateHardwareLabel();
        }

        /// <summary>RX B as a standard-firmware / Winter Hill receiver (IP-mode Signal tab).</summary>
        public void DemoIpReceiver()
        {
            var b = new ReceiverStatus
            {
                ScanState = 2, FrequencyKHz = 10499250, SymbolRate = 333, Mer = "9.1", Margin = "4.3",
                Service = "G1BVI", Provider = "QO-100", Modcod = "QPSK 3/4", VideoType = "H.264", AudioType = "MPA",
                Frame = "L", Pilots = "Y", Lnb = "OFF"
            };
            OnStatus(1, b);
        }

        private static TabControl FindTabs(Control c)
        {
            if (c is TabControl t) return t;
            if (c is Decorator d && d.Child is Control dc) return FindTabs(dc);
            if (c is Panel p) foreach (var ch in p.Children) { var r = FindTabs(ch); if (r != null) return r; }
            if (c is ContentControl cc && cc.Content is Control ccc) return FindTabs(ccc);
            return null;
        }
    }
}
