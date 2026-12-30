using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace opentuner
{
    // "Signal" info tab for USB MiniTiouner / PicoTuner: lock LEDs, bar meters
    // and the constellation, for peaking up weak signals. Values come from the
    // NIM thread's fast meter reads (ModernTunerDiagnostics), which only run
    // while one of these panels is on screen.
    //
    // IP mode (PicoTuner Ethernet / WinterHill): the UDP status carries only
    // demod state, MER, D margin and stream details, so the panel shows lock
    // LEDs, D margin and MER dials, a stream summary in place of the
    // constellation, and marks RF power / SR lock as not available.
    internal sealed class ModernSignalMeterPanel : Control
    {
        private static readonly Font LabelFont = new Font("Segoe UI", 8f);
        private static readonly Font ValueFont = new Font("Segoe UI Semibold", 8f);
        private static readonly Font LedFont = new Font("Segoe UI Semibold", 8f);
        private static readonly Font SmallFont = new Font("Segoe UI", 6.5f);
        private static readonly Color TextColour = Color.FromArgb(242, 247, 252);
        private static readonly Color MutedColour = Color.FromArgb(142, 165, 190);
        private static readonly Color GridColour = Color.FromArgb(40, 70, 95);

        private const int CarrierMeter = 0, TimingMeter = 1, RfMeter = 2, MerMeter = 3;
        private static readonly string[] UsbDialNames = { "Carrier Lock", "SR Lock", "RF Power", "C/N MER" };
        private static readonly string[,] UsbScaleEnds = { { "0", "100" }, { "0", "100" }, { "-100", "-30" }, { "-3", "20" } };
        private static readonly string[] IpDialNames = { "D Margin", "SR Lock", "RF Power", "C/N MER" };
        private static readonly string[,] IpScaleEnds = { { "0", "10" }, { "0", "100" }, { "-100", "-30" }, { "-3", "20" } };
        private const double DMarginMax = 10;

        private string[] DialNames = UsbDialNames;
        private string[,] ScaleEnds = UsbScaleEnds;
        private readonly bool[] available = { true, true, true, true };
        private bool ipMode;
        // IP-mode source that also sends constellation points (Longmynd).
        private bool ipConstellation;
        private string[] ipLines = new string[0];

        private const double RfMin = -100, RfMax = -30;
        private const double MerMin = -3, MerMax = 20;
        private const double TimingDefaultScale = 2048;

        private readonly int tuner;
        private readonly Timer timer;
        private readonly ModernConstellationControl constellation;
        private readonly double[] fraction = new double[4];
        // Needle ballistics: displayed position and velocity per dial.
        private readonly double[] needle = new double[4];
        private readonly double[] needleVelocity = new double[4];
        private readonly System.Diagnostics.Stopwatch frameClock = System.Diagnostics.Stopwatch.StartNew();
        private double lastFrameSeconds;
        // Spring-damper tuned to feel like a moving-coil meter: about 0.3 s to
        // settle, with a slight (~5%) overshoot.
        private const double NeedleOmega = 11.0;   // natural frequency, rad/s
        private const double NeedleDamping = 0.7;  // damping ratio
        private readonly double[] peak = new double[4];
        private readonly DateTime[] peakTime = new DateTime[4];
        private readonly string[] valueText = { "—", "—", "—", "—" };
        private bool carrierLed, timingLed, fullLed, hasData, lastFullLock;
        private long lastSequence = -1;
        private byte[,] lastConstellation;
        private double timingScale;

        public ModernSignalMeterPanel(int tuner)
        {
            this.tuner = tuner;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Color.FromArgb(13, 28, 45);

            constellation = new ModernConstellationControl
            {
                BackColor = BackColor,
                Visible = false
            };
            Controls.Add(constellation);

            // 40 ms UI refresh: the NIM thread produces new readings about every
            // 40-60 ms while the panel is visible, so each one is drawn promptly.
            // ~60 fps redraw for smooth needles; new readings arrive every ~40 ms.
            timer = new Timer { Interval = 16 };
            timer.Tick += delegate { Poll(); };
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        private void Poll()
        {
            // Control.Visible is false when any parent is hidden, so this is
            // only true while this receiver's Signal tab is actually showing.
            if (IsDisposed || !IsHandleCreated) return;
            // Hidden (another tab, or the receiver not shown): check 4 times a second instead of 60
            // (four receivers' meters woke the UI 240 times a second while nobody was looking).
            int wanted = Visible ? 16 : 250;
            if (timer.Interval != wanted) timer.Interval = wanted;
            if (!Visible) return;
            ModernTunerDiagnostics.RequestFastMeters();

            ModernTunerDiagnosticSnapshot s = ModernTunerDiagnostics.GetSnapshot(tuner);
            bool fresh = s != null && s.MetersValid &&
                (DateTime.UtcNow - s.MeterUpdatedUtc).TotalSeconds < 2.5;
            // WinterHill status arrives about every 0.5 s.
            bool ipFresh = !fresh && s != null && s.IpValid &&
                (DateTime.UtcNow - s.IpUpdatedUtc).TotalSeconds < 3;
            if (ipFresh)
            {
                SetMode(true);
                PollIp(s);
                return;
            }
            if (fresh) SetMode(false);
            if (!fresh)
            {
                if (hasData)
                {
                    hasData = false;
                    PlaceConstellation();
                    Invalidate();
                }
                return;
            }
            if (s.MeterSequence == lastSequence && hasData)
            {
                AnimateNeedles();
                return;
            }
            lastSequence = s.MeterSequence;
            hasData = true;

            carrierLed = s.CarrierLock;
            timingLed = s.TimingLock;
            fullLed = s.FullLock;

            // Carrier lock detector integrator: signed 8-bit, saturates near +127 when locked.
            SetMeter(CarrierMeter, Clamp(s.CarrierLevel / 127.0),
                Math.Round(Clamp(s.CarrierLevel / 127.0) * 100).ToString(CultureInfo.InvariantCulture) + "%");

            // Timing lock level has no fixed full scale across symbol rates, so
            // the scale follows the level seen while fully locked.
            if (s.FullLock && s.TimingLevel > timingScale) timingScale = s.TimingLevel;
            else if (s.FullLock) timingScale = Math.Max(s.TimingLevel, timingScale * 0.998);
            double scale = timingScale >= 64 ? timingScale : TimingDefaultScale;
            SetMeter(TimingMeter, Clamp(s.TimingLevel / scale),
                Math.Round(Clamp(s.TimingLevel / scale) * 100).ToString(CultureInfo.InvariantCulture) + "%");

            SetMeter(RfMeter, Clamp((s.RfDbm - RfMin) / (RfMax - RfMin)),
                s.RfDbm.ToString(CultureInfo.InvariantCulture) + " dBm");

            bool demodLocked = s.DemodStatus == 2 || s.DemodStatus == 3;
            double mer = s.MerTenths / 10.0;
            if (demodLocked)
                SetMeter(MerMeter, Clamp((mer - MerMin) / (MerMax - MerMin)),
                    mer.ToString("0.0", CultureInfo.InvariantCulture) + " dB");
            else
                SetMeter(MerMeter, 0, "—");

            if (s.FullLock != lastFullLock)
            {
                lastFullLock = s.FullLock;
                Serilog.Log.Information("Signal meters RX{Rx}: full lock {Lock} (LDI {Ldi}, TMG level {Tmg}, RF {Rf} dBm, MER {Mer} dB)",
                    tuner + 1, s.FullLock, s.CarrierLevel, s.TimingLevel, s.RfDbm,
                    mer.ToString("0.0", CultureInfo.InvariantCulture));
            }

            UpdateConstellation(demodLocked ? s.Constellation : null, s.DemodStatus);
            PlaceConstellation();
            AnimateNeedles();
            Invalidate();
        }

        private void SetMode(bool ip)
        {
            if (ipMode == ip) return;
            ipMode = ip;
            DialNames = ip ? IpDialNames : UsbDialNames;
            ScaleEnds = ip ? IpScaleEnds : UsbScaleEnds;
            available[TimingMeter] = !ip;
            available[RfMeter] = !ip;
            for (int i = 0; i < 4; i++) { fraction[i] = 0; peak[i] = 0; valueText[i] = "—"; }
            lastSequence = -1;
            ipLines = new string[0];
            ipConstellation = false;
            PlaceConstellation();
            Invalidate();
        }

        private void PollIp(ModernTunerDiagnosticSnapshot s)
        {
            if (s.IpSequence == lastSequence && hasData)
            {
                AnimateNeedles();
                return;
            }
            lastSequence = s.IpSequence;
            hasData = true;

            bool header = s.IpState >= 1;
            bool locked = s.IpState == 2 || s.IpState == 3;
            carrierLed = header;
            timingLed = header;
            fullLed = locked;

            if (locked && !double.IsNaN(s.IpDMargin))
                SetMeter(CarrierMeter, Clamp(s.IpDMargin / DMarginMax),
                    "D" + s.IpDMargin.ToString("0.0", CultureInfo.InvariantCulture));
            else
                SetMeter(CarrierMeter, 0, "—");
            // SR lock when the source reports it (the SDR on this PC: an estimate from its decoder).
            bool haveSr = !double.IsNaN(s.IpSrLock);
            if (available[TimingMeter] != haveSr) { available[TimingMeter] = haveSr; Invalidate(); }
            if (haveSr) SetMeter(TimingMeter, Clamp(s.IpSrLock / 100.0), Math.Round(s.IpSrLock).ToString(CultureInfo.InvariantCulture) + "%");
            else SetMeter(TimingMeter, 0, "n/a");
            // RF power when the source reports it (Longmynd AGC; the SDR, about: "≈"); otherwise not sent.
            bool haveRf = !double.IsNaN(s.IpRfDbm);
            if (available[RfMeter] != haveRf) { available[RfMeter] = haveRf; Invalidate(); }
            if (haveRf)
                SetMeter(RfMeter, Clamp((s.IpRfDbm - RfMin) / (RfMax - RfMin)),
                    (s.IpRfApprox ? "≈" : "") + s.IpRfDbm.ToString("0", CultureInfo.InvariantCulture) + " dBm");
            else
                SetMeter(RfMeter, 0, "n/a");
            if (locked && !double.IsNaN(s.IpMer))
                SetMeter(MerMeter, Clamp((s.IpMer - MerMin) / (MerMax - MerMin)),
                    s.IpMer.ToString("0.0", CultureInfo.InvariantCulture) + " dB");
            else
                SetMeter(MerMeter, 0, "—");

            ipLines = BuildIpLines(s, locked);

            // Constellation points from the source replace the stream summary box.
            ipConstellation = locked && s.Constellation != null;
            UpdateConstellation(ipConstellation ? s.Constellation : null, (byte)(s.IpState == 3 ? 3 : 2));

            if (locked != lastFullLock)
            {
                lastFullLock = locked;
                Serilog.Log.Information("Signal meters RX{Rx} (IP): full lock {Lock} (state {State}, MER {Mer}, D {D})",
                    tuner + 1, locked, s.IpState,
                    double.IsNaN(s.IpMer) ? "—" : s.IpMer.ToString("0.0", CultureInfo.InvariantCulture),
                    double.IsNaN(s.IpDMargin) ? "—" : s.IpDMargin.ToString("0.0", CultureInfo.InvariantCulture));
            }

            PlaceConstellation();
            AnimateNeedles();
            Invalidate();
        }

        private static string[] BuildIpLines(ModernTunerDiagnosticSnapshot s, bool locked)
        {
            System.Collections.Generic.List<string> lines = new System.Collections.Generic.List<string>();
            string state = s.IpState == 2 ? "DVB-S2" : s.IpState == 3 ? "DVB-S" :
                s.IpState == 1 ? "Header found" : "Searching";
            lines.Add(locked && !string.IsNullOrEmpty(s.IpModcod) ? state + "  " + s.IpModcod : state);
            if (locked)
            {
                string frame = s.IpFrame == "L" ? "Long" : s.IpFrame == "S" ? "Short" : s.IpFrame;
                string pilots = s.IpPilots == "N" ? "Off" : (s.IpPilots == "Y" || s.IpPilots == "P") ? "On" : s.IpPilots;
                if (!string.IsNullOrEmpty(frame) || !string.IsNullOrEmpty(pilots))
                    lines.Add("Frame " + (frame ?? "—") + "  •  Pilots " + (pilots ?? "—"));
                if (!string.IsNullOrEmpty(s.IpVideo) || !string.IsNullOrEmpty(s.IpAudio))
                    lines.Add((s.IpVideo ?? "—") + " / " + (s.IpAudio ?? "—"));
            }
            if (!double.IsNaN(s.IpCn)) lines.Add("C/N " + s.IpCn.ToString("0.0", CultureInfo.InvariantCulture) + " dB (spectrum)");
            if (!string.IsNullOrEmpty(s.IpLnb)) lines.Add("LNB " + s.IpLnb);
            return lines.ToArray();
        }

        // Advance each needle towards its reading as a damped spring and redraw
        // only while something is still moving.
        private void AnimateNeedles()
        {
            double now = frameClock.Elapsed.TotalSeconds;
            double dt = Math.Min(0.05, Math.Max(0.001, now - lastFrameSeconds));
            lastFrameSeconds = now;
            bool moving = false;
            for (int i = 0; i < 4; i++)
            {
                double error = fraction[i] - needle[i];
                double accel = NeedleOmega * NeedleOmega * error - 2 * NeedleDamping * NeedleOmega * needleVelocity[i];
                needleVelocity[i] += accel * dt;
                needle[i] += needleVelocity[i] * dt;
                // End stops, like a real movement.
                if (needle[i] < -0.02) { needle[i] = -0.02; needleVelocity[i] = 0; }
                if (needle[i] > 1.04) { needle[i] = 1.04; needleVelocity[i] = 0; }
                if (Math.Abs(error) > 0.001 || Math.Abs(needleVelocity[i]) > 0.002) moving = true;
            }
            if (moving) Invalidate();
        }

        private void UpdateConstellation(byte[,] points, byte demodStatus)
        {
            if (points == null)
            {
                if (lastConstellation != null) constellation.UpdateData(null, "CONSTELLATION");
                lastConstellation = null;
                return;
            }
            if (SamePoints(points, lastConstellation)) return;
            lastConstellation = points;
            constellation.UpdateData(points, demodStatus == 3 ? "DVB-S" : "DVB-S2");
        }

        private static bool SamePoints(byte[,] a, byte[,] b)
        {
            if (a == null || b == null || a.GetLength(0) != b.GetLength(0) || a.GetLength(1) != b.GetLength(1))
                return false;
            for (int i = 0; i < a.GetLength(0); i++)
                for (int j = 0; j < a.GetLength(1); j++)
                    if (a[i, j] != b[i, j]) return false;
            return true;
        }

        private void SetMeter(int index, double value, string text)
        {
            fraction[index] = value;
            valueText[index] = text;
            DateTime now = DateTime.UtcNow;
            // Peak marker: jumps up instantly, holds 2 s, then falls slowly.
            if (value >= peak[index]) { peak[index] = value; peakTime[index] = now; }
            else if ((now - peakTime[index]).TotalSeconds > 2)
                peak[index] = Math.Max(value, peak[index] - 0.02);
        }

        private static double Clamp(double v)
        {
            if (double.IsNaN(v)) return 0;
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }

        // Constellation on the right when there is room for a usable square.
        private bool ConstellationArea(out Rectangle plot)
        {
            return ConstellationBox(Size, out plot);
        }

        // Shared by the Current and Signal tabs (both pages are the same size),
        // so the constellation box is identical on both and does not jump when
        // switching tabs.
        internal static bool ConstellationBox(Size page, out Rectangle plot)
        {
            // Box 2 px narrower than tall gives a square plot inside it,
            // centred vertically in the page (tall 4 RX panels leave space
            // above and below; wide panels fill the height anyway).
            int height = Math.Min(page.Height - 6, (int)(page.Width * 0.36) + 2);
            int width = height - 2;
            int top = Math.Max(3, (page.Height - height) / 2);
            plot = new Rectangle(page.Width - width - 4, top, Math.Max(0, width), Math.Max(0, height));
            return height >= 70 && page.Width - width >= 200;
        }

        private void PlaceConstellation()
        {
            Rectangle plot = Rectangle.Empty;
            bool show = !streamMode && hasData && (!ipMode || ipConstellation) && ConstellationArea(out plot);
            if (show && constellation.Bounds != plot) constellation.Bounds = plot;
            if (constellation.Visible != show) constellation.Visible = show;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PlaceConstellation();
        }

        private bool streamMode;

        /// <summary>The window is playing a network stream: no RF signal, so no meters or constellation.</summary>
        internal bool StreamMode
        {
            get { return streamMode; }
            set
            {
                if (streamMode == value) return;
                streamMode = value;
                if (constellation != null) PlaceConstellation();
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (streamMode)
            {
                TextRenderer.DrawText(g,
                    "This window is playing a network stream, so there is no RF signal to measure.\n\n" +
                    "The stream's figures are on the TS Info tab. The meters and constellation come back " +
                    "when the window goes back to the receiver.",
                    LabelFont, new Rectangle(8, 4, Math.Max(10, Width - 16), Math.Max(10, Height - 8)),
                    MutedColour, TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top);
                return;
            }

            if (!hasData)
            {
                TextRenderer.DrawText(g,
                    "Signal meters are available with a MiniTiouner or PicoTuner connected by USB, " +
                    "or a PicoTuner / WinterHill connected over IP.",
                    LabelFont, new Rectangle(8, 4, Math.Max(10, Width - 16), Math.Max(10, Height - 8)),
                    MutedColour, TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top);
                return;
            }

            int textHeight = TextRenderer.MeasureText("Ag", LabelFont).Height;
            Rectangle plot;
            int right = ConstellationArea(out plot) ? plot.Left - 6 : Width - 6;

            // Four dial meters with the Carrier, SR and Full LEDs in the gaps.
            Rectangle area = new Rectangle(4, 3, Math.Max(20, right - 4), Math.Max(20, Height - 6));
            Rectangle[] slots;
            Point[] leds;
            int ledSize;
            ComputeLayout(area, out slots, out leds, out ledSize);
            // Centre the dial block vertically, on the same centre line as the
            // constellation box, so tall panels do not leave the dials at the top.
            int blockTop = int.MaxValue, blockBottom = int.MinValue;
            for (int i = 0; i < 4; i++)
            {
                blockTop = Math.Min(blockTop, slots[i].Top);
                blockBottom = Math.Max(blockBottom, slots[i].Bottom);
            }
            int dy = Math.Max(0, (Height - (blockBottom - blockTop)) / 2 - blockTop);
            if (dy > 0)
            {
                for (int i = 0; i < 4; i++) slots[i].Offset(0, dy);
                for (int i = 0; i < 3; i++) leds[i].Offset(0, dy);
            }
            for (int i = 0; i < 4; i++)
                DrawDial(g, slots[i], textHeight, i);
            DrawLed(g, leds[0], ledSize, CarrierLedColour(), "Carrier");
            DrawLed(g, leds[1], ledSize, TimingLedColour(), "SR");
            DrawLed(g, leds[2], ledSize, FullLedColour(), "Full");
            if (ipMode && !ipConstellation && ConstellationArea(out plot)) DrawIpSummary(g, plot);
        }

        // Stream summary in the constellation's place: the WinterHill UDP
        // status has no constellation points.
        private void DrawIpSummary(Graphics g, Rectangle box)
        {
            g.FillRectangle(FaceBrush, box);
            g.DrawRectangle(BoxRimPen, box.Left, box.Top, box.Width - 1, box.Height - 1);
            Font font = box.Width >= 120 ? ValueFont : SmallFont;
            int lineHeight = TextRenderer.MeasureText("Ag", font).Height + 2;
            int y = box.Top + 6;
            for (int i = 0; i < ipLines.Length && y + lineHeight <= box.Bottom - lineHeight; i++, y += lineHeight)
                TextRenderer.DrawText(g, ipLines[i], font, new Rectangle(box.Left + 4, y, box.Width - 8, lineHeight),
                    i == 0 ? TextColour : MutedColour,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            int footer = TextRenderer.MeasureText("Ag", SmallFont).Height;
            TextRenderer.DrawText(g, "No constellation over IP", SmallFont,
                new Rectangle(box.Left + 2, box.Bottom - footer - 4, box.Width - 4, footer), MutedColour,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        // LED colours follow the meters: green locked, amber close, red not locked.
        private Color CarrierLedColour()
        {
            if (carrierLed) return MeterColour(1);
            return fraction[CarrierMeter] >= 0.33 ? MeterColour(0.5) : MeterColour(0);
        }

        private Color TimingLedColour()
        {
            if (timingLed) return MeterColour(1);
            return fraction[TimingMeter] >= 0.33 ? MeterColour(0.5) : MeterColour(0);
        }

        private Color FullLedColour()
        {
            if (fullLed) return MeterColour(1);
            return carrierLed && timingLed ? MeterColour(0.5) : MeterColour(0);
        }

        // Four meter slots (a dial face plus its name underneath) and the three
        // LED centres. Wide panels: one row, LEDs in the three gaps at dial
        // centre height. Narrow, tall panels (4 RX): 2 x 2 grid with the LEDs in
        // a column between the two columns.
        private void ComputeLayout(Rectangle area, out Rectangle[] slots, out Point[] leds, out int ledSize)
        {
            int nameHeight = TextRenderer.MeasureText("Ag", LabelFont).Height;
            ledSize = 2 * Math.Max(10, TextRenderer.MeasureText("Ag", LedFont).Height - 2);
            int gap = Math.Max(ledSize, TextRenderer.MeasureText("Carrier", LedFont).Width) + 10;

            int rowSize = Math.Min(area.Height - nameHeight - 3, (area.Width - 3 * gap) / 4);
            int gridSize = Math.Min((area.Width - gap) / 2, (area.Height - 2 * nameHeight - 8) / 2);
            slots = new Rectangle[4];
            leds = new Point[3];
            if (rowSize >= gridSize)
            {
                int size = Math.Max(20, rowSize);
                int total = 4 * size + 3 * gap;
                int left = area.Left + Math.Max(0, (area.Width - total) / 2);
                for (int i = 0; i < 4; i++)
                    slots[i] = new Rectangle(left + i * (size + gap), area.Top, size, size + nameHeight + 2);
                int ledY = area.Top + size / 2;
                for (int i = 0; i < 3; i++)
                    leds[i] = new Point(slots[i].Right + gap / 2, ledY);
            }
            else
            {
                int size = Math.Max(20, gridSize);
                int total = 2 * size + gap;
                int left = area.Left + Math.Max(0, (area.Width - total) / 2);
                int rowHeight = size + nameHeight + 6;
                for (int i = 0; i < 4; i++)
                    slots[i] = new Rectangle(left + (i % 2) * (size + gap), area.Top + (i / 2) * rowHeight,
                        size, size + nameHeight + 2);
                int ledX = left + size + gap / 2;
                // Space the three LEDs evenly down the column, each with its
                // label underneath, so a short panel never overlaps them.
                int labelHeight = TextRenderer.MeasureText("Ag", LedFont).Height;
                int columnHeight = 2 * rowHeight - 6;
                int pitch = columnHeight / 3;
                ledSize = Math.Max(8, Math.Min(ledSize, pitch - labelHeight - 4));
                int unit = ledSize + 2 + labelHeight;
                for (int i = 0; i < 3; i++)
                    leds[i] = new Point(ledX,
                        area.Top + i * pitch + Math.Max(0, (pitch - unit) / 2) + ledSize / 2);
            }
        }

        private void DrawDial(Graphics g, Rectangle cell, int nameHeight, int index)
        {
            int size = cell.Width;
            if (size < 30) return;
            Rectangle face = new Rectangle(cell.Left, cell.Top + 1, size, size);
            float cx = face.Left + size / 2f, cy = face.Top + size / 2f;
            float radius = size / 2f;

            g.FillEllipse(FaceBrush, face);
            g.DrawEllipse(DialRimPen, face);

            if (!available[index])
            {
                // Not provided by this source (WinterHill/IP): dim face, no needle.
                Rectangle naRect = new Rectangle(face.Left, face.Top, face.Width, face.Height);
                TextRenderer.DrawText(g, "Not sent\nover IP", size >= 90 ? LabelFont : SmallFont, naRect, MutedColour,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                Rectangle naName = new Rectangle(cell.Left - 8, face.Bottom + 1, cell.Width + 16, nameHeight);
                TextRenderer.DrawText(g, DialNames[index], LabelFont, naName, Color.FromArgb(90, 110, 130),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding |
                    TextFormatFlags.EndEllipsis);
                return;
            }

            // 270 degree scale from bottom-left (135) clockwise to bottom-right (45),
            // with red / amber / green zones.
            float arcRadius = radius - Math.Max(4, size / 12f);
            RectangleF arc = new RectangleF(cx - arcRadius, cy - arcRadius, arcRadius * 2, arcRadius * 2);
            float zoneWidth = Math.Max(2f, size / 22f);
            DrawZone(g, arc, 0, 0.33, Color.FromArgb(220, 60, 50), zoneWidth);
            DrawZone(g, arc, 0.33, 0.66, Color.FromArgb(235, 180, 40), zoneWidth);
            DrawZone(g, arc, 0.66, 1.0, Color.FromArgb(60, 200, 90), zoneWidth);
            Pen tick = TickPen;
            {
                for (int t = 0; t <= 10; t++)
                {
                    double a = Angle(t / 10.0);
                    float inner = arcRadius - zoneWidth - (t % 5 == 0 ? size / 10f : size / 18f);
                    float outer = arcRadius - zoneWidth;
                    g.DrawLine(tick, cx + (float)Math.Cos(a) * inner, cy + (float)Math.Sin(a) * inner,
                        cx + (float)Math.Cos(a) * outer, cy + (float)Math.Sin(a) * outer);
                }
            }

            // Scale end labels, inside the dial near the start and end of the arc.
            Font small = size >= 90 ? LabelFont : SmallFont;
            DrawAt(g, ScaleEnds[index, 0], small, cx, cy, Angle(0), arcRadius * 0.62f, MutedColour);
            DrawAt(g, ScaleEnds[index, 1], small, cx, cy, Angle(1), arcRadius * 0.62f, MutedColour);

            // Peak marker on the scale, then the needle.
            if (peak[index] > 0.005)
            {
                double a = Angle(peak[index]);
                using (Pen mark = new Pen(Color.White, Math.Max(2f, size / 40f)))
                    g.DrawLine(mark, cx + (float)Math.Cos(a) * (arcRadius - zoneWidth * 2.5f),
                        cy + (float)Math.Sin(a) * (arcRadius - zoneWidth * 2.5f),
                        cx + (float)Math.Cos(a) * (arcRadius + 1), cy + (float)Math.Sin(a) * (arcRadius + 1));
            }
            double needleAngle = (135 + 270 * needle[index]) * Math.PI / 180;
            using (Pen needlePen = new Pen(Color.FromArgb(235, 50, 40), Math.Max(2f, size / 30f)))
            {
                needlePen.StartCap = LineCap.Round;
                needlePen.EndCap = LineCap.Round;
                g.DrawLine(needlePen, cx, cy, cx + (float)Math.Cos(needleAngle) * (arcRadius - 2),
                    cy + (float)Math.Sin(needleAngle) * (arcRadius - 2));
            }
            float hub = Math.Max(5f, size / 9f);
            g.FillEllipse(HubBrush, cx - hub / 2, cy - hub / 2, hub, hub);

            // Value in the gap at the bottom of the dial; name underneath.
            Rectangle valueRect = new Rectangle(face.Left, (int)(cy + radius * 0.35f), face.Width,
                (int)(radius * 0.6f));
            TextRenderer.DrawText(g, valueText[index], size >= 90 ? ValueFont : SmallFont, valueRect, TextColour,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            Rectangle nameRect = new Rectangle(cell.Left - 8, face.Bottom + 1, cell.Width + 16, nameHeight);
            TextRenderer.DrawText(g, DialNames[index], LabelFont, nameRect, MutedColour,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis);
        }

        // Made once, not on every repaint (the meters redraw up to 60 times a second while shown).
        private static readonly SolidBrush FaceBrush = new SolidBrush(Color.FromArgb(7, 19, 31));
        private static readonly Pen BoxRimPen = new Pen(GridColour, 1f);
        private static readonly Pen DialRimPen = new Pen(GridColour, 1.5f);
        private static readonly Pen TickPen = new Pen(MutedColour, 1f);
        private static readonly SolidBrush HubBrush = new SolidBrush(Color.FromArgb(70, 85, 100));
        private static readonly Pen LedRimPen = new Pen(Color.FromArgb(10, 20, 30), 1.5f);
        private static readonly SolidBrush ShineBrush = new SolidBrush(Color.FromArgb(120, 255, 255, 255));

        private static double Angle(double value)
        {
            return (135 + 270 * Clamp(value)) * Math.PI / 180;
        }

        private static void DrawZone(Graphics g, RectangleF arc, double from, double to, Color colour, float width)
        {
            using (Pen pen = new Pen(Color.FromArgb(170, colour), width))
                g.DrawArc(pen, arc, (float)(135 + 270 * from), (float)(270 * (to - from)));
        }

        private static void DrawAt(Graphics g, string text, Font font, float cx, float cy, double angle,
            float distance, Color colour)
        {
            Size size = TextRenderer.MeasureText(text, font);
            int x = (int)(cx + Math.Cos(angle) * distance - size.Width / 2f);
            int y = (int)(cy + Math.Sin(angle) * distance - size.Height / 2f);
            TextRenderer.DrawText(g, text, font, new Point(x, y), colour, TextFormatFlags.NoPadding);
        }

        // Large LED centred on a point, label underneath.
        private static void DrawLed(Graphics g, Point centre, int d, Color core, string label)
        {
            Rectangle led = new Rectangle(centre.X - d / 2, centre.Y - d / 2, d, d);
            Color dark = Color.FromArgb(core.R / 2, core.G / 2, core.B / 2);
            using (LinearGradientBrush fill = new LinearGradientBrush(led, ControlPaint.Light(core), dark, 60f))
                g.FillEllipse(fill, led);
            g.DrawEllipse(LedRimPen, led);
            // Small highlight so it reads as a lamp.
            int h = Math.Max(3, d / 4);
            g.FillEllipse(ShineBrush, led.Left + d / 4, led.Top + d / 6, h, h);
            Size size = TextRenderer.MeasureText(label, LedFont);
            TextRenderer.DrawText(g, label, LedFont, new Point(centre.X - size.Width / 2, led.Bottom + 2),
                TextColour, TextFormatFlags.NoPadding);
        }

        private static Color MeterColour(double value)
        {
            if (value < 0.33) return Color.FromArgb(220, 60, 50);
            if (value < 0.66) return Color.FromArgb(235, 180, 40);
            return Color.FromArgb(60, 200, 90);
        }
    }
}

