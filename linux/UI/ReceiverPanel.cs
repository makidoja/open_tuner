using System;
using Avalonia.Threading;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenTuner.Linux.Core;
using OpenTuner.Linux.Player;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// One receiver: header (RX name, mute, volume, snapshot, full screen,
    /// lock badge, service), the video, and underneath the Current /
    /// Tuner Data tabs beside the tune box. Same layout as the Windows
    /// modern UI.
    /// </summary>
    public sealed class ReceiverPanel : Border
    {
        public readonly int Rx;
        public event Action<int, long, int> TuneRequested;       // rx, downlink kHz, SR
        public event Action<int> SnapshotRequested;
        /// <summary>The STREAM badge was clicked: stop the stream (a receiver window goes back to the tuner).</summary>
        public event Action<int> StopStreamRequested;
        private bool _showingStream;
        public event Action<int> FullScreenRequested;
        /// <summary>Open this receiver's video in its own resizable window.</summary>
        public event Action<int> PopOutRequested;
        public event Action<int> HistoryRequested;              // click on MER: Last heard and MER history
        public event Action<int, bool> MuteChanged;
        public event Action<int, int> VolumeChanged;
        public event Action<int, int> RfPortChanged;
        public event Action<int, long> OffsetChanged;            // rx, LO kHz
        /// <summary>5-8 receivers: the tile's header was clicked (its SIGNAL / INFO go in the top panel).</summary>
        public event Action<int> TileSelected;

        private readonly TextBlock _dot, _title, _service, _bigFreq, _merText, _marginText, _data1, _data2;
        /// <summary>A stream's URL under the two columns, wrapped (and selectable) so it is never cut off.</summary>
        private readonly SelectableTextBlock _dataUrl;
        private readonly Button _snapshot, _full, _udp, _record, _info;
        /// <summary>INFO: the info panel (tabs and tune box) hidden for a bigger picture.</summary>
        public event Action<int, bool> InfoToggled;
        private bool _infoHidden, _streamOnly;

        /// <summary>The window plays a network stream: the tune box (FREQ, LO, TUNE) means nothing there and is
        /// hidden, but the info panel stays (its Current tab has the stream's rate, buffer and properties;
        /// INFO hides it, per window).</summary>
        public void SetStreamOnly(bool on)
        {
            if (_streamOnly == on) return;
            _streamOnly = on;
            _tuneBorder.IsVisible = !on;
            ToolTip.SetTip(_service, on ? "Click to choose a stream for RX " + (char)('A' + Rx) : null);
            _service.Cursor = on ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
        }

        /// <summary>Click on the window's dot or letter: what this window does (receiver or stream).</summary>
        public event Action<int, Control> WindowMenuRequested;
        /// <summary>Click on the stream's name ("Choose a stream"): the stream browser, set to this window.</summary>
        public event Action<int> StreamsRequested;
        public bool InfoHidden => _infoHidden;
        public event Action<int> RecordRequested;
        private bool _recording;
        /// <summary>The UDP button: send this receiver's TS to the address in Settings, or stop.</summary>
        public event Action<int> UdpRequested;
        // The speaker is the mute control (no MUTE button): white with sound waves,
        // red with a line through it when muted. Click to toggle.
        private readonly Border _speaker;
        private readonly Avalonia.Controls.Shapes.Path _speakerBody, _speakerWaves, _speakerSlash;
        private readonly Border _lockBadge;
        private TextBlock _pids;
        private readonly TextBlock _lockText;
        private readonly Slider _volume;
        private readonly ProgressBar _merBar, _marginBar;
        private readonly TextBox _freq, _lo;
        private readonly ComboBox _rf;
        private readonly EditCombo _sr;      // pick a rate or type one (kS)
        private readonly Border _videoHost;
        private readonly DockPanel _root;
        private readonly Control _header;
        private readonly Border _tabsBorder, _tuneBorder;
        private readonly Grid _bottom, _side, _tuneGrid;
        private readonly DockPanel _right;
        private readonly Button _tune, _scan;

        /// <summary>SCAN: start or stop this receiver's scan list (right-click: edit the list).</summary>
        public event Action<int> ScanClicked;
        public event Action<int> ScanListRequested;

        /// <summary>The scan's state on the SCAN button: "" stopped, "SCAN 2/5" stepping, "HOLD 2/5" on a signal.</summary>
        public void SetScanState(string state)
        {
            bool on = !string.IsNullOrEmpty(state);
            bool hold = on && state.StartsWith("HOLD", StringComparison.Ordinal);
            _scan.Content = on ? state : "SCAN";
            _scan.Background = LTheme.B(on ? (hold ? LTheme.GreenFill : Color.FromRgb(200, 120, 20)) : LTheme.Surface2);
            _scan.BorderBrush = LTheme.B(on ? (hold ? LTheme.GreenBorder : LTheme.Amber) : LTheme.Border);
        }
        private readonly TextBlock _freqLabel, _loLabel, _srLabel, _rfLabel;
        private bool _quad, _videoOnly, _tile, _selected;
        // ---- 5-8 receivers (tiles, as the Windows 2.0.0): a data line under the header,
        //      "OK" / "TS err n" (after DH1RK's OpenReceiver), and the tabs lent to the top panel.
        private readonly TextBlock _tileData, _streamState;
        private readonly StackPanel _headerStack;
        private readonly Grid _tileRow;
        private readonly TextBlock _warning;

        /// <summary>A line under the header (e.g. the SDR losing samples); null hides it.</summary>
        public void SetWarning(string text)
        {
            bool on = !string.IsNullOrEmpty(text);
            if (_warning.IsVisible != on) _warning.IsVisible = on;
            if (on && _warning.Text != text) { _warning.Text = text; ToolTip.SetTip(_warning, text); }
        }
        private Grid _headerGrid;
        private TabItem _tabCurrent, _tabTs, _tabData, _tabSignal, _tabPids;
        private Control _current, _data, _pidsView;
        private bool _lent;
        private long _lastErrors;
        private DateTime _errorsAt = DateTime.MinValue;
        private TabControl _tabs;
        private readonly SignalMeterView _signal;
        private readonly TsInfoView _tsInfo;
        private bool _muted;

        public event Action<int> ExitFullScreenRequested;
        private readonly Border _exitStrip;
        public Control Header { get; }
        public Control Bottom { get; }
        public Border VideoArea => _videoHost;

        // Terrestrial DATV uses higher rates (e.g. 4000 kS repeaters in VK); any rate can also be typed.
        public static readonly int[] SymbolRates = { 33, 66, 125, 250, 333, 500, 1000, 1500, 2000, 3000, 4000 };

        public ReceiverPanel(int rx)
        {
            Rx = rx;
            Background = LTheme.B(LTheme.Surface);
            CornerRadius = new CornerRadius(4);
            Padding = new Thickness(10, 8, 10, 10);

            // ---- header
            // "● A": dot and letter in the receiver's colour in every layout (lock is on the LOCKED badge).
            _dot = new TextBlock { Text = "●", FontSize = 14, Foreground = LTheme.B(QuickTuneView.ReceiverColour(rx)), VerticalAlignment = VerticalAlignment.Center };
            _title = new TextBlock { Text = ((char)('A' + rx)).ToString(), FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(QuickTuneView.ReceiverColour(rx)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
            _tileData = new TextBlock { FontSize = 11.5, Foreground = LTheme.B(LTheme.Muted), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 4), IsVisible = false, Text = "—" };
            _streamState = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), Text = "" };
            ToolTip.SetTip(_streamState, "The TS: OK while it comes in clean, \"TS err n\" for 10 s after new TS errors (the count since tuning)");
            _speakerBody = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M1,8 L5,8 L11,3 L11,19 L5,14 L1,14 Z"), Fill = LTheme.B(LTheme.Text), Stretch = Stretch.None
            };
            _speakerWaves = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M14,8 Q16,11 14,14 M16.5,5.5 Q21,11 16.5,16.5"),
                Stroke = LTheme.B(LTheme.Text), StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round, Stretch = Stretch.None
            };
            _speakerSlash = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M1,21 L21,1"), Stroke = LTheme.B(LTheme.Red), StrokeThickness = 2.2,
                StrokeLineCap = PenLineCap.Round, Stretch = Stretch.None, IsVisible = false
            };
            var glyph = new Grid { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyph.Children.Add(_speakerBody); glyph.Children.Add(_speakerWaves); glyph.Children.Add(_speakerSlash);
            _speaker = new Border
            {
                Child = glyph, Width = 34, Height = 30, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5),
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
            };
            ToolTip.SetTip(_speaker, "Mute / unmute");
            _speaker.PointerPressed += (s, e) => SetMuted(!_muted, true);
            _speaker.PointerEntered += (s, e) => _speaker.Background = LTheme.B(LTheme.Surface2);
            _speaker.PointerExited += (s, e) => _speaker.Background = Brushes.Transparent;
            _volume = new Slider { Minimum = 0, Maximum = 100, Value = 70, Width = 100, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
            // The Fluent slider draws its thumb ~8 px below its middle: lift it level with the buttons.
            _volume.RenderTransform = new Avalonia.Media.TranslateTransform(0, -8);
            _volume.PropertyChanged += (s, e) => { if (e.Property == RangeBase.ValueProperty) VolumeChanged?.Invoke(Rx, (int)_volume.Value); };
            // RECORD: the transport stream to a .ts file (R over the video, as Windows' Shift+R).
            _record = LTheme.Button("\u25CF REC");
            _record.Click += (s, e) => RecordRequested?.Invoke(Rx);
            _record.Margin = new Thickness(0, 2, 4, 2);
            ToolTip.SetTip(_record, "Record this receiver's transport stream to a .ts file (R over the video).  Files: SNAPSHOTS folder");
            PaintRecord();
            _info = LTheme.Button("INFO");
            _info.MinWidth = 46;
            _info.Margin = new Thickness(0, 2, 4, 2);
            ToolTip.SetTip(_info, "Show / hide this receiver's info panel (tabs and tune box) for a bigger picture");
            _info.Click += (s, e) => { SetInfoHidden(!_infoHidden); InfoToggled?.Invoke(Rx, _infoHidden); };
            _snapshot = LTheme.Button("SNAPSHOT");
            _snapshot.Click += (s, e) => SnapshotRequested?.Invoke(Rx);
            _udp = LTheme.Button("UDP");
            _udp.MinWidth = 46;
            _udp.Click += (s, e) => UdpRequested?.Invoke(Rx);
            ToolTip.SetTip(_udp, "Stream output: send this receiver's transport stream by UDP (address and port: Settings)");
            _full = LTheme.Button("");
            _full.Content = FullScreenIcon();
            _full.MinWidth = 36;
            ToolTip.SetTip(_full, "Full screen (Esc to exit).  Shift+click or right-click: pop-out window you can resize");
            _full.Click += (s, e) =>
            {
                bool shift = _lastModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
                if (shift) PopOutRequested?.Invoke(Rx); else FullScreenRequested?.Invoke(Rx);
            };
            _full.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent,
                (object s, Avalonia.Input.PointerPressedEventArgs e) => _lastModifiers = e.KeyModifiers,
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            var fullMenu = new ContextMenu();
            var miFull = new MenuItem { Header = "Full screen" };
            miFull.Click += (s, e) => FullScreenRequested?.Invoke(Rx);
            var miPop = new MenuItem { Header = "Pop-out window (resizable)" };
            miPop.Click += (s, e) => PopOutRequested?.Invoke(Rx);
            fullMenu.Items.Add(miFull);
            fullMenu.Items.Add(miPop);
            _full.ContextMenu = fullMenu;
            _lockText = new TextBlock { Text = "NO LOCK", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _lockBadge = new Border { Child = _lockText, Background = LTheme.B(LTheme.Surface2), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), MinWidth = 86, Margin = new Thickness(8, 0, 10, 0) };
            _service = new TextBlock { Text = "", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,*,Auto"), Height = 34, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var lbl in new[] { _dot, _title })
            {
                lbl.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
                ToolTip.SetTip(lbl, "Click: what RX " + (char)('A' + rx) + " does (receiver or stream), or choose a stream for it");
                lbl.PointerPressed += (s, e) => { e.Handled = true; WindowMenuRequested?.Invoke(Rx, _title); };
            }
            _service.PointerPressed += (s, e) => { if (_streamOnly && !_tile) { e.Handled = true; StreamsRequested?.Invoke(Rx); } };
            Add(header, _dot, 0); Add(header, _title, 1); Add(header, _speaker, 2); Add(header, _volume, 3);
            _lockBadge.PointerPressed += (s, e) => { if (_showingStream) StopStreamRequested?.Invoke(Rx); };
            var recSnap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            recSnap.Children.Add(_record); recSnap.Children.Add(_snapshot);
            var udpInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Detach(_udp);
            udpInfo.Children.Add(_udp); udpInfo.Children.Add(_full); udpInfo.Children.Add(_info);
            // The callsign, then TXT when the station sends a programme guide (EIT).
            _txt = new Border
            {
                Background = LTheme.B(Color.FromRgb(200, 150, 20)), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0),
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
                Child = new TextBlock { Text = "TXT", FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Brushes.Black }
            };
            ToolTip.SetTip(_txt, "This station sends a programme guide (EIT): it scrolls under the picture. Click to hide it (it stays in the PIDs tab)");
            _txt.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            _txt.PointerPressed += (o, e) =>
            {
                // TXT clicked off: the guide line stays hidden for this receiver until TXT is clicked again.
                _guideHidden = !_guideHidden;
                Serilog.Log.Information("RX {Rx}: programme guide line {State} (TXT)", (char)('A' + Rx), _guideHidden ? "off" : "on");
                _txt.Background = LTheme.B(_guideHidden ? Color.FromRgb(70, 80, 92) : Color.FromRgb(200, 150, 20));
                ToolTip.SetTip(_txt, _guideHidden
                    ? "This station sends a programme guide (EIT). Click to show it under the picture again (it is also in the PIDs tab)"
                    : "This station sends a programme guide (EIT): it scrolls under the picture. Click to hide it (it stays in the PIDs tab)");
                ShowGuide(_lastPsi);
                e.Handled = true;
            };
            var serviceDock = new DockPanel { LastChildFill = false, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_service, Dock.Left); DockPanel.SetDock(_txt, Dock.Left);
            serviceDock.Children.Add(_service); serviceDock.Children.Add(_txt);
            Add(header, recSnap, 4); Add(header, udpInfo, 5); Add(header, _lockBadge, 7); Add(header, serviceDock, 8); Add(header, _streamState, 9);
            _udp.Margin = new Thickness(0, 2, 4, 2);
            _speaker.Margin = new Thickness(0, 2, 0, 2);
            _snapshot.Margin = new Thickness(4, 2, 4, 2);
            _full.Margin = new Thickness(0, 2, 0, 2);
            // Header + (tiles) the data line; a click on it in tile mode picks this receiver.
            _headerStack = new StackPanel { Background = Brushes.Transparent };
            _headerStack.Children.Add(header);
            _tileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), IsVisible = false };
            _tileRow.Children.Add(_tileData);
            _headerStack.Children.Add(_tileRow);
            _warning = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Amber), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 4), IsVisible = false };
            _headerStack.Children.Add(_warning);
            _headerStack.PointerPressed += (s, e) => { if (_tile) TileSelected?.Invoke(Rx); };
            Header = _headerStack;
            _headerGrid = header;

            // ---- video
            _videoHost = new Border { Background = Brushes.Black, MinHeight = 120, ClipToBounds = true };
            // The picture, and under it (not over it: the video is a native window) the programme guide line.
            _guideText = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(Color.FromRgb(255, 200, 40)), VerticalAlignment = VerticalAlignment.Center };
            _guideCanvas = new Canvas { Height = 22, ClipToBounds = true };
            _guideCanvas.Children.Add(_guideText);
            Canvas.SetTop(_guideText, 1);
            _guideBar = new Border
            {
                Height = 22, Background = LTheme.B(Color.FromRgb(28, 22, 6)), BorderBrush = LTheme.B(Color.FromRgb(90, 70, 20)),
                BorderThickness = new Thickness(0, 1, 0, 0), ClipToBounds = true, IsVisible = false, Child = _guideCanvas
            };
            _guideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _guideTimer.Tick += (s, e) => ScrollGuide();
            _videoSlot = new Border { Background = Brushes.Black };
            var videoDock = new DockPanel();
            DockPanel.SetDock(_guideBar, Dock.Bottom);
            videoDock.Children.Add(_guideBar);
            videoDock.Children.Add(_videoSlot);
            _videoHost.Child = videoDock;

            // ---- Current tab
            _bigFreq = new TextBlock { Text = "— MHz", FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), TextTrimming = TextTrimming.CharacterEllipsis };
            _merText = LTheme.Label("MER  — dB", 14, true, LTheme.Text);
            _merText.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            ToolTip.SetTip(_merText, "Click: Last heard and the MER history of the last 10 minutes");
            _merText.PointerPressed += (o, e) => HistoryRequested?.Invoke(Rx);
            _marginText = LTheme.Label("Margin  — dB", 14, true, LTheme.Text);
            _merBar = Bar(LTheme.Accent);
            _marginBar = Bar(LTheme.Green);
            var current = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*"), RowDefinitions = new RowDefinitions("Auto,34,34"), Margin = new Thickness(10, 6, 10, 6) };
            Grid.SetColumnSpan(_bigFreq, 2);
            current.Children.Add(_bigFreq);
            Place(current, _merText, 1, 0); Place(current, _merBar, 1, 1);
            Place(current, _marginText, 2, 0); Place(current, _marginBar, 2, 1);

            // ---- Tuner Data tab
            _data1 = new TextBlock { FontSize = 11.5, Foreground = LTheme.B(LTheme.Text), LineHeight = 16, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            _data2 = new TextBlock { FontSize = 11.5, Foreground = LTheme.B(LTheme.Text), LineHeight = 16, TextTrimming = TextTrimming.CharacterEllipsis };
            _dataUrl = new SelectableTextBlock { FontSize = 11.5, Foreground = LTheme.B(LTheme.Text), LineHeight = 16, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
            var data = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(10, 6) };
            Place(data, _data1, 0, 0); Place(data, _data2, 0, 1);
            Grid.SetColumnSpan(_dataUrl, 2);
            Place(data, _dataUrl, 1, 0);

            _current = current;
            _data = data;
            _pidsView = new ScrollViewer { Content = _pids = new TextBlock { FontFamily = new FontFamily("DejaVu Sans Mono, Monospace"), FontSize = 11, Foreground = LTheme.B(LTheme.Text), LineHeight = 15, Margin = new Thickness(10, 6), Text = "Waiting for the PAT…" } };
            var tabs = _tabs = new TabControl
            {
                Items =
                {
                    (_tabCurrent = new TabItem { Header = Tab("Current"), Content = current }),
                    (_tabTs = new TabItem { Header = Tab("TS Info"), Content = _tsInfo = new TsInfoView() }),
                    (_tabData = new TabItem { Header = Tab("Tuner Data"), Content = data }),
                    (_tabSignal = new TabItem { Header = Tab("Signal"), Content = _signal = new SignalMeterView(rx) }),
                    (_tabPids = new TabItem { Header = Tab("PIDs"), Content = _pidsView })
                },
                Background = LTheme.B(Color.FromRgb(10, 23, 38)),
                Padding = new Thickness(0)
            };
            var tabsBorder = _tabsBorder = new Border { Child = tabs, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1), Background = LTheme.B(Color.FromRgb(10, 23, 38)) };

            // ---- tune box
            _freq = LTheme.TextBox(); ToolTip.SetTip(_freq, "Downlink frequency, MHz");
            _lo = LTheme.TextBox(); ToolTip.SetTip(_lo, "LNB LO, MHz");
            _sr = new EditCombo { MinHeight = 28, VerticalAlignment = VerticalAlignment.Center };
            foreach (int s in SymbolRates) _sr.Items.Add(s.ToString(CultureInfo.InvariantCulture));
            _sr.Box.KeyDown += (s, e) => { if (e.Key == Avalonia.Input.Key.Enter) RequestTune(); };
            _rf = LTheme.Combo();
            _rf.Items.Add("RF A"); _rf.Items.Add("RF B");
            _rf.SelectionChanged += (s, e) => { if (_rf.SelectedIndex >= 0 && !_updating) RfPortChanged?.Invoke(Rx, _rf.SelectedIndex); };
            _lo.LostFocus += (s, e) => { long lo; if (TryMHzToKHz(_lo.Text, out lo)) OffsetChanged?.Invoke(Rx, lo); };
            var tune = _tune = LTheme.Button("TUNE", true);
            _scan = LTheme.Button("SCAN");
            ToolTip.SetTip(_scan, "Scan this receiver's channel list (TUNE stops it). Right-click to edit the list.");
            _scan.Click += (s, e) => ScanClicked?.Invoke(Rx);
            _scan.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent,
                (object s, Avalonia.Input.PointerReleasedEventArgs e) => { if (e.InitialPressMouseButton == Avalonia.Input.MouseButton.Right) { e.Handled = true; ScanListRequested?.Invoke(Rx); } },
                Avalonia.Interactivity.RoutingStrategies.Bubble, true);   // once (Tunnel as well ran it twice: two editors)
            tune.Click += (s, e) => RequestTune();
            _freq.KeyDown += (s, e) => { if (e.Key == Avalonia.Input.Key.Enter) RequestTune(); };

            var tuneGrid = _tuneGrid = new Grid();
            _freqLabel = SmallLabel("FREQ"); _loLabel = SmallLabel("LO"); _srLabel = SmallLabel("SR"); _rfLabel = SmallLabel("RF INPUT");
            foreach (var c in new Control[] { _freqLabel, _loLabel, _srLabel, _rfLabel, _freq, _lo, _sr, _rf, tune, _scan }) tuneGrid.Children.Add(c);
            ArrangeTuneBox(false);
            var tuneBorder = _tuneBorder = new Border { Child = tuneGrid, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1), Background = LTheme.B(Color.FromRgb(10, 23, 38)), Margin = new Thickness(8, 0, 0, 0) };

            var bottom = _bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 172, Margin = new Thickness(0, 8, 0, 0) };
            Bottom = bottom;
            // Four receivers: tabs and tune box in a column left of the video (as Windows).
            _side = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Width = 330, Margin = new Thickness(0, 0, 10, 0) };
            _right = new DockPanel();
            _header = header;

            // Shown only in full screen, above the video: a way out with the mouse
            // (the native video window can take the keyboard on some desktops).
            var exitButton = LTheme.Button("✕  EXIT FULL SCREEN  (Esc / F11)");
            exitButton.Height = 26; exitButton.FontSize = 11.5;
            exitButton.Click += (s, e) => ExitFullScreenRequested?.Invoke(Rx);
            _exitStrip = new Border
            {
                Child = exitButton, IsVisible = false, Background = Brushes.Black,
                Padding = new Thickness(0, 2), HorizontalAlignment = HorizontalAlignment.Stretch
            };
            exitButton.HorizontalAlignment = HorizontalAlignment.Center;

            _root = new DockPanel();
            DockPanel.SetDock(_exitStrip, Dock.Top);
            DockPanel.SetDock(_headerStack, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            DockPanel.SetDock(_side, Dock.Left);
            Child = _root;
            Arrange(false);
        }

        private static TextBlock SmallLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 10, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1, 0, 0, 1) };
        }

        private static void Detach(Control c)
        {
            var p = c.Parent as Panel;
            if (p != null) p.Children.Remove(c);
            var b = c.Parent as Decorator;
            if (b != null) b.Child = null;
            var cc = c.Parent as ContentControl;
            if (cc != null) cc.Content = null;
        }

        /// <summary>Normal: header, video, tabs + tune box underneath. Quad: tabs + tune box left, header + video right.</summary>
        private void Arrange(bool quad)
        {
            foreach (var c in new Control[] { _exitStrip, _headerStack, _videoHost, _tabsBorder, _tuneBorder, _bottom, _side, _right }) Detach(c);
            Grid.SetRow(_tabsBorder, 0); Grid.SetColumn(_tabsBorder, 0);
            _tileData.IsVisible = _tile;
            _tileRow.IsVisible = _tile;
            // OK / TS err n: end of the header, or (tiles) end of the data line under the full screen button.
            Detach(_streamState);
            if (_tile) { Grid.SetColumn(_streamState, 1); _tileRow.Children.Add(_streamState); }
            else { Grid.SetColumn(_streamState, 9); _headerGrid.Children.Add(_streamState); }
            _headerStack.Cursor = _tile ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
            ToolTip.SetTip(_headerStack, _tile ? "Click: this receiver's SIGNAL and INFO in the top panel" : null);
            _info.IsVisible = !_tile;
            if (_tile || _infoHidden)
            {
                // 5-8 receivers: header, data line and the video; the tabs and tune box are lent to the top panel.
                _root.Children.Add(_exitStrip);
                _root.Children.Add(_headerStack);
                _root.Children.Add(_videoHost);
                _side.IsVisible = _bottom.IsVisible = false;
                return;
            }
            _side.IsVisible = quad && !_videoOnly;
            _bottom.IsVisible = !quad && !_videoOnly;
            if (quad)
            {
                Grid.SetRow(_tuneBorder, 1); Grid.SetColumn(_tuneBorder, 0);
                _tuneBorder.Margin = new Thickness(0, 8, 0, 0);
                _side.Children.Add(_tabsBorder);
                _side.Children.Add(_tuneBorder);
                _right.Children.Add(_headerStack);
                _right.Children.Add(_videoHost);
                _root.Children.Add(_exitStrip);
                _root.Children.Add(_side);
                _root.Children.Add(_right);
            }
            else
            {
                Grid.SetRow(_tuneBorder, 0); Grid.SetColumn(_tuneBorder, 1);
                _tuneBorder.Margin = new Thickness(8, 0, 0, 0);
                _bottom.Children.Add(_tabsBorder);
                _bottom.Children.Add(_tuneBorder);
                _root.Children.Add(_exitStrip);
                _root.Children.Add(_headerStack);
                _root.Children.Add(_bottom);
                _root.Children.Add(_videoHost);
            }
            ArrangeTuneBox(quad);
            // Quad: compact tab headers so all four fit on one line in the narrow column.
            foreach (var item in _tabs.Items)
            {
                var ti = item as TabItem;
                if (ti == null) continue;
                ti.Padding = quad ? new Thickness(7, 0) : new Thickness(12, 0);
                ti.MinHeight = quad ? 30 : 40;
                var tb = ti.Header as TextBlock;
                if (tb != null) tb.FontSize = quad ? 11.5 : 12.5;
            }
            _side.IsVisible = quad && !_videoOnly;
            _bottom.IsVisible = !quad && !_videoOnly;
        }

        /// <summary>
        /// Normal: freq / LO / SR+RF / TUNE in a narrow column.
        /// Quad: two labelled rows, FREQ LO TUNE and SR RF INPUT (as Windows).
        /// </summary>
        private void ArrangeTuneBox(bool quad)
        {
            var g = _tuneGrid;
            foreach (var c in new Control[] { _freqLabel, _loLabel, _srLabel, _rfLabel }) c.IsVisible = quad;
            if (quad)
            {
                g.Width = double.NaN;
                g.Margin = new Thickness(8, 2, 8, 6);
                g.RowDefinitions = new RowDefinitions("16,32,16,32");
                g.ColumnDefinitions = new ColumnDefinitions("*,*,84");
                Pos(_freqLabel, 0, 0, 1); Pos(_loLabel, 0, 1, 1);
                // As Windows: SCAN beside LO, TUNE beside RF INPUT.
                Pos(_freq, 1, 0, 1); Pos(_lo, 1, 1, 1); Pos(_scan, 1, 2, 1);
                Pos(_srLabel, 2, 0, 1); Pos(_rfLabel, 2, 1, 1);
                Pos(_sr, 3, 0, 1); Pos(_rf, 3, 1, 1); Pos(_tune, 3, 2, 1);
                _scan.Width = double.NaN; _scan.HorizontalAlignment = HorizontalAlignment.Stretch;
                _scan.Margin = new Thickness(4, 1, 0, 1);
                _freq.Margin = new Thickness(0, 1, 4, 1); _lo.Margin = new Thickness(4, 1, 4, 1);
                _sr.Margin = new Thickness(0, 1, 4, 1); _rf.Margin = new Thickness(4, 1, 4, 1);
                _tune.Width = double.NaN; _tune.HorizontalAlignment = HorizontalAlignment.Stretch;
                _tune.Margin = new Thickness(4, 1, 0, 1);
            }
            else
            {
                g.Width = 190;
                g.Margin = new Thickness(8, 6);
                g.RowDefinitions = new RowDefinitions("34,34,34,38");
                g.ColumnDefinitions = new ColumnDefinitions("*,*");
                Pos(_freq, 0, 0, 2); Pos(_lo, 1, 0, 2);
                Pos(_sr, 2, 0, 1); Pos(_rf, 2, 1, 1);
                Pos(_scan, 3, 0, 1); Pos(_tune, 3, 1, 1);
                _sr.Margin = new Thickness(0, 3, 3, 3); _rf.Margin = new Thickness(3, 3, 0, 3);
                _freq.Margin = _lo.Margin = new Thickness(0, 3);
                _tune.HorizontalAlignment = HorizontalAlignment.Stretch; _tune.Width = double.NaN; _tune.Margin = new Thickness(3, 6, 0, 0);
                _scan.HorizontalAlignment = HorizontalAlignment.Stretch; _scan.Width = double.NaN; _scan.Margin = new Thickness(0, 6, 3, 0);
            }
        }

        private static void Pos(Control c, int row, int col, int span)
        {
            Grid.SetRow(c, row); Grid.SetColumn(c, col); Grid.SetColumnSpan(c, span);
        }

        private bool _updating;

        /// <summary>Four corner brackets (the font has no full-screen glyph).</summary>
        private static Control FullScreenIcon()
        {
            var geo = Geometry.Parse("M0,5 L0,0 L5,0 M9,0 L14,0 L14,5 M14,9 L14,14 L9,14 M5,14 L0,14 L0,9");
            return new Avalonia.Controls.Shapes.Path
            {
                Data = geo, Stroke = LTheme.B(LTheme.Text), StrokeThickness = 2,
                Width = 14, Height = 14, Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }

        /// <summary>Four receivers (2 x 2): shorter tabs / tune box so the video keeps its share.</summary>
        public void SetQuad(bool quad)
        {
            _videoHost.MinHeight = quad ? 60 : 120;
            if (quad == _quad) return;
            _quad = quad;
            Arrange(quad);
        }

        /// <summary>1, 2, 4 (2 x 2, tabs left of the video) or 5-8 receivers (4 x 2 tiles).</summary>
        public void SetLayout(int windows)
        {
            bool tile = windows > 4;
            if (tile != _tile)
            {
                if (!tile) ReturnDetails();
                _tile = tile;
                _quad = !tile && windows == 4;
                _videoHost.MinHeight = _quad ? 60 : 120;
                Arrange(_quad);
            }
            else SetQuad(!tile && windows == 4);
            if (tile) { _videoHost.MinHeight = 40; SetCompact(true); _udp.IsVisible = false; _title.FontSize = 15; }
            else { _udp.IsVisible = true; _title.FontSize = 18; }
            _title.Foreground = LTheme.B(QuickTuneView.ReceiverColour(Rx));
            SetSelected(_selected && tile);
        }

        public bool IsTile => _tile;

        /// <summary>Tiles: the picked receiver has a frame in its colour.</summary>
        public void SetSelected(bool on)
        {
            _selected = on;
            BorderBrush = on && _tile ? LTheme.B(QuickTuneView.ReceiverColour(Rx)) : null;
            BorderThickness = on && _tile ? new Thickness(2) : new Thickness(0);
            _headerStack.Background = on && _tile ? LTheme.B(LTheme.Surface2) : Brushes.Transparent;
        }

        /// <summary>
        /// Tiles: this receiver's tabs for the top panel. 1: SIGNAL (Tuner Data and Signal side by side);
        /// 2: INFO (Current, TS Info and PIDs, and the tune box). The controls move; ReturnDetails gives them back.
        /// </summary>
        public Control LendDetails(int page)
        {
            ReturnDetails();
            _lent = true;
            foreach (var ti in new[] { _tabCurrent, _tabTs, _tabData, _tabSignal, _tabPids }) ti.Content = null;
            Detach(_tuneBorder);
            Control[] parts = page == 1 ? new Control[] { _data, _signal } : new Control[] { _current, _tsInfo, _pidsView, _tuneBorder };
            string[] cols = page == 1 ? new[] { "*", "*" } : new[] { "*", "*", "*", "Auto" };
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", cols)) };
            for (int i = 0; i < parts.Length; i++)
            {
                var box = new Border
                {
                    Child = parts[i], BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1),
                    Background = LTheme.B(Color.FromRgb(10, 23, 38)), Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0)
                };
                if (parts[i] == _tuneBorder) { _tuneBorder.Margin = new Thickness(0); ArrangeTuneBox(true); box.Width = 300; box.VerticalAlignment = VerticalAlignment.Top; }
                Grid.SetColumn(box, i);
                g.Children.Add(box);
            }
            return g;
        }

        /// <summary>The lent tabs back where they belong.</summary>
        public void ReturnDetails()
        {
            if (!_lent) return;
            _lent = false;
            foreach (var c in new Control[] { _current, _tsInfo, _data, _signal, _pidsView, _tuneBorder }) Detach(c);
            _tabCurrent.Content = _current; _tabTs.Content = _tsInfo; _tabData.Content = _data;
            _tabSignal.Content = _signal; _tabPids.Content = _pidsView;
            if (!_tile) { bool q = _quad; Arrange(q); }
        }

        /// <summary>Quad mode: width of the tabs / tune column (narrower on small screens).</summary>
        public void SetSideWidth(double width) { _side.Width = width; }

        /// <summary>The UDP button lit while this receiver's TS is being sent, with where to.</summary>
        public void SetUdp(bool on, string target)
        {
            LTheme.Paint(_udp, on ? LTheme.GreenFill : LTheme.Surface2, on ? LTheme.GreenBorder : LTheme.Border);
            ToolTip.SetTip(_udp, on ? "Streaming this receiver's TS to udp://" + target + "  (click to stop)"
                                    : "Stream output: send this receiver's transport stream by UDP (address and port: Settings)");
        }

        /// <summary>Narrow panels: shorter volume slider so the lock badge and callsign fit.</summary>
        public void SetCompact(bool compact)
        {
            _volume.Width = compact ? 64 : 100;
            _lockBadge.MinWidth = compact ? 72 : 86;
            _snapshot.Content = compact ? "SNAP" : "SNAPSHOT";
        }

        private static TextBlock Tab(string text) { return new TextBlock { Text = text, FontSize = 12.5 }; }
        private static void Add(Grid g, Control c, int col) { Grid.SetColumn(c, col); g.Children.Add(c); }
        private static void Place(Grid g, Control c, int row, int col) { Grid.SetRow(c, row); Grid.SetColumn(c, col); g.Children.Add(c); }

        private static ProgressBar Bar(Color c)
        {
            return new ProgressBar { Minimum = 0, Maximum = 100, Height = 14, MinWidth = 0, MinHeight = 0, Foreground = LTheme.B(c), Background = LTheme.B(LTheme.Surface2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        }

        private Avalonia.Input.KeyModifiers _lastModifiers;

        public void SetPlayerView(Control view)
        {
            _videoSlot.Child = view;
        }

        // ---- programme guide (EIT): TXT in the header and a scrolling line under the picture (as Windows)
        private Border _txt, _guideBar, _videoSlot;
        private bool _guideHidden;
        private TsPsi _lastPsi;
        private Canvas _guideCanvas;
        private TextBlock _guideText;
        private DispatcherTimer _guideTimer;
        private double _guideX;

        private static string GuideLine(TsPsi p)
        {
            if (p == null || !p.Now.Known || (DateTime.UtcNow - p.EitSeenUtc).TotalSeconds > 30) return "";
            string t = p.Now.Title;
            if (p.Now.Text.Length > 0 && p.Now.Text != p.Now.Title) t += "   —   " + p.Now.Text;
            if (p.Next.Known) t += "   ·   Next: " + p.Next.Title;
            return t.Replace("\r", " ").Replace("\n", " ");
        }

        private void ShowGuide(TsPsi p)
        {
            _lastPsi = p;
            string line = GuideLine(p);
            bool sent = line.Length > 0;               // the station sends a guide: TXT shows
            bool on = sent && !_guideHidden;           // and the line under the picture, unless TXT is off
            if (_txt.IsVisible != sent || _guideBar.IsVisible != on)
                Serilog.Log.Information("RX {Rx}: programme guide {State}{Line}", (char)('A' + Rx), on ? "shown: " : sent ? "line off (TXT)" : "gone", on ? line : "");
            _txt.IsVisible = sent;
            _guideBar.IsVisible = on;
            if (!on) { _guideTimer.Stop(); _guideText.Text = ""; return; }
            if (_guideText.Text != line)
            {
                _guideText.Text = line;
                _guideX = _guideCanvas.Bounds.Width > 0 ? _guideCanvas.Bounds.Width : 6;
            }
            if (!_guideTimer.IsEnabled) _guideTimer.Start();
        }

        /// <summary>Right to left when it doesn't fit; still when it does.</summary>
        private void ScrollGuide()
        {
            double w = _guideCanvas.Bounds.Width, tw = _guideText.Bounds.Width;
            if (w <= 0 || tw <= 0) return;
            if (tw <= w - 12) { Canvas.SetLeft(_guideText, 6); return; }
            _guideX -= 1.5;
            if (_guideX < -(tw + 80)) _guideX = w;
            Canvas.SetLeft(_guideText, _guideX);
        }

        /// <summary>While the video is in a pop-out window: a note in its place (click brings it back).</summary>
        public void ShowPoppedOut(Action bringBack)
        {
            var note = new TextBlock
            {
                Text = "RX " + (char)('A' + Rx) + " is in its own window\nclick here to bring it back",
                TextAlignment = TextAlignment.Center,
                Foreground = LTheme.B(LTheme.Muted),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var box = new Border { Background = LTheme.B(Color.FromRgb(12, 16, 22)), Child = note, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
            box.PointerPressed += (s, e) => bringBack();
            _videoSlot.Child = box;
        }

        /// <summary>Fill the tune box from settings.</summary>
        public void LoadTuning(long downlinkKHz, int sr, long offsetKHz, int rfPort)
        {
            _updating = true;
            _freq.Text = (downlinkKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
            _lo.Text = (offsetKHz / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            _sr.Text = sr.ToString(CultureInfo.InvariantCulture);
            _rf.SelectedIndex = Math.Max(0, Math.Min(1, rfPort));
            _updating = false;
        }

        /// <summary>The rate picked or typed: 1 to 9000 kS ("4000", "4000 kS").</summary>
        private bool TrySymbolRate(out int sr)
        {
            string text = (_sr.Text ?? "").Trim();
            text = text.Replace("kS", "").Replace("KS", "").Replace("ks", "").Trim();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out sr) && sr >= 1 && sr <= 9000;
        }

        private void RequestTune()
        {
            long khz;
            int sr;
            if (!TryMHzToKHz(_freq.Text, out khz) || khz < 100000) { _freq.Focus(); return; }
            if (!TrySymbolRate(out sr)) { _sr.Box.Focus(); return; }
            long lo;
            if (TryMHzToKHz(_lo.Text, out lo)) OffsetChanged?.Invoke(Rx, lo);
            TuneRequested?.Invoke(Rx, khz, sr);
        }

        public static bool TryMHzToKHz(string text, out long khz)
        {
            khz = 0;
            double mhz;
            string t = (text ?? "").Trim().Replace(",", ".").Replace("MHz", "").Replace("mhz", "").Trim();
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out mhz) || mhz < 0 || mhz > 100000) return false;
            khz = (long)Math.Round(mhz * 1000);
            return true;
        }

        public bool Muted => _muted;

        public void SetMuted(bool muted, bool raise)
        {
            _muted = muted;
            var colour = LTheme.B(muted ? LTheme.Red : LTheme.Text);
            _speakerBody.Fill = colour;
            _speakerWaves.IsVisible = !muted;
            _speakerSlash.IsVisible = muted;
            if (raise) MuteChanged?.Invoke(Rx, muted);
        }

        public void SetVolume(int v) { _volume.Value = Math.Max(0, Math.Min(100, v)); }

        /// <summary>1-4 receivers: the info panel hidden (header and picture only) or shown.</summary>
        public void SetInfoHidden(bool hidden)
        {
            _infoHidden = hidden;
            LTheme.Paint(_info, hidden ? LTheme.Surface2 : LTheme.Accent, hidden ? LTheme.Border : LTheme.Accent);
            if (!_tile) { bool q = _quad; Arrange(q); }
        }

        /// <summary>RECORD on: red, with the time.</summary>
        public void SetRecording(bool on, string text = null)
        {
            _recording = on;
            PaintRecord(text);
        }

        private void PaintRecord(string text = null)
        {
            _record.Content = _recording ? (text ?? "\u25CF REC") : "\u25CF REC";
            LTheme.Paint(_record, _recording ? Color.FromRgb(150, 30, 30) : LTheme.Surface2, _recording ? Color.FromRgb(235, 64, 64) : LTheme.Border);
            _record.Foreground = _recording ? Brushes.White : LTheme.B(Color.FromRgb(235, 64, 64));
        }

        /// <summary>Show a status update.</summary>
        public void ShowStatus(ReceiverStatus st, bool connected)
        {
            _showingStream = st.StreamState != null && !string.IsNullOrEmpty(st.StreamUrl);
            _lockBadge.Cursor = _showingStream ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
            ToolTip.SetTip(_lockBadge, _showingStream ? "Click to stop the stream" : null);
            if (st.StreamState != null) { ShowStream(st, connected); return; }
            TuneBoxForStream(false);
            _signal.SetStreamMode(false);
            bool locked = connected && st.Locked;

            _lockText.Text = !connected ? "OFFLINE" : locked ? "● LOCKED" : st.ScanState == 1 ? "HEADER" : "NO LOCK";
            _lockText.Foreground = LTheme.B(locked ? LTheme.Green : LTheme.Muted);
            _lockBadge.Background = LTheme.B(locked ? LTheme.GreenFill : LTheme.Surface2);
            _service.Text = locked ? (st.Service ?? "").Trim() : connected ? "Waiting" : "";

            _bigFreq.Text = st.FrequencyKHz > 0 ? (st.FrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " MHz" : "— MHz";
            double mer = 0, margin = 0;
            bool hasMer = locked && double.TryParse(st.Mer, NumberStyles.Float, CultureInfo.InvariantCulture, out mer);
            bool hasMargin = locked && double.TryParse(st.Margin, NumberStyles.Float, CultureInfo.InvariantCulture, out margin);
            if (!hasMer) mer = 0;
            if (!hasMargin) margin = 0;
            _merText.Text = "MER  " + (hasMer ? mer.ToString("0.0", CultureInfo.InvariantCulture) : "—") + " dB";
            _marginText.Text = "Margin  " + (hasMargin ? margin.ToString("0.0", CultureInfo.InvariantCulture) : "—") + " dB";
            _merBar.Value = Math.Max(0, Math.Min(100, mer / 20.0 * 100));
            _marginBar.Value = Math.Max(0, Math.Min(100, margin / 15.0 * 100));

            if (connected) { _signal.Update(st); _tsInfo.UpdateStatus(st); }
            else _signal.Clear();

            _tileData.Text = !connected ? "Offline" : !locked ? (st.FrequencyKHz > 0 ? (st.FrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " MHz  ·  " : "") + (st.ScanState == 1 ? "header" : "no lock")
                : "MER " + (hasMer ? mer.ToString("0.0", CultureInfo.InvariantCulture) : "—") + "  ·  D " + (hasMargin ? margin.ToString("0.0", CultureInfo.InvariantCulture) : "—") +
                  "  ·  " + (st.FrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + "  ·  " + (st.SymbolRate > 0 ? st.SymbolRate + " kS" : "—") +
                  (string.IsNullOrWhiteSpace(st.Modcod) ? "" : "  ·  " + st.Modcod.Trim()) + (ShortCodec(st).Length > 0 ? "  ·  " + ShortCodec(st) : "");
            _tileData.Foreground = LTheme.B(locked ? LTheme.Text : LTheme.Muted);
            _dataUrl.IsVisible = false;
            _data1.Text =
                "Demod: " + (locked ? "LOCKED (" + st.StateText + ")" : st.StateText) + "\n" +
                "Freq: " + (st.FrequencyKHz > 0 ? (st.FrequencyKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " MHz" : "—") + "\n" +
                "SR: " + (st.SymbolRate > 0 ? st.SymbolRate + " kS" : "—") + "\n" +
                "Modcod: " + Or(st.Modcod) + "\n" +
                "MER: " + Or(st.Mer) + " dB   Margin: " + Or(st.Margin) + " dB\n" +
                "RF input: " + (st.RfPort == 0 ? "A" : st.RfPort == 1 ? "B" : "—");
            _data2.Text =
                "Service: " + Or(st.Service) + "\n" +
                "Provider: " + Or(st.Provider) + "\n" +
                "Video: " + Or(st.VideoType) + (st.VideoType == "H.266" && OpenTuner.Linux.Player.Mpv.VvcDecoder == false
                    ? " (your MPV has no H.266 decoder, see HELP)" : "") + "   Audio: " + Or(st.AudioType) + "\n" +
                "Frame: " + Or(st.Frame) + "   Pilots: " + Or(st.Pilots) + "\n" +
                "Null packets: " + Or(st.NullPercent) + (string.IsNullOrEmpty(st.NullPercent) ? "" : "%") + "\n" +
                "TS to: " + (string.IsNullOrEmpty(st.TsAddress) ? "—" : st.TsAddress + ":" + st.TsPort);
        }

        /// <summary>A network stream: no tuner, so no lock, MER or margin, only the stream.</summary>
        private void ShowStream(ReceiverStatus st, bool connected)
        {
            bool playing = connected && st.StreamState == "Playing";
            bool hasStream = !string.IsNullOrEmpty(st.StreamUrl);

            _lockText.Text = !connected ? "OFFLINE" : playing ? "● STREAM" : hasStream ? "CONNECTING" : "NO STREAM";
            _lockText.Foreground = LTheme.B(playing ? LTheme.Green : LTheme.Muted);
            _lockBadge.Background = LTheme.B(playing ? LTheme.GreenFill : LTheme.Surface2);
            _service.Text = hasStream ? (st.Service ?? "").Trim() : connected ? "Choose a stream: STREAMS" : "";
            _tileData.Text = hasStream ? "Stream  ·  " + Or(st.StreamState) + (string.IsNullOrEmpty(st.StreamSize) ? "" : "  ·  " + st.StreamSize) + (ShortCodec(st).Length > 0 ? "  ·  " + ShortCodec(st) : "") : "No stream";
            _tileData.Foreground = LTheme.B(playing ? LTheme.Text : LTheme.Muted);
            // Current: the stream's name, and its input rate and buffer where MER and margin are.
            TuneBoxForStream(true);
            _bigFreq.Text = hasStream ? (string.IsNullOrWhiteSpace(st.Service) ? "Stream" : st.Service.Trim()) : "No stream";
            ToolTip.SetTip(_bigFreq, hasStream ? st.StreamUrl : null);
            if (!playing) StreamBars(null);
            _signal.Clear();
            _signal.SetStreamMode(true);
            _data1.Text =
                "Stream: " + Or(st.StreamState) + "\n" +
                "Name: " + Or(st.Service) + "\n" +
                "Source: " + Or(st.Provider);
            // The URL gets the full width and wraps: in the narrow quad panels it was cut off.
            _dataUrl.Text = "URL: " + Or(st.StreamUrl);
            _dataUrl.IsVisible = true;
            _data2.Text =
                "Video: " + Or(st.VideoType) + "\n" +
                "Picture: " + Or(st.StreamSize) + "\n" +
                "Audio: " + Or(st.AudioType);
        }

        private static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(); }

        /// <summary>"H.265/AAC": the video and audio codecs, short (after DH1RK's OpenReceiver).</summary>
        public static string ShortCodec(ReceiverStatus st)
        {
            string v = Short(st.VideoType), a = Short(st.AudioType);
            return v.Length > 0 && a.Length > 0 ? v + "/" + a : v + a;
        }

        public static string Short(string codec)
        {
            string c = (codec ?? "").Trim();
            if (c.Length == 0 || c == "—") return "";
            string u = c.ToUpperInvariant();
            if (u.Contains("HEVC") || u.Contains("265")) return "H.265";
            if (u.Contains("AVC") || u.Contains("264")) return "H.264";
            if (u.Contains("VVC") || u.Contains("266")) return "H.266";
            if (u.Contains("AV1")) return "AV1";
            if (u.Contains("MPEG-2") || u.Contains("MPEG2") || u == "MP2V") return "MPEG-2";
            if (u.Contains("AAC")) return "AAC";
            if (u.Contains("OPUS")) return "Opus";
            if (u.Contains("AC3") || u.Contains("AC-3")) return "AC-3";
            if (u.Contains("MP2") || u.Contains("MPEG AUDIO") || u.Contains("LAYER")) return "MP2";
            int sp = c.IndexOf(' ');
            return sp > 0 ? c.Substring(0, sp) : c;
        }

        /// <summary>Once a second: "OK", or "TS err n" for 10 s after new TS errors; nothing without a TS.</summary>
        private void ShowStreamState(TsStats stats)
        {
            if (stats == null || stats.Kbps <= 0) { _streamState.Text = ""; return; }
            long errors = stats.Errors;
            if (errors < _lastErrors) _lastErrors = errors;                 // retuned: the count starts again
            if (errors > _lastErrors) { _errorsAt = DateTime.UtcNow; _lastErrors = errors; }
            bool recent = _errorsAt != DateTime.MinValue && (DateTime.UtcNow - _errorsAt).TotalSeconds < 10;
            _streamState.Text = recent ? "TS err " + errors.ToString(CultureInfo.InvariantCulture) : "OK";
            _streamState.Foreground = LTheme.B(recent ? LTheme.Amber : LTheme.Green);
        }

        /// <summary>Once a second: measured TS bitrate for the TS Info tab.</summary>
        public void ShowTsStats(TsStats stats)
        {
            _tsInfo.UpdateStats(stats);
            ShowStreamState(stats);
            if (_pids != null && stats != null) _pids.Text = PidText(stats.Psi, _quad);
            ShowGuide(stats?.Psi);
        }

        /// <summary>The PIDs tab: PAT / PMT / SDT / NIT of the received transport stream.</summary>
        private static string PidText(TsPsi p, bool narrow)
        {
            if (!p.HasPat) return "Waiting for the PAT…";
            string v = TsPsi.Pid(p.VideoPid) + (p.VideoType.Length > 0 ? "  " + p.VideoType : "");
            string a = TsPsi.Pid(p.AudioPid) + (p.AudioType.Length > 0 ? "  " + p.AudioType : "");
            string[] left =
            {
                "Video PID:  " + v,
                "Audio PID:  " + a,
                "PMT PID:    " + TsPsi.Pid(p.PmtPid),
                "PCR PID:    " + TsPsi.Pid(p.PcrPid),
            };
            string[] right =
            {
                "TS ID:      " + TsPsi.Id(p.TransportStreamId),
                "Orig NW ID: " + TsPsi.Id(p.OriginalNetworkId),
                "Network ID: " + TsPsi.Id(p.NetworkId),
                "Service ID: " + TsPsi.Id(p.ProgramNumber) + (p.Programs > 1 ? "  (" + p.Programs + " services)" : ""),
            };
            string guide = GuideText(p);
            if (narrow) return string.Join("\n", left) + "\n" + string.Join("\n", right) + guide;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 4; i++) sb.Append(left[i].PadRight(34)).Append(right[i]).Append('\n');
            return sb.ToString().TrimEnd() + guide;
        }

        /// <summary>The programme guide (EIT now / next), when the stream carries one (as Windows).</summary>
        private static string GuideText(TsPsi p)
        {
            if (!p.Now.Known && !p.Next.Known) return "";
            string Line(TsPsi.Programme g, bool withEnd)
            {
                string t = "";
                if (g.StartUtc != DateTime.MinValue)
                {
                    DateTime st = g.StartUtc.ToLocalTime();
                    t = st.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                    if (withEnd && g.Duration > TimeSpan.Zero) t += "-" + st.Add(g.Duration).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                    t += "  ";
                }
                return t + g.Title;
            }
            var sb = new System.Text.StringBuilder("\n");
            if (p.Now.Known)
            {
                sb.Append("\nNow:  ").Append(Line(p.Now, true));
                if (p.Now.Text.Length > 0) sb.Append("\n      ").Append(p.Now.Text.Length > 160 ? p.Now.Text.Substring(0, 157) + "…" : p.Now.Text);
            }
            if (p.Next.Known) sb.Append("\nNext: ").Append(Line(p.Next, false));
            return sb.ToString();
        }

        /// <summary>Picture size / audio format from the player (TS Info).</summary>
        public void ShowMediaInfo(string size, string audio) { _tsInfo.UpdateMedia(size, audio); }

        /// <summary>A URL stream's figures for TS Info (null: a tuner's TS).</summary>
        public void ShowStreamStats(OpenTuner.Linux.Player.StreamStats s)
        {
            _tsInfo.UpdateStream(s);
            if (_streamMode) StreamBars(s);
        }

        private bool _streamMode;

        /// <summary>A stream window's Current tab: Input (the stream's rate) and Buffer (seconds held;
        /// green when healthy, amber when low, red when empty) in place of MER and margin.</summary>
        private void StreamBars(OpenTuner.Linux.Player.StreamStats s)
        {
            double mbps = s == null ? 0 : s.InputBytesPerSec * 8 / 1e6;
            double buf = s == null ? 0 : s.BufferSeconds;
            _merText.Text = "Input  " + (s == null ? "—" : mbps.ToString(mbps < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture)) + " Mbps";
            _marginText.Text = "Buffer  " + (s == null ? "—" : buf.ToString("0.0", CultureInfo.InvariantCulture)) + " s";
            // Input on a log scale: 100 kbps .. 20 Mbps fills the bar.
            _merBar.Value = mbps <= 0.1 ? 0 : Math.Min(100, Math.Log10(mbps / 0.1) / Math.Log10(200) * 100);
            _marginBar.Value = Math.Max(0, Math.Min(100, buf / 5.0 * 100));
            _marginBar.Foreground = LTheme.B(s == null || buf >= 1.0 ? LTheme.Green : buf > 0.2 ? LTheme.Amber : Color.FromRgb(220, 70, 60));
        }

        /// <summary>A stream window has no tuner: the tune box is greyed out (and back for a receiver).</summary>
        private void TuneBoxForStream(bool stream)
        {
            if (stream == _streamMode) return;
            _streamMode = stream;
            foreach (Control c in new Control[] { _freqLabel, _loLabel, _srLabel, _rfLabel, _freq, _lo, _sr, _rf, _tune })
            {
                c.IsEnabled = !stream;
                c.Opacity = stream ? 0.4 : 1.0;
            }
            ToolTip.SetTip(_tune, stream ? "This window is playing a stream: stop it (STREAM badge or STREAMS) to tune the receiver" : null);
            if (!stream)
            {
                _marginBar.Foreground = LTheme.B(LTheme.Green);
                ToolTip.SetTip(_bigFreq, null);
            }
        }

        /// <summary>Full screen: hide everything but the video.</summary>
        /// <summary>Show the "Exit full screen" bar in full screen (a setting).</summary>
        public bool ShowExitBar { get; set; } = true;

        private DispatcherTimer _exitStripTimer;

        /// <summary>
        /// The "Exit full screen (Esc / F11)" strip: shown when full screen starts, gone after 5 s
        /// so it doesn't sit over the picture. Esc, F11 and double-click still work without it.
        /// </summary>
        public void ShowExitStripFor5s(bool on)
        {
            _exitStripTimer?.Stop();
            _exitStrip.IsVisible = on;
            if (!on) return;
            if (_exitStripTimer == null)
            {
                _exitStripTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _exitStripTimer.Tick += (s, e) => { _exitStripTimer.Stop(); _exitStrip.IsVisible = false; };
            }
            _exitStripTimer.Start();
        }

        public void SetVideoOnly(bool on)
        {
            _videoOnly = on;
            Header.IsVisible = !on;
            _bottom.IsVisible = !on && !_quad && !_tile;
            _side.IsVisible = !on && _quad && !_tile;
            ShowExitStripFor5s(on && ShowExitBar);
            Padding = on ? new Thickness(0) : new Thickness(10, 8, 10, 10);
            CornerRadius = on ? new CornerRadius(0) : new CornerRadius(4);
        }
    }
}
