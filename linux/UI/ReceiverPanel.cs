using System;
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
        public event Action<int> FullScreenRequested;
        public event Action<int, bool> MuteChanged;
        public event Action<int, int> VolumeChanged;
        public event Action<int, int> RfPortChanged;
        public event Action<int, long> OffsetChanged;            // rx, LO kHz

        private readonly TextBlock _dot, _title, _service, _bigFreq, _merText, _marginText, _data1, _data2;
        private readonly Button _mute, _snapshot, _full;
        private readonly Border _lockBadge;
        private readonly TextBlock _lockText;
        private readonly Slider _volume;
        private readonly ProgressBar _merBar, _marginBar;
        private readonly TextBox _freq, _lo;
        private readonly ComboBox _sr, _rf;
        private readonly Border _videoHost;
        private readonly SignalMeterView _signal;
        private readonly TsInfoView _tsInfo;
        private bool _muted;

        public event Action<int> ExitFullScreenRequested;
        private readonly Border _exitStrip;
        public Control Header { get; }
        public Control Bottom { get; }
        public Border VideoArea => _videoHost;

        public static readonly int[] SymbolRates = { 33, 66, 125, 250, 333, 500, 1000, 1500, 2000 };

        public ReceiverPanel(int rx)
        {
            Rx = rx;
            Background = LTheme.B(LTheme.Surface);
            CornerRadius = new CornerRadius(4);
            Padding = new Thickness(10, 8, 10, 10);

            // ---- header
            _dot = new TextBlock { Text = "●", FontSize = 14, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center };
            _title = new TextBlock { Text = "RX " + (char)('A' + rx), FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
            _mute = LTheme.Button("MUTE");
            _mute.MinWidth = 64;
            _mute.Click += (s, e) => SetMuted(!_muted, true);
            _volume = new Slider { Minimum = 0, Maximum = 100, Value = 70, Width = 100, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
            _volume.PropertyChanged += (s, e) => { if (e.Property == RangeBase.ValueProperty) VolumeChanged?.Invoke(Rx, (int)_volume.Value); };
            _snapshot = LTheme.Button("SNAPSHOT");
            _snapshot.Click += (s, e) => SnapshotRequested?.Invoke(Rx);
            _full = LTheme.Button("");
            _full.Content = FullScreenIcon();
            _full.MinWidth = 36;
            ToolTip.SetTip(_full, "Full screen (Esc to exit)");
            _full.Click += (s, e) => FullScreenRequested?.Invoke(Rx);
            _lockText = new TextBlock { Text = "NO LOCK", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Muted), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _lockBadge = new Border { Child = _lockText, Background = LTheme.B(LTheme.Surface2), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 4), MinWidth = 86, Margin = new Thickness(8, 0, 10, 0) };
            _service = new TextBlock { Text = "", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,*"), Height = 34, Margin = new Thickness(0, 0, 0, 6) };
            Add(header, _dot, 0); Add(header, _title, 1); Add(header, _mute, 2); Add(header, _volume, 3);
            Add(header, _snapshot, 4); Add(header, _full, 5); Add(header, _lockBadge, 6); Add(header, _service, 7);
            _mute.Margin = new Thickness(0, 2, 0, 2);
            _snapshot.Margin = new Thickness(4, 2, 4, 2);
            _full.Margin = new Thickness(0, 2, 0, 2);
            Header = header;

            // ---- video
            _videoHost = new Border { Background = Brushes.Black, MinHeight = 120, ClipToBounds = true };

            // ---- Current tab
            _bigFreq = new TextBlock { Text = "— MHz", FontSize = 24, FontWeight = FontWeight.SemiBold, Foreground = LTheme.B(LTheme.Text) };
            _merText = LTheme.Label("MER  — dB", 14, true, LTheme.Text);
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
            var data = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(10, 6) };
            Place(data, _data1, 0, 0); Place(data, _data2, 0, 1);

            var tabs = new TabControl
            {
                Items =
                {
                    new TabItem { Header = Tab("Current"), Content = current },
                    new TabItem { Header = Tab("Tuner Data"), Content = data },
                    new TabItem { Header = Tab("TS Info"), Content = _tsInfo = new TsInfoView() },
                    new TabItem { Header = Tab("Signal"), Content = _signal = new SignalMeterView(rx) }
                },
                Background = LTheme.B(Color.FromRgb(10, 23, 38)),
                Padding = new Thickness(0)
            };
            var tabsBorder = new Border { Child = tabs, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1), Background = LTheme.B(Color.FromRgb(10, 23, 38)) };

            // ---- tune box
            _freq = LTheme.TextBox(); ToolTip.SetTip(_freq, "Downlink frequency, MHz");
            _lo = LTheme.TextBox(); ToolTip.SetTip(_lo, "LNB LO, MHz");
            _sr = LTheme.Combo();
            foreach (int s in SymbolRates) _sr.Items.Add(s.ToString(CultureInfo.InvariantCulture));
            _rf = LTheme.Combo();
            _rf.Items.Add("RF A"); _rf.Items.Add("RF B");
            _rf.SelectionChanged += (s, e) => { if (_rf.SelectedIndex >= 0 && !_updating) RfPortChanged?.Invoke(Rx, _rf.SelectedIndex); };
            _lo.LostFocus += (s, e) => { long lo; if (TryMHzToKHz(_lo.Text, out lo)) OffsetChanged?.Invoke(Rx, lo); };
            var tune = LTheme.Button("TUNE", true);
            tune.Click += (s, e) => RequestTune();
            _freq.KeyDown += (s, e) => { if (e.Key == Avalonia.Input.Key.Enter) RequestTune(); };

            var tuneGrid = new Grid { RowDefinitions = new RowDefinitions("34,34,34,38"), ColumnDefinitions = new ColumnDefinitions("*,*"), Width = 190, Margin = new Thickness(8, 6) };
            Grid.SetColumnSpan(_freq, 2); Place(tuneGrid, _freq, 0, 0);
            Grid.SetColumnSpan(_lo, 2); Place(tuneGrid, _lo, 1, 0);
            Place(tuneGrid, _sr, 2, 0); Place(tuneGrid, _rf, 2, 1);
            _sr.Margin = new Thickness(0, 3, 3, 3); _rf.Margin = new Thickness(3, 3, 0, 3);
            _freq.Margin = _lo.Margin = new Thickness(0, 3);
            tune.HorizontalAlignment = HorizontalAlignment.Right; tune.Width = 90; tune.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetColumnSpan(tune, 2); Place(tuneGrid, tune, 3, 0);
            var tuneBorder = new Border { Child = tuneGrid, BorderBrush = LTheme.B(LTheme.Border), BorderThickness = new Thickness(1), Background = LTheme.B(Color.FromRgb(10, 23, 38)), Margin = new Thickness(8, 0, 0, 0) };

            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 172, Margin = new Thickness(0, 8, 0, 0) };
            Place(bottom, tabsBorder, 0, 0); Place(bottom, tuneBorder, 0, 1);
            Bottom = bottom;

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

            var root = new DockPanel();
            DockPanel.SetDock(_exitStrip, Dock.Top);
            root.Children.Add(_exitStrip);
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(header);
            root.Children.Add(bottom);
            root.Children.Add(_videoHost);
            Child = root;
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
            ((Grid)Bottom).Height = quad ? 156 : 172;
            _videoHost.MinHeight = quad ? 60 : 120;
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

        public void SetPlayerView(Control view)
        {
            _videoHost.Child = view;
        }

        /// <summary>Fill the tune box from settings.</summary>
        public void LoadTuning(long downlinkKHz, int sr, long offsetKHz, int rfPort)
        {
            _updating = true;
            _freq.Text = (downlinkKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
            _lo.Text = (offsetKHz / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            _sr.SelectedItem = sr.ToString(CultureInfo.InvariantCulture);
            if (_sr.SelectedItem == null) { _sr.Items.Add(sr.ToString(CultureInfo.InvariantCulture)); _sr.SelectedItem = sr.ToString(CultureInfo.InvariantCulture); }
            _rf.SelectedIndex = Math.Max(0, Math.Min(1, rfPort));
            _updating = false;
        }

        private void RequestTune()
        {
            long khz;
            int sr;
            if (!TryMHzToKHz(_freq.Text, out khz) || khz < 100000) { _freq.Focus(); return; }
            if (!int.TryParse(_sr.SelectedItem as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out sr) || sr <= 0) return;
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
            _mute.Content = muted ? "UNMUTE" : "MUTE";
            LTheme.Paint(_mute, muted ? Color.FromRgb(90, 40, 40) : LTheme.Surface2, muted ? LTheme.RedBorder : LTheme.Border);
            if (raise) MuteChanged?.Invoke(Rx, muted);
        }

        public void SetVolume(int v) { _volume.Value = Math.Max(0, Math.Min(100, v)); }

        /// <summary>Show a status update.</summary>
        public void ShowStatus(ReceiverStatus st, bool connected)
        {
            bool locked = connected && st.Locked;
            _dot.Foreground = LTheme.B(locked ? LTheme.Green : connected ? LTheme.Amber : LTheme.Muted);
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
                "Video: " + Or(st.VideoType) + "   Audio: " + Or(st.AudioType) + "\n" +
                "Frame: " + Or(st.Frame) + "   Pilots: " + Or(st.Pilots) + "\n" +
                "Null packets: " + Or(st.NullPercent) + (string.IsNullOrEmpty(st.NullPercent) ? "" : "%") + "\n" +
                "TS to: " + (string.IsNullOrEmpty(st.TsAddress) ? "—" : st.TsAddress + ":" + st.TsPort);
        }

        private static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(); }

        /// <summary>Once a second: measured TS bitrate for the TS Info tab.</summary>
        public void ShowTsStats(TsStats stats) { _tsInfo.UpdateStats(stats); }

        /// <summary>Full screen: hide everything but the video.</summary>
        public void SetVideoOnly(bool on)
        {
            Header.IsVisible = !on;
            Bottom.IsVisible = !on;
            _exitStrip.IsVisible = on;
            Padding = on ? new Thickness(0) : new Thickness(10, 8, 10, 10);
            CornerRadius = on ? new CornerRadius(0) : new CornerRadius(4);
        }
    }
}
