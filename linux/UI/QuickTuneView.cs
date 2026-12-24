using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// BATC wideband Quick Tune: the live QO-100 WB spectrum with detected
    /// signals, band plan segments along the bottom and RX markers. Click a
    /// signal to tune: the top half tunes RX A, the bottom half RX B (as on
    /// Windows). Uses the same signal detector (signal.cs) as Windows.
    /// </summary>
    public sealed class QuickTuneView : Control
    {
        public const double StartMHz = 10490.5;
        public const double SpanMHz = 9.0;
        private const string FeedUrl = "wss://eshail.batc.org.uk/wb/fft";
        private const string FeedProtocol = "fft_m0dtslivetune";

        /// <summary>(receiver, downlink kHz, symbol rate kS)</summary>
        public event Action<int, long, int> SignalPicked;

        private readonly object _sync = new object();
        private readonly object _detectLock = new object();
        private readonly opentuner.signal _detector;
        private ushort[] _fft;
        // What the trace shows: BATC's QO-100 wideband spectrum (fixed 10490.5-10499.5 MHz), or the
        // SDR receiver's own capture (its span, wherever the SDR is tuned).
        private bool _sdr;
        private double _start = StartMHz, _span = SpanMHz;
        private List<opentuner.signal.Sig> _signals = new List<opentuner.signal.Sig>();
        private DateTime _lastFrame = DateTime.MinValue;
        private CancellationTokenSource _cts;
        private string _status = "BATC wideband spectrum - connecting...";
        private Point _mouse = new Point(-1, -1);
        private int _receivers = 2;
        private readonly double[] _rxMHz = Enumerable.Repeat(double.NaN, LinuxSettings.MaxReceivers).ToArray();
        private readonly bool[] _rxLocked = new bool[LinuxSettings.MaxReceivers];
        private readonly string[] _rxName = Enumerable.Repeat("", LinuxSettings.MaxReceivers).ToArray();

        /// <summary>Signals from the last BATC frame; false if no frame for 10 s.</summary>
        public bool TryGetSignals(out List<ScanSignal> signals)
        {
            signals = null;
            List<opentuner.signal.Sig> local; DateTime last;
            lock (_sync) { local = _signals; last = _lastFrame; }
            if ((DateTime.Now - last).TotalSeconds > 10) return false;
            signals = new List<ScanSignal>();
            foreach (var s in local) signals.Add(new ScanSignal(s.frequency, s.sr));
            return true;
        }

        public static Color ReceiverColour(int rx) { return RxColour[rx]; }

        // RX 5-8: orange, purple, cyan, white.
        private static readonly Color[] RxColour = { Color.FromRgb(40, 222, 126), Color.FromRgb(240, 200, 40), Color.FromRgb(90, 190, 255), Color.FromRgb(240, 120, 200),
            Color.FromRgb(255, 142, 72), Color.FromRgb(194, 128, 255), Color.FromRgb(64, 214, 230), Color.FromRgb(225, 230, 235) };

        public QuickTuneView()
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            _detector = new opentuner.signal(_detectLock);
            _detector.set_num_rx(LinuxSettings.MaxReceivers);
            _detector.set_num_rx_scan(4);
            _detector.set_avoidbeacon(true);
            _detector.debug += s => { };
        }

        public int Receivers { get => _receivers; set { _receivers = Math.Max(1, Math.Min(LinuxSettings.MaxReceivers, value)); InvalidateVisual(); } }

        /// <summary>A station's callsign stays on its signal after the receiver moves on (clicking
        /// another signal), until that signal has gone for a while.</summary>
        private sealed class Heard { public double FreqMHz; public string Name = ""; public DateTime SeenUtc; }
        private readonly List<Heard> _heard = new List<Heard>();
        private const double HeardKeepS = 20;   // gone this long: the signal has stopped

        private Heard HeardFor(double mhz, double halfMHz)
        {
            Heard best = null;
            foreach (var h in _heard)
                if (Math.Abs(h.FreqMHz - mhz) <= halfMHz && (best == null || Math.Abs(h.FreqMHz - mhz) < Math.Abs(best.FreqMHz - mhz))) best = h;
            return best;
        }

        public void SetReceiver(int rx, double downlinkMHz, bool locked, string name)
        {
            if (rx < 0 || rx >= LinuxSettings.MaxReceivers) return;
            _rxMHz[rx] = downlinkMHz;
            _rxLocked[rx] = locked;
            _rxName[rx] = name ?? "";
            string n = (name ?? "").Trim();
            if (locked && n.Length > 0 && downlinkMHz > 0)
                lock (_heard)
                {
                    var h = HeardFor(downlinkMHz, 0.05);
                    if (h == null) _heard.Add(h = new Heard());
                    h.FreqMHz = downlinkMHz; h.Name = n; h.SeenUtc = DateTime.UtcNow;
                }
            InvalidateVisual();
        }

        /// <summary>Show the SDR's spectrum (true) or BATC's QO-100 wideband spectrum (false).</summary>
        public bool SdrSource
        {
            get => _sdr;
            set
            {
                if (_sdr == value) return;
                lock (_sync)
                {
                    _sdr = value;
                    _fft = null; _signals = new List<opentuner.signal.Sig>(); _lastFrame = DateTime.MinValue;
                    lock (_sdrProcessor) _sdrProcessor.Reset();
                    if (!value) { _start = StartMHz; _span = SpanMHz; }
                    _status = value ? "SDR spectrum - waiting for the SDR (CONNECT with the SDR receiver type)..." : "BATC wideband spectrum - waiting for data...";
                }
                InvalidateVisual();
            }
        }

        // Averaged, scaled to the height, stations held from frame to frame (shared with Windows).
        private readonly opentuner.SdrSpectrum _sdrProcessor = new opentuner.SdrSpectrum();

        /// <summary>A spectrum of the SDR's capture: centre and span in downlink MHz, levels scaled like BATC's.</summary>
        public void OnSdrFrame(double centreMHz, double spanMHz, ushort[] data)
        {
            if (!_sdr || data == null || data.Length < 16 || spanMHz <= 0) return;
            double start = centreMHz - spanMHz / 2;
            ushort[] shown;
            List<opentuner.signal.Sig> found;
            lock (_sdrProcessor) _sdrProcessor.Process(data, start, spanMHz, out shown, out found);
            lock (_sync) { _start = start; _span = spanMHz; _fft = shown; _signals = found; _lastFrame = DateTime.Now; }
            Dispatcher.UIThread.Post(InvalidateVisual);
        }

        /// <summary>Synthetic trace for screenshots.</summary>
        public void ShowDemo()
        {
            var d = new ushort[918];
            var rnd = new Random(7);
            for (int i = 0; i < d.Length; i++)
            {
                double f = StartMHz + i * SpanMHz / (d.Length - 1);
                double v = 13000 + rnd.Next(0, 1500);
                if (Math.Abs(f - 10491.5) < 0.85) v = 33000 + rnd.Next(0, 600);
                if (Math.Abs(f - 10494.75) < 0.28) v = 30000 + rnd.Next(0, 600);
                if (Math.Abs(f - 10496.25) < 0.18) v = 28000 + rnd.Next(0, 600);
                if (Math.Abs(f - 10499.25) < 0.19) v = 25000 + rnd.Next(0, 600);
                d[i] = (ushort)v;
            }
            OnFrame(d);
            lock (_sync) _lastFrame = DateTime.Now.AddHours(1);
        }

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => RunAsync(token));
        }

        public void Stop()
        {
            _cts?.Cancel();
            _cts = null;
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                using (var ws = new ClientWebSocket())
                {
                    try
                    {
                        ws.Options.AddSubProtocol(FeedProtocol);
                        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                        await ws.ConnectAsync(new Uri(FeedUrl), token);
                        _status = null;
                        var buffer = new byte[65536];
                        var frame = new List<byte>(4096);
                        while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
                        {
                            frame.Clear();
                            WebSocketReceiveResult r;
                            do
                            {
                                r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                                if (r.MessageType == WebSocketMessageType.Close) break;
                                for (int i = 0; i < r.Count; i++) frame.Add(buffer[i]);
                            } while (!r.EndOfMessage);
                            if (r.MessageType == WebSocketMessageType.Binary && frame.Count >= 16)
                            {
                                var data = new ushort[frame.Count / 2];
                                for (int i = 0; i < data.Length; i++) data[i] = (ushort)(frame[2 * i] | (frame[2 * i + 1] << 8));
                                OnFrame(data);
                            }
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        if (!_sdr) _status = "BATC spectrum unavailable (" + ex.Message + ") - retrying...";
                        Dispatcher.UIThread.Post(InvalidateVisual);
                    }
                }
                try { await Task.Delay(5000, token); } catch { return; }
            }
        }

        private void OnFrame(ushort[] data)
        {
            if (_sdr) return;                   // the SDR's own spectrum is showing
            List<opentuner.signal.Sig> found;
            try
            {
                lock (_detectLock)
                {
                    _detector.detect_signals(data);
                    found = _detector.signalsData.ToList();
                }
            }
            catch { found = new List<opentuner.signal.Sig>(); }
            lock (_sync) { _fft = data; _signals = found; _lastFrame = DateTime.Now; }
            Dispatcher.UIThread.Post(InvalidateVisual);
        }

        // ------------------------------------------------------------------ geometry

        private const double BandPlanHeight = 14;

        private Rect PlotRect
        {
            get
            {
                double w = Bounds.Width, h = Bounds.Height;
                return new Rect(10, 6, Math.Max(20, w - 20), Math.Max(30, h - 6 - 16));
            }
        }

        private double X(double mhz) { var p = PlotRect; return p.Left + (mhz - _start) / _span * p.Width; }
        private double Mhz(double x) { var p = PlotRect; return _start + (x - p.Left) / p.Width * _span; }

        private static double LevelY(Rect plot, double level)
        {
            double n = Math.Max(0, Math.Min(1, level / 65535.0 * 1.55));
            return plot.Bottom - BandPlanHeight - n * (plot.Height - BandPlanHeight);
        }

        private opentuner.signal.Sig? SignalAt(Point pt)
        {
            var plot = PlotRect;
            if (!plot.Contains(pt)) return null;
            List<opentuner.signal.Sig> local;
            lock (_sync) local = _signals;
            double mhz = Mhz(pt.X);
            opentuner.signal.Sig? best = null;
            double bestDelta = double.MaxValue;
            foreach (var s in local)
            {
                double half = Math.Max(0.035, s.sr / 2.0);
                double delta = Math.Abs(s.frequency - mhz);
                if (delta <= half && delta < bestDelta) { best = s; bestDelta = delta; }
            }
            return best;
        }

        private const long BeaconKHz = 10491500;
        private const int BeaconSr = 1500;

        private bool IsOnBeacon(Point pt)
        {
            var plot = PlotRect;
            if (!plot.Contains(pt) || pt.Y > plot.Bottom - BandPlanHeight) return false;
            double mhz = Mhz(pt.X);
            return mhz >= 10490.75 && mhz <= 10492.25;
        }

        private int ReceiverAt(Point pt)
        {
            var plot = PlotRect;
            int rx = (int)((pt.Y - plot.Top) * _receivers / Math.Max(1, plot.Height - BandPlanHeight));
            return Math.Max(0, Math.Min(_receivers - 1, rx));
        }

        // ------------------------------------------------------------------ mouse

        protected override void OnPointerMoved(PointerEventArgs e) { _mouse = e.GetPosition(this); InvalidateVisual(); base.OnPointerMoved(e); }
        protected override void OnPointerExited(PointerEventArgs e) { _mouse = new Point(-1, -1); InvalidateVisual(); base.OnPointerExited(e); }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var pt = e.GetPosition(this);
            var sig = SignalAt(pt);
            int count;
            lock (_sync) count = _signals.Count;
            Serilog.Log.Information("Quick Tune click at {Mhz:0.000} MHz, RX {Rx}: {Hit} ({Count} signals detected)",
                Mhz(pt.X), (char)('A' + ReceiverAt(pt)),
                sig.HasValue ? string.Format(CultureInfo.InvariantCulture, "signal {0:0.000} MHz {1:0} kS", sig.Value.frequency, sig.Value.sr * 1000) : "no signal here",
                count);
            int rx = ReceiverAt(pt);
            // Beacon (QO-100 WB, 10491.500 MHz 1500 kS): clicking anywhere on it
            // tunes to its standard settings, so you can always get back to it.
            if (_sdr)
            {
                if (!sig.HasValue) return;
                SignalPicked?.Invoke(rx, (long)Math.Round(sig.Value.frequency * 1000.0), (int)Math.Round(sig.Value.sr * 1000.0));
                return;
            }
            if ((!sig.HasValue || sig.Value.frequency < 10492.0) && IsOnBeacon(pt))
            {
                SignalPicked?.Invoke(rx, BeaconKHz, BeaconSr);
                return;
            }
            if (!sig.HasValue || sig.Value.frequency < 10492.0) return;
            long khz = (long)Math.Round(sig.Value.frequency * 1000.0);
            int sr = (int)Math.Round(sig.Value.sr * 1000.0);
            lock (_detectLock) _detector.set_tuned(sig.Value, rx);
            SignalPicked?.Invoke(rx, khz, sr);
        }

        // ------------------------------------------------------------------ paint

        private static FormattedText T(string s, double size, bool semi, Color c) { return LTheme.T(s, size, semi, c); }

        public override void Render(DrawingContext g)
        {
            var plot = PlotRect;
            g.FillRectangle(LTheme.B(LTheme.Surface), new Rect(Bounds.Size));
            g.FillRectangle(new SolidColorBrush(Color.FromRgb(4, 10, 18)), plot);

            ushort[] fft; DateTime last; List<opentuner.signal.Sig> sigs;
            lock (_sync) { fft = _fft; last = _lastFrame; sigs = _signals; }

            var grid = new Pen(new SolidColorBrush(Color.FromArgb(40, 142, 165, 190)), 1, DashStyle.Dot);
            double step = _span > 6 ? 1 : _span > 2.5 ? 0.5 : _span > 1 ? 0.25 : 0.1;
            for (double m = Math.Ceiling(_start / step) * step; m <= _start + _span + 1e-9; m += step)
            {
                double x = X(m);
                g.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom - BandPlanHeight));
                var lbl = T(m.ToString(step >= 1 ? "0" : step >= 0.5 ? "0.0" : "0.00", CultureInfo.InvariantCulture), 10, false, LTheme.Muted);
                g.DrawText(lbl, new Point(x - lbl.Width / 2, Bounds.Height - 15));
            }

            bool live = fft != null && (DateTime.Now - last).TotalSeconds < 10;
            if (live) DrawTrace(g, plot, fft);
            else g.DrawText(T(_status ?? "BATC wideband spectrum - waiting for data...", 12, true, LTheme.Muted),
                new Point(plot.Left + 50, plot.Top + 8));

            // RX rows (2: top half A, bottom half B; 4: rows A-D), drawn over the trace
            if (_receivers > 1)
            {
                double rowH = (plot.Height - BandPlanHeight) / _receivers;
                var split = new Pen(new SolidColorBrush(Color.FromArgb(70, 142, 165, 190)), 1, DashStyle.Dash);
                for (int r = 0; r < _receivers; r++)
                {
                    double y = plot.Top + r * rowH;
                    if (r > 0) g.DrawLine(split, new Point(plot.Left, y), new Point(plot.Right, y));
                    DrawTag(g, "RX " + (char)('A' + r), new Point(plot.Left + 3, y + 2));
                }
            }

            if (!_sdr) DrawBandPlan(g, plot);

            if (live)
            {
                var hover = SignalAt(_mouse);
                double lastLabelRight = double.MinValue;
                lock (_heard) _heard.RemoveAll(h => (DateTime.UtcNow - h.SeenUtc).TotalSeconds > HeardKeepS);
                foreach (var s in sigs.OrderBy(x => x.frequency))
                {
                    if (!_sdr && s.frequency < 10492.0) continue;
                    double half = Math.Max(0.035, s.sr / 2.0);
                    double x0 = X(s.frequency - half), x1 = X(s.frequency + half);
                    double y = LevelY(plot, s.fft_strength * 255.0);   // detector stores raw / 255
                    bool isHover = hover.HasValue && Math.Abs(hover.Value.frequency - s.frequency) < 1e-6;
                    var box = new Rect(x0, y - 2, Math.Max(3, x1 - x0), plot.Bottom - BandPlanHeight - y + 2);
                    if (isHover) g.FillRectangle(new SolidColorBrush(Color.FromArgb(50, 28, 139, 253)), box);
                    g.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(isHover ? (byte)230 : (byte)110, 28, 139, 253)), 1), box);

                    string station = string.IsNullOrWhiteSpace(s.callsign) ? "" : s.callsign.Trim();
                    if (station.Length == 0)
                        lock (_heard)
                        {
                            var h = HeardFor(s.frequency, Math.Max(0.05, s.sr / 2.0));
                            if (h != null) { h.SeenUtc = DateTime.UtcNow; h.FreqMHz = s.frequency; station = h.Name; }
                        }
                    string label = (station.Length == 0 ? "" : station + "  ") +
                        s.frequency.ToString("0.000", CultureInfo.InvariantCulture) + "  " +
                        (s.sr * 1000).ToString("0", CultureInfo.InvariantCulture) + "kS";
                    var ft = T(label, 9.5, true, LTheme.Text);
                    double lx = Math.Max(plot.Left, Math.Min(plot.Right - ft.Width, box.Center.X - ft.Width / 2));
                    double ly = Math.Max(plot.Top, y - 15);
                    if (lx < lastLabelRight + 4)
                    {
                        // Crowded: fall back to frequency only, else skip.
                        ft = T(s.frequency.ToString("0.00", CultureInfo.InvariantCulture), 9, true, LTheme.Text);
                        lx = Math.Max(plot.Left, Math.Min(plot.Right - ft.Width, box.Center.X - ft.Width / 2));
                    }
                    if (lx >= lastLabelRight + 4)
                    {
                        DrawTag(g, ft, new Point(lx, ly));
                        lastLabelRight = lx + ft.Width;
                    }
                }
            }

            // RX markers
            for (int rx = 0; rx < _receivers; rx++)
            {
                if (double.IsNaN(_rxMHz[rx]) || _rxMHz[rx] < _start || _rxMHz[rx] > _start + _span) continue;
                double x = X(_rxMHz[rx]);
                Color c = _rxLocked[rx] ? RxColour[rx] : Color.FromArgb(160, RxColour[rx].R, RxColour[rx].G, RxColour[rx].B);
                // Each marker stays inside its own row (A top ... D bottom), as on Windows.
                double rowH = (plot.Height - BandPlanHeight) / _receivers;
                double top = plot.Top + rx * rowH + 2;
                double bottom = plot.Top + (rx + 1) * rowH - 1;
                if (bottom > top + 12)
                    g.DrawLine(new Pen(new SolidColorBrush(c), 1.5), new Point(x, top + 10), new Point(x, bottom));
                var head = new StreamGeometry();
                using (var ctx = head.Open())
                {
                    ctx.BeginFigure(new Point(x, top + 4), true);
                    ctx.LineTo(new Point(x - 5, top + 12));
                    ctx.LineTo(new Point(x + 5, top + 12));
                    ctx.EndFigure(true);
                }
                g.DrawGeometry(new SolidColorBrush(c), null, head);
                var lbl = T("RX " + (char)('A' + rx), 9.5, true, c);
                g.DrawText(lbl, new Point(x + 7, top + 2));
            }

            // Beacon box (always clickable)
            if (live)
            {
                bool overBeacon = _mouse.X >= 0 && IsOnBeacon(_mouse) && !(SignalAt(_mouse)?.frequency >= 10492.0);
                var bbox = new Rect(X(10490.75), plot.Top + 4, X(10492.25) - X(10490.75), plot.Bottom - BandPlanHeight - plot.Top - 4);
                if (overBeacon) g.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 28, 139, 253)), bbox);
                g.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(overBeacon ? (byte)230 : (byte)90, 28, 139, 253)), 1), bbox);
                var bl = T("BEACON  10491.500  1500kS", 9.5, true, LTheme.Text);
                DrawTag(g, bl, new Point(bbox.Center.X - bl.Width / 2, plot.Top + 6));
                if (overBeacon)
                {
                    string text = "Tune RX " + (char)('A' + ReceiverAt(_mouse)) + ":  beacon 10491.500 MHz  1500 kS";
                    var ft = T(text, 11.5, true, LTheme.Text);
                    double x = Math.Min(Math.Max(plot.Left, _mouse.X + 12), plot.Right - ft.Width - 8);
                    var box = new Rect(x, Math.Max(plot.Top + 2, _mouse.Y - 26), ft.Width + 8, ft.Height + 4);
                    g.FillRectangle(new SolidColorBrush(Color.FromArgb(225, 13, 28, 45)), box);
                    g.DrawText(ft, new Point(box.X + 4, box.Y + 2));
                }
            }

            // Hover tooltip
            if (_mouse.X >= 0 && live)
            {
                var hover = SignalAt(_mouse);
                if (hover.HasValue && hover.Value.frequency >= 10492.0)
                {
                    int rx = ReceiverAt(_mouse);
                    string text = string.Format(CultureInfo.InvariantCulture, "Tune RX {0}:  {1:0.000} MHz  {2:0} kS",
                        (char)('A' + rx), hover.Value.frequency, hover.Value.sr * 1000);
                    var ft = T(text, 11.5, true, LTheme.Text);
                    double x = Math.Min(Math.Max(plot.Left, _mouse.X + 12), plot.Right - ft.Width - 8);
                    var box = new Rect(x, Math.Max(plot.Top + 2, _mouse.Y - 26), ft.Width + 8, ft.Height + 4);
                    g.FillRectangle(new SolidColorBrush(Color.FromArgb(225, 13, 28, 45)), box);
                    g.DrawText(ft, new Point(box.X + 4, box.Y + 2));
                }
            }
        }

        private static void DrawTag(DrawingContext g, string text, Point at)
        {
            DrawTag(g, T(text, 9, true, Color.FromArgb(210, 190, 205, 220)), at);
        }

        /// <summary>Text on a dark backing so it reads over the trace.</summary>
        private static void DrawTag(DrawingContext g, FormattedText ft, Point at)
        {
            g.FillRectangle(new SolidColorBrush(Color.FromArgb(170, 4, 10, 18)), new Rect(at.X - 2, at.Y, ft.Width + 4, ft.Height));
            g.DrawText(ft, at);
        }

        /// <summary>Band plan sections: a labelled strip along the bottom, with dashed edges.</summary>
        private void DrawBandPlan(DrawingContext g, Rect plot)
        {
            double top = plot.Bottom - BandPlanHeight;
            var edge = new Pen(new SolidColorBrush(Color.FromArgb(110, 142, 165, 190)), 1, DashStyle.Dash);
            foreach (var seg in QoBandPlan.Segments)
            {
                double x0 = Math.Max(plot.Left, X(seg.StartMHz)), x1 = Math.Min(plot.Right, X(seg.EndMHz));
                if (x1 - x0 < 4) continue;
                g.FillRectangle(new SolidColorBrush(Color.FromArgb(55, seg.R, seg.G, seg.B)), new Rect(x0 + 1, top, x1 - x0 - 2, BandPlanHeight));
                g.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(200, seg.R, seg.G, seg.B)), 2), new Point(x0 + 1, top), new Point(x1 - 1, top));
                if (seg.StartMHz > QoBandPlan.Segments[0].StartMHz)
                    g.DrawLine(edge, new Point(x0, plot.Top), new Point(x0, plot.Bottom));
                var ft = T(seg.Name, 9, true, Color.FromArgb(235, 242, 247, 252));
                if (ft.Width > x1 - x0 - 4) ft = T(seg.ShortName, 9, true, Color.FromArgb(235, 242, 247, 252));
                if (ft.Width <= x1 - x0 - 4)
                    g.DrawText(ft, new Point(x0 + (x1 - x0 - ft.Width) / 2, top + (BandPlanHeight - ft.Height) / 2));
            }
        }

        private static void DrawTrace(DrawingContext g, Rect plot, ushort[] data)
        {
            var geo = new StreamGeometry();
            double bottom = plot.Bottom - BandPlanHeight;
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(plot.Left, bottom), true);
                for (int i = 0; i < data.Length; i++)
                {
                    double x = plot.Left + i / (double)Math.Max(1, data.Length - 1) * plot.Width;
                    ctx.LineTo(new Point(x, LevelY(plot, data[i])));
                }
                ctx.LineTo(new Point(plot.Right, bottom));
                ctx.EndFigure(true);
            }
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(220, 60, 140, 230), 0), new GradientStop(Color.FromArgb(200, 20, 60, 140), 1) }
            };
            g.DrawGeometry(fill, null, geo);
        }
    }
}
