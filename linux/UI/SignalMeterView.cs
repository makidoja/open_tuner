using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// Signal tab, as on Windows: four dial meters (Carrier Lock, SR Lock,
    /// RF Power, C/N MER) with moving-coil needles and peak hold, Carrier /
    /// SR / Full lock LEDs between them, and the constellation.
    ///
    /// With the M0CKE PicoTuneWH firmware all of it is live. Standard
    /// firmware and the Winter Hill only send lock state, MER and margin, so
    /// the first dial shows the D margin, SR Lock and RF Power read "not sent" (the SDR on this PC sends both),
    /// and a stream summary replaces the constellation.
    /// </summary>
    public sealed class SignalMeterView : Control
    {
        private const int CarrierMeter = 0, TimingMeter = 1, RfMeter = 2, MerMeter = 3;
        private static readonly string[] FullNames = { "Carrier Lock", "SR Lock", "RF Power", "C/N MER" };
        private static readonly string[,] FullEnds = { { "0", "100" }, { "0", "100" }, { "-100", "-30" }, { "-3", "20" } };
        private static readonly string[] IpNames = { "D Margin", "SR Lock", "RF Power", "C/N MER" };
        private static readonly string[,] IpEnds = { { "0", "10" }, { "0", "100" }, { "-100", "-30" }, { "-3", "20" } };
        private const double RfMin = -100, RfMax = -30, MerMin = -3, MerMax = 20, DMarginMax = 10;
        private const double TimingDefaultScale = 2048;
        private const double NeedleOmega = 11.0, NeedleDamping = 0.7;   // moving-coil feel

        private static readonly Color Muted = LTheme.Muted;
        private static readonly Color Grid = Color.FromRgb(40, 70, 95);
        private static readonly Color Face = Color.FromRgb(7, 19, 31);

        private readonly int _rx;
        private readonly double[] _fraction = new double[4], _needle = new double[4], _velocity = new double[4], _peak = new double[4];
        private readonly DateTime[] _peakTime = new DateTime[4];
        private readonly string[] _value = { "—", "—", "—", "—" };
        private readonly bool[] _available = { true, true, true, true };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Queue<Point> _points = new Queue<Point>();
        private readonly DispatcherTimer _timer;
        private double _lastFrame, _timingScale;
        private DateTime _lastFastRequest = DateTime.MinValue;
        private bool _hasData, _ipMode, _carrierLed, _timingLed, _fullLed, _lastFullLock;
        private string _mode = "CONSTELLATION";
        private string[] _ipLines = new string[0];

        public SignalMeterView(int rx)
        {
            _rx = rx;
            ClipToBounds = true;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += (s, e) => Animate();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _timer.Start();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _timer.Stop();
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>No receiver connected: show the explanation text.</summary>
        private bool _streamMode;

        /// <summary>The window is playing a network stream: no RF signal, so no meters or constellation.</summary>
        public void SetStreamMode(bool stream)
        {
            if (_streamMode == stream) return;
            _streamMode = stream;
            InvalidateVisual();
        }

        public void Clear()
        {
            _hasData = false;
            _points.Clear();
            InvalidateVisual();
        }

        public void Update(ReceiverStatus st)
        {
            _hasData = true;
            bool ip = !st.Enhanced;
            if (ip != _ipMode)
            {
                _ipMode = ip;
                _available[TimingMeter] = !ip;
                _available[RfMeter] = !ip;
                for (int i = 0; i < 4; i++) { _fraction[i] = 0; _peak[i] = 0; _value[i] = "—"; }
            }
            _carrierLed = st.CarrierLock;
            _timingLed = st.TimingLock;
            _fullLed = st.FullLock;
            bool locked = st.Locked;
            double mer = 0;
            bool hasMer = locked && double.TryParse(st.Mer, NumberStyles.Float, CultureInfo.InvariantCulture, out mer);
            if (!hasMer) mer = 0;

            if (!ip)
            {
                // Carrier lock detector integrator: signed 8-bit, about +127 when locked.
                double c = Clamp(st.Ldi / 127.0);
                Set(CarrierMeter, c, Math.Round(c * 100).ToString(CultureInfo.InvariantCulture) + "%");
                // Timing lock level has no fixed full scale: follow the level seen while locked.
                if (st.FullLock && st.Tmg > _timingScale) _timingScale = st.Tmg;
                else if (st.FullLock) _timingScale = Math.Max(st.Tmg, _timingScale * 0.998);
                double scale = _timingScale >= 64 ? _timingScale : TimingDefaultScale;
                double t = Clamp(st.Tmg / scale);
                Set(TimingMeter, t, Math.Round(t * 100).ToString(CultureInfo.InvariantCulture) + "%");
                double rf = st.RfDbm;
                Set(RfMeter, Clamp((rf - RfMin) / (RfMax - RfMin)), rf.ToString("0", CultureInfo.InvariantCulture) + " dBm");
            }
            else
            {
                double d;
                if (locked && double.TryParse(st.Margin, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    Set(CarrierMeter, Clamp(d / DMarginMax), "D" + d.ToString("0.0", CultureInfo.InvariantCulture));
                else Set(CarrierMeter, 0, "—");
                // SR lock and RF power when the source sends them (the SDR on this PC: SR lock is
                // estimated from its decoder, RF power is about: "≈"); otherwise not sent.
                bool haveSr = !double.IsNaN(st.SdrSrLock), haveRf = !double.IsNaN(st.SdrRfDbm);
                _available[TimingMeter] = haveSr;
                _available[RfMeter] = haveRf;
                if (haveSr) Set(TimingMeter, Clamp(st.SdrSrLock / 100.0), Math.Round(st.SdrSrLock).ToString(CultureInfo.InvariantCulture) + "%");
                else Set(TimingMeter, 0, "n/a");
                if (haveRf) Set(RfMeter, Clamp((st.SdrRfDbm - RfMin) / (RfMax - RfMin)), "≈" + st.SdrRfDbm.ToString("0", CultureInfo.InvariantCulture) + " dBm");
                else Set(RfMeter, 0, "n/a");
                _ipLines = IpLines(st);
            }
            Set(MerMeter, hasMer ? Clamp((mer - MerMin) / (MerMax - MerMin)) : 0,
                hasMer ? mer.ToString("0.0", CultureInfo.InvariantCulture) + " dB" : "—");

            // Constellation: keep the last 512 points (persistence), clear when unlocked.
            if (locked && st.Constellation != null)
            {
                for (int i = 0; i < st.Constellation.GetLength(0); i++)
                {
                    _points.Enqueue(new Point(unchecked((sbyte)st.Constellation[i, 0]), unchecked((sbyte)st.Constellation[i, 1])));
                    while (_points.Count > 512) _points.Dequeue();
                }
            }
            else if (!locked) _points.Clear();
            _mode = st.ScanState == 3 ? "DVB-S" : st.ScanState == 2 ? "DVB-S2" : "CONSTELLATION";
            if (locked && !string.IsNullOrEmpty(st.Modcod)) _mode = (st.ScanState == 3 ? "DVB-S  " : "DVB-S2  ") + st.Modcod.Trim();

            if (st.FullLock != _lastFullLock)
            {
                _lastFullLock = st.FullLock;
                Serilog.Log.Information("Signal meters RX{Rx}: full lock {Lock} ({Mode}, LDI {Ldi}, TMG {Tmg}, RF {Rf} dBm, MER {Mer})",
                    _rx + 1, st.FullLock, ip ? "IP" : "enhanced", st.Ldi, st.Tmg,
                    double.IsNaN(st.RfDbm) ? "—" : st.RfDbm.ToString("0", CultureInfo.InvariantCulture), st.Mer);
            }
            InvalidateVisual();
        }

        private static string[] IpLines(ReceiverStatus st)
        {
            var lines = new List<string>();
            string state = st.ScanState == 2 ? "DVB-S2" : st.ScanState == 3 ? "DVB-S" : st.ScanState == 1 ? "Header found" : "Searching";
            lines.Add(st.Locked && !string.IsNullOrEmpty(st.Modcod) ? state + "  " + st.Modcod : state);
            if (st.Locked)
            {
                string frame = st.Frame == "L" ? "Long" : st.Frame == "S" ? "Short" : st.Frame;
                string pilots = st.Pilots == "N" ? "Off" : (st.Pilots == "Y" || st.Pilots == "P") ? "On" : st.Pilots;
                if (!string.IsNullOrEmpty(frame) || !string.IsNullOrEmpty(pilots))
                    lines.Add("Frame " + (string.IsNullOrEmpty(frame) ? "—" : frame) + "  •  Pilots " + (string.IsNullOrEmpty(pilots) ? "—" : pilots));
                if (!string.IsNullOrEmpty(st.VideoType) || !string.IsNullOrEmpty(st.AudioType))
                    lines.Add((string.IsNullOrEmpty(st.VideoType) ? "—" : st.VideoType) + " / " + (string.IsNullOrEmpty(st.AudioType) ? "—" : st.AudioType));
            }
            if (!double.IsNaN(st.SdrCn)) lines.Add("C/N " + st.SdrCn.ToString("0.0", CultureInfo.InvariantCulture) + " dB (spectrum)");
            if (!string.IsNullOrEmpty(st.Lnb)) lines.Add("LNB " + st.Lnb);
            return lines.ToArray();
        }

        private void Set(int i, double value, string text)
        {
            _fraction[i] = value;
            _value[i] = text;
            var now = DateTime.UtcNow;
            // Peak marker: jumps up instantly, holds 2 s, then falls slowly.
            if (value >= _peak[i]) { _peak[i] = value; _peakTime[i] = now; }
            else if ((now - _peakTime[i]).TotalSeconds > 2) _peak[i] = Math.Max(value, _peak[i] - 0.02);
        }

        private static double Clamp(double v) { return double.IsNaN(v) ? 0 : v < 0 ? 0 : v > 1 ? 1 : v; }

        /// <summary>Damped-spring needles, redrawn only while something moves.</summary>
        private void Animate()
        {
            if (!IsVisible) return;
            // MiniTiouner USB: ask the NIM thread for fast (~40 ms) meter reads while the tab is on screen.
            if (_hasData && (_lastFastRequest == DateTime.MinValue || (DateTime.UtcNow - _lastFastRequest).TotalMilliseconds > 300))
            {
                _lastFastRequest = DateTime.UtcNow;
                opentuner.ModernTunerDiagnostics.RequestFastMeters();
            }
            double now = _clock.Elapsed.TotalSeconds;
            double dt = Math.Min(0.05, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            bool moving = false;
            for (int i = 0; i < 4; i++)
            {
                double error = _fraction[i] - _needle[i];
                double accel = NeedleOmega * NeedleOmega * error - 2 * NeedleDamping * NeedleOmega * _velocity[i];
                _velocity[i] += accel * dt;
                _needle[i] += _velocity[i] * dt;
                if (_needle[i] < -0.02) { _needle[i] = -0.02; _velocity[i] = 0; }
                if (_needle[i] > 1.04) { _needle[i] = 1.04; _velocity[i] = 0; }
                if (Math.Abs(error) > 0.001 || Math.Abs(_velocity[i]) > 0.002) moving = true;
            }
            if (moving) InvalidateVisual();
        }

        // ------------------------------------------------------------------ drawing

        private static FormattedText T(string s, double size, bool semi, Color c) { return LTheme.T(s, size, semi, c); }

        /// <summary>Square constellation box on the right when there is room.</summary>
        private bool ConstellationBox(out Rect box)
        {
            double h = Math.Min(Bounds.Height - 6, Bounds.Width * 0.36 + 18);
            double w = h - 18;
            box = new Rect(Bounds.Width - w - 6, Math.Max(3, (Bounds.Height - h) / 2), Math.Max(0, w), Math.Max(0, h));
            return h >= 80 && Bounds.Width - w >= 260;
        }

        public override void Render(DrawingContext g)
        {
            g.FillRectangle(LTheme.B(Color.FromRgb(10, 23, 38)), new Rect(Bounds.Size));
            if (_streamMode)
            {
                var note = T("This window is playing a network stream, so there is no RF signal to measure. " +
                             "The stream's figures are on the TS Info tab; the meters and constellation come back " +
                             "when the window goes back to the receiver.", 12, false, Muted);
                note.MaxTextWidth = Math.Max(50, Bounds.Width - 24);
                g.DrawText(note, new Point(12, 10));
                return;
            }
            if (!_hasData)
            {
                var ft = T("Signal meters show here once a receiver is connected.", 12, false, Muted);
                g.DrawText(ft, new Point(12, 10));
                return;
            }
            Rect box;
            bool showBox = ConstellationBox(out box);
            double boxLeft = showBox && _ipMode && _points.Count == 0
                ? Bounds.Width - 6 - Math.Min(170, Math.Max(box.Width, Bounds.Width * 0.24)) : box.Left;
            double right = showBox ? boxLeft - 8 : Bounds.Width - 6;
            var area = new Rect(22, 4, Math.Max(20, right - 40), Math.Max(20, Bounds.Height - 8));

            double nameH = T("Ag", 11, false, Muted).Height;
            double ledSize = 26;
            double gap = Math.Max(ledSize, T("Carrier", 11, true, Muted).Width) + 12;
            double rowSize = Math.Min(area.Height - nameH - 4, (area.Width - 3 * gap) / 4);
            double gridSize = Math.Min((area.Width - gap) / 2, (area.Height - 2 * nameH - 10) / 2);
            var slots = new Rect[4];
            var leds = new Point[3];
            if (rowSize >= gridSize)
            {
                double size = Math.Max(30, rowSize);
                double total = 4 * size + 3 * gap;
                double left = area.Left + Math.Max(0, (area.Width - total) / 2);
                double top = area.Top + Math.Max(0, (area.Height - size - nameH) / 2);
                for (int i = 0; i < 4; i++) slots[i] = new Rect(left + i * (size + gap), top, size, size + nameH + 2);
                for (int i = 0; i < 3; i++) leds[i] = new Point(slots[i].Right + gap / 2, top + size / 2);
            }
            else
            {
                double size = Math.Max(30, gridSize);
                double total = 2 * size + gap;
                double left = area.Left + Math.Max(0, (area.Width - total) / 2);
                double rowH = size + nameH + 6;
                for (int i = 0; i < 4; i++) slots[i] = new Rect(left + (i % 2) * (size + gap), area.Top + (i / 2) * rowH, size, size + nameH + 2);
                double pitch = (2 * rowH - 6) / 3;
                ledSize = Math.Max(10, Math.Min(ledSize, pitch - nameH - 4));
                for (int i = 0; i < 3; i++) leds[i] = new Point(left + size + gap / 2, area.Top + i * pitch + pitch / 2 - nameH / 2);
            }

            for (int i = 0; i < 4; i++) DrawDial(g, slots[i], nameH, i);
            DrawLed(g, leds[0], ledSize, CarrierColour(), "Carrier");
            DrawLed(g, leds[1], ledSize, TimingColour(), "SR");
            DrawLed(g, leds[2], ledSize, FullColour(), "Full");

            if (showBox)
            {
                if (_ipMode && _points.Count == 0)
                {
                    double w = Math.Min(170, Math.Max(box.Width, Bounds.Width * 0.24));
                    DrawIpSummary(g, new Rect(Bounds.Width - w - 6, box.Top, w, box.Height));
                }
                else DrawConstellation(g, box);
            }
        }

        private Color CarrierColour() { return _carrierLed ? MeterColour(1) : _fraction[CarrierMeter] >= 0.33 ? MeterColour(0.5) : MeterColour(0); }
        private Color TimingColour() { return _timingLed ? MeterColour(1) : _fraction[TimingMeter] >= 0.33 ? MeterColour(0.5) : MeterColour(0); }
        private Color FullColour() { return _fullLed ? MeterColour(1) : _carrierLed && _timingLed ? MeterColour(0.5) : MeterColour(0); }

        private static Color MeterColour(double v)
        {
            if (v < 0.33) return Color.FromRgb(220, 60, 50);
            if (v < 0.66) return Color.FromRgb(235, 180, 40);
            return Color.FromRgb(60, 200, 90);
        }

        private static double Angle(double v) { return (135 + 270 * Clamp(v)) * Math.PI / 180; }

        private static Point On(Point c, double angle, double r) { return new Point(c.X + Math.Cos(angle) * r, c.Y + Math.Sin(angle) * r); }

        private void DrawDial(DrawingContext g, Rect cell, double nameH, int index)
        {
            double size = cell.Width;
            if (size < 30) return;
            var face = new Rect(cell.Left, cell.Top + 1, size, size);
            var c = face.Center;
            double radius = size / 2;
            string[] names = _ipMode ? IpNames : FullNames;
            string[,] ends = _ipMode ? IpEnds : FullEnds;

            g.DrawEllipse(LTheme.B(Face), new Pen(LTheme.B(Grid), 1.5), c, radius, radius);
            double fs = size >= 90 ? 11 : 9;
            if (!_available[index])
            {
                var na = T("Not sent", fs, false, Muted);
                g.DrawText(na, new Point(c.X - na.Width / 2, c.Y - na.Height / 2));
                var nn = T(names[index], 11, false, Color.FromRgb(90, 110, 130));
                g.DrawText(nn, new Point(c.X - nn.Width / 2, face.Bottom + 2));
                return;
            }

            double arcR = radius - Math.Max(4, size / 12);
            double zone = Math.Max(2, size / 22);
            Arc(g, c, arcR, 0, 0.33, Color.FromArgb(170, 220, 60, 50), zone);
            Arc(g, c, arcR, 0.33, 0.66, Color.FromArgb(170, 235, 180, 40), zone);
            Arc(g, c, arcR, 0.66, 1.0, Color.FromArgb(170, 60, 200, 90), zone);
            var tick = new Pen(LTheme.B(Muted), 1);
            for (int t = 0; t <= 10; t++)
            {
                double a = Angle(t / 10.0);
                double inner = arcR - zone - (t % 5 == 0 ? size / 10 : size / 18);
                g.DrawLine(tick, On(c, a, inner), On(c, a, arcR - zone));
            }
            if (size >= 84)
            {
                var e0 = T(ends[index, 0], fs - 1, false, Muted);
                var e1 = T(ends[index, 1], fs - 1, false, Muted);
                var p0 = On(c, Angle(0), arcR * 0.62); var p1 = On(c, Angle(1), arcR * 0.62);
                g.DrawText(e0, new Point(p0.X - e0.Width / 2, p0.Y - e0.Height / 2));
                g.DrawText(e1, new Point(p1.X - e1.Width / 2, p1.Y - e1.Height / 2));
            }

            if (_peak[index] > 0.005)
            {
                double a = Angle(_peak[index]);
                g.DrawLine(new Pen(Brushes.White, Math.Max(2, size / 40)), On(c, a, arcR - zone * 2.5), On(c, a, arcR + 1));
            }
            double na2 = (135 + 270 * _needle[index]) * Math.PI / 180;
            g.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(235, 50, 40)), Math.Max(2, size / 30), lineCap: PenLineCap.Round), c, On(c, na2, arcR - 2));
            double hub = Math.Max(5, size / 9);
            g.DrawEllipse(LTheme.B(Color.FromRgb(70, 85, 100)), null, c, hub / 2, hub / 2);

            var val = T(_value[index], fs, true, LTheme.Text);
            g.DrawText(val, new Point(c.X - val.Width / 2, c.Y + radius * 0.62 - val.Height / 2));
            var name = T(names[index], 11, false, Muted);
            g.DrawText(name, new Point(c.X - name.Width / 2, face.Bottom + 2));
        }

        private static void Arc(DrawingContext g, Point c, double r, double from, double to, Color colour, double width)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                double a0 = Angle(from), a1 = Angle(to);
                ctx.BeginFigure(On(c, a0, r), false);
                ctx.ArcTo(On(c, a1, r), new Size(r, r), 0, (to - from) * 270 > 180, SweepDirection.Clockwise);
                ctx.EndFigure(false);
            }
            g.DrawGeometry(null, new Pen(new SolidColorBrush(colour), width), geo);
        }

        private static void DrawLed(DrawingContext g, Point centre, double d, Color core, string label)
        {
            var rect = new Rect(centre.X - d / 2, centre.Y - d / 2, d, d);
            var dark = Color.FromRgb((byte)(core.R / 2), (byte)(core.G / 2), (byte)(core.B / 2));
            var light = Color.FromRgb((byte)Math.Min(255, core.R + 60), (byte)Math.Min(255, core.G + 60), (byte)Math.Min(255, core.B + 60));
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.2, 0.1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.8, 0.9, RelativeUnit.Relative),
                GradientStops = { new GradientStop(light, 0), new GradientStop(dark, 1) }
            };
            g.DrawEllipse(fill, new Pen(new SolidColorBrush(Color.FromRgb(10, 20, 30)), 1.5), rect.Center, d / 2, d / 2);
            double h = Math.Max(3, d / 4);
            g.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null, new Point(rect.Left + d / 4 + h / 2, rect.Top + d / 6 + h / 2), h / 2, h / 2);
            var ft = T(label, 11, true, LTheme.Text);
            g.DrawText(ft, new Point(centre.X - ft.Width / 2, rect.Bottom + 2));
        }

        private void DrawConstellation(DrawingContext g, Rect box)
        {
            double side = Math.Max(10, Math.Min(box.Width, box.Height - 18));
            var plot = new Rect(box.Left + (box.Width - side) / 2, box.Top, side, side);
            g.FillRectangle(LTheme.B(Face), plot);
            g.DrawRectangle(new Pen(LTheme.B(Color.FromRgb(65, 95, 120)), 1), plot);
            var axis = new Pen(LTheme.B(Color.FromRgb(55, 110, 135)), 1);
            var c = plot.Center;
            g.DrawLine(axis, new Point(c.X, plot.Top), new Point(c.X, plot.Bottom));
            g.DrawLine(axis, new Point(plot.Left, c.Y), new Point(plot.Right, c.Y));
            var dot = new SolidColorBrush(Color.FromRgb(255, 218, 48));
            foreach (var p in _points)
                g.DrawEllipse(dot, null, new Point(c.X + p.X / 128.0 * side / 2, c.Y - p.Y / 128.0 * side / 2), 1.2, 1.2);
            var mode = T(_mode, 11, true, LTheme.Text);
            g.DrawText(mode, new Point(c.X - mode.Width / 2, plot.Bottom + 3));
        }

        private void DrawIpSummary(DrawingContext g, Rect box)
        {
            g.FillRectangle(LTheme.B(Face), box);
            g.DrawRectangle(new Pen(LTheme.B(Grid), 1), box);
            double y = box.Top + 6;
            double fs = box.Height < 110 ? 10 : 11;
            using var clip = g.PushClip(box.Deflate(2));
            for (int i = 0; i < _ipLines.Length; i++)
            {
                var ft = T(_ipLines[i], fs, i == 0, i == 0 ? LTheme.Text : Muted);
                if (y + ft.Height > box.Bottom - 16) break;
                g.DrawText(ft, new Point(box.Left + Math.Max(4, (box.Width - ft.Width) / 2), y));
                y += ft.Height + 3;
            }
            var foot = T("No constellation over IP", 9, false, Muted);
            g.DrawText(foot, new Point(box.Left + Math.Max(2, (box.Width - foot.Width) / 2), box.Bottom - foot.Height - 5));
        }
    }
}
