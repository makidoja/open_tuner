using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Serilog;

namespace opentuner
{
    internal sealed class ModernBatcSpectrumControl : Control
    {
        public delegate void SignalSelected(int receiver, uint frequencyKHz, uint symbolRateKs);
        public event SignalSelected OnSignalSelected;

        private readonly object sync = new object();
        private readonly object signalLock = new object();
        private readonly socket fftSocket;
        private readonly signal detector;
        private ushort[] fft;
        private List<signal.Sig> signals = new List<signal.Sig>();
        private readonly signal.Sig?[] tuned = new signal.Sig?[4];
        private readonly double[] lockedFrequencyMHz = new double[4];
        private readonly string[] lockedServiceName = new string[4];
        private readonly DateTime[] lockedAtUtc = new DateTime[4];
        private bool connected;
        private int receiverCount = 2;
        private DateTime lastFrame = DateTime.MinValue;
        private readonly Timer watchdog;

        private const double StartMHz = 10490.5;
        private const double SpanMHz = 9.0;

        private static readonly Color Surface = Color.FromArgb(13, 28, 45);
        private static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        private static readonly Color Border = Color.FromArgb(37, 67, 94);
        private static readonly Color Accent = Color.FromArgb(28, 139, 253);
        private static readonly Color Accent2 = Color.FromArgb(84, 163, 255);
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private static readonly Color Muted = Color.FromArgb(142, 165, 190);
        private static readonly Color Green = Color.FromArgb(40, 222, 126);

        public ModernBatcSpectrumControl()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Surface;
            ForeColor = Text;
            Cursor = Cursors.Hand;
            TabStop = false;

            detector = new signal(signalLock);
            detector.set_num_rx(2);
            detector.set_num_rx_scan(2);
            detector.set_avoidbeacon(true);
            detector.debug += delegate(string s) { Log.Information(s); };

            fftSocket = new socket();
            fftSocket.callback += OnFft;
            fftSocket.ConnectionStatusChanged += delegate(object sender, bool state)
            {
                connected = state;
                SafeInvalidate();
            };
            fftSocket.start();

            watchdog = new Timer { Interval = 2000 };
            watchdog.Tick += delegate
            {
                if ((DateTime.Now - lastFrame).TotalSeconds > 4)
                {
                    connected = false;
                    try { fftSocket.stop(); fftSocket.start(); } catch { }
                    Invalidate();
                }
            };
            watchdog.Start();
        }

        private void OnFft(ushort[] data)
        {
            if (data == null || data.Length < 8) return;

            ushort[] copy = new ushort[data.Length];
            Array.Copy(data, copy, data.Length);
            List<signal.Sig> detected;
            try
            {
                lock (signalLock)
                {
                    detector.detect_signals(copy);
                    // detect_signals already reconciles its station list.
                    // Read that list so callsign and dBb are preserved.
                    detected = detector.signalsData.ToList();
                }
            }
            catch
            {
                detected = new List<signal.Sig>();
            }

            lock (sync)
            {
                fft = copy;
                signals = detected;
                lastFrame = DateTime.Now;
                connected = true;
            }
            SafeInvalidate();
        }

        private void SafeInvalidate()
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired) BeginInvoke((MethodInvoker)Invalidate);
                else Invalidate();
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Surface);

            Rectangle plot = new Rectangle(12, 8, Math.Max(20, Width - 24), Math.Max(30, Height - 34));
            using (Pen border = new Pen(Border))
                g.DrawRectangle(border, plot);

            ushort[] localFft;
            List<signal.Sig> localSignals;
            lock (sync)
            {
                localFft = fft == null ? null : (ushort[])fft.Clone();
                localSignals = new List<signal.Sig>(signals);
            }

            if (!connected || localFft == null)
            {
                using (Font f = new Font("Segoe UI Semibold", 9f))
                using (Brush b = new SolidBrush(Muted))
                    g.DrawString("BATC wideband spectrum — connecting…", f, b, plot.Left + 10, plot.Top + 10);
                DrawBandPlan(g, plot);
                DrawReceiverSplit(g, plot);
                DrawAxis(g, plot);
                return;
            }

            DrawGrid(g, plot);
            DrawSpectrum(g, plot, localFft);
            DrawBandPlan(g, plot);
            DrawSignals(g, plot, localSignals);
            DrawReceiverSplit(g, plot);
            DrawTunedMarkers(g, plot);
            DrawAxis(g, plot);
        }

        private void DrawGrid(Graphics g, Rectangle plot)
        {
            using (Pen p = new Pen(Color.FromArgb(55, 142, 165, 190)))
            {
                p.DashStyle = DashStyle.Dot;
                for (int i = 1; i < 4; i++)
                {
                    int y = plot.Top + (plot.Height * i / 4);
                    g.DrawLine(p, plot.Left, y, plot.Right, y);
                }
                for (int i = 1; i < 9; i++)
                {
                    int x = plot.Left + (plot.Width * i / 9);
                    g.DrawLine(p, x, plot.Top, x, plot.Bottom);
                }
            }
        }

        internal void SetReceiverCount(int count)
        {
            receiverCount = Math.Max(1, Math.Min(4, count));
            lock (signalLock)
            {
                detector.set_num_rx(receiverCount);
                detector.set_num_rx_scan(receiverCount);
            }
            Invalidate();
        }

        // QO-100 WB band plan V3 (BATC / AMSAT-DL, Feb 2021) sections, downlink MHz.
        private const int BandStripHeight = 13;
        private static readonly double[] BandEdges = { 10490.5, 10492.5, 10497.0, 10499.5 };
        private static readonly string[] BandNames = { "BEACON", "WIDE & NARROW DATV  (1 MS – 500 kS)", "NARROW DATV  (333 kS and below)" };
        private static readonly string[] BandShortNames = { "BCN", "WIDE & NARROW", "NARROW" };
        private static readonly Color[] BandColours = { Color.FromArgb(150, 150, 160), Color.FromArgb(28, 139, 253), Color.FromArgb(40, 222, 126) };

        // Section edges through the plot and a labelled strip along its bottom.
        private void DrawBandPlan(Graphics g, Rectangle plot)
        {
            int top = plot.Bottom - BandStripHeight;
            using (Pen edge = new Pen(Color.FromArgb(110, 142, 165, 190), 1f) { DashStyle = DashStyle.Dash })
            using (Font f = new Font("Segoe UI Semibold", 7f))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (Brush text = new SolidBrush(Color.FromArgb(235, 242, 247, 252)))
            {
                for (int i = 0; i < BandNames.Length; i++)
                {
                    float x0 = Math.Max(plot.Left, MhzToX(plot, BandEdges[i]));
                    float x1 = Math.Min(plot.Right, MhzToX(plot, BandEdges[i + 1]));
                    if (x1 - x0 < 4) continue;
                    Color c = BandColours[i];
                    using (Brush fill = new SolidBrush(Color.FromArgb(55, c)))
                        g.FillRectangle(fill, x0 + 1, top, x1 - x0 - 2, BandStripHeight);
                    using (Pen line = new Pen(Color.FromArgb(200, c), 2f))
                        g.DrawLine(line, x0 + 1, top, x1 - 1, top);
                    if (i > 0)
                        g.DrawLine(edge, x0, plot.Top, x0, plot.Bottom);
                    string name = g.MeasureString(BandNames[i], f).Width <= x1 - x0 - 4 ? BandNames[i] : BandShortNames[i];
                    g.DrawString(name, f, text, new RectangleF(x0 + 2, top, x1 - x0 - 4, BandStripHeight), sf);
                }
            }
        }

        private static float MhzToX(Rectangle plot, double mhz)
        {
            return plot.Left + (float)((mhz - StartMHz) / SpanMHz * plot.Width);
        }

        private void DrawReceiverSplit(Graphics g, Rectangle plot)
        {
            using (Pen p = new Pen(Color.FromArgb(150, 190, 205, 220), 1f))
            using (Font f = new Font("Segoe UI Semibold", 7.5f))
            using (Brush b = new SolidBrush(Color.FromArgb(215, 220, 230, 240)))
            {
                p.DashStyle = DashStyle.Dash;
                for (int rx = 0; rx < receiverCount; rx++)
                {
                    float laneTop = plot.Top + (plot.Height * rx / (float)receiverCount);
                    if (rx > 0)
                        g.DrawLine(p, plot.Left, laneTop, plot.Right, laneTop);
                    g.DrawString("RX" + (rx + 1), f, b, plot.Left + 5,
                        laneTop + 2);
                }
            }
        }

        private void DrawSpectrum(Graphics g, Rectangle plot, ushort[] data)
        {
            PointF[] points = new PointF[data.Length + 2];
            points[0] = new PointF(plot.Left, plot.Bottom);
            float max = 65535f;
            for (int i = 0; i < data.Length; i++)
            {
                float x = plot.Left + (i / (float)Math.Max(1, data.Length - 1)) * plot.Width;
                float n = Math.Max(0f, Math.Min(1f, data[i] / max));
                float y = plot.Bottom - (n * plot.Height * 1.55f);
                y = Math.Max(plot.Top, Math.Min(plot.Bottom, y));
                points[i + 1] = new PointF(x, y);
            }
            points[points.Length - 1] = new PointF(plot.Right, plot.Bottom);

            using (LinearGradientBrush fill = new LinearGradientBrush(
                new Point(plot.Left, plot.Top), new Point(plot.Left, plot.Bottom),
                Color.FromArgb(185, Accent2), Color.FromArgb(55, Accent)))
                g.FillPolygon(fill, points);

            using (Pen edge = new Pen(Accent2, 1.4f))
                g.DrawLines(edge, points.Skip(1).Take(points.Length - 2).ToArray());
        }

        // Show callsign and BATC beacon-relative power density (dBb) above
        // the trace, with frequency and SR in the lower blue area. This is
        // not receiver MER or an absolute dBm measurement.
        private void DrawSignals(Graphics g, Rectangle plot, List<signal.Sig> localSignals)
        {
            using (Font labelFont = new Font("Segoe UI Semibold", 7.5f))
            using (Brush labelBrush = new SolidBrush(Text))
            using (Brush blockBrush = new SolidBrush(Color.FromArgb(35, Accent2)))
            using (Pen blockPen = new Pen(Color.FromArgb(135, Accent2)))
            {
                // Two label rows at the top and two at the bottom: a label that would
                // overlap its neighbour drops to the second row instead of vanishing.
                float[] topRight = { plot.Left, plot.Left };
                float[] bottomRight = { plot.Left, plot.Left };
                foreach (signal.Sig sig in localSignals.OrderBy(item => item.frequency))
                {
                    double rel = (sig.frequency - StartMHz) / SpanMHz;
                    if (rel < 0 || rel > 1) continue;
                    float x = plot.Left + (float)(rel * plot.Width);
                    float width = Math.Max(5f, (sig.sr / (float)SpanMHz) * plot.Width);
                    RectangleF block = new RectangleF(x - width / 2f, plot.Top + 2, width, plot.Height - 4);
                    g.FillRectangle(blockBrush, block);
                    g.DrawRectangle(blockPen, block.X, block.Y, block.Width, block.Height);

                    string station = string.IsNullOrWhiteSpace(sig.callsign) ? "" : sig.callsign.Trim();
                    string power = float.IsNaN(sig.dbb) || float.IsInfinity(sig.dbb)
                        ? "" : sig.dbb.ToString("+0.0;-0.0;0.0") + " dBb";
                    lock (sync)
                    {
                        for (int rx = 0; rx < receiverCount; rx++)
                        {
                            if (lockedAtUtc[rx] == DateTime.MinValue ||
                                (DateTime.UtcNow - lockedAtUtc[rx]).TotalSeconds > 8 ||
                                Math.Abs(lockedFrequencyMHz[rx] - sig.frequency) >
                                    Math.Max(0.10, sig.sr / 2.0 + 0.05))
                                continue;
                            if (string.IsNullOrEmpty(station))
                                station = lockedServiceName[rx] ?? "";
                            break;
                        }
                    }

                    string top = string.IsNullOrEmpty(station) ? power :
                        string.IsNullOrEmpty(power) ? station : station + "  " + power;
                    string bottom = sig.frequency.ToString("0.000") + "  " +
                        Math.Round(sig.sr * 1000) + "kS";

                    if (!string.IsNullOrWhiteSpace(top))
                    {
                        SizeF size = g.MeasureString(top, labelFont);
                        float left = Math.Max(plot.Left + 3, Math.Min(plot.Right - size.Width - 3,
                            x - size.Width / 2f));
                        for (int row = 0; row < 2; row++)
                        {
                            if (left < topRight[row] + 3 || left + size.Width > plot.Right) continue;
                            g.DrawString(top, labelFont, labelBrush, left, plot.Top + 3 + row * (size.Height - 1));
                            topRight[row] = left + size.Width;
                            break;
                        }
                    }

                    SizeF bottomSize = g.MeasureString(bottom, labelFont);
                    float bottomLeft = Math.Max(plot.Left + 3, Math.Min(plot.Right - bottomSize.Width - 3,
                        x - bottomSize.Width / 2f));
                    for (int row = 0; row < 2; row++)
                    {
                        if (bottomLeft < bottomRight[row] + 3 || bottomLeft + bottomSize.Width > plot.Right) continue;
                        g.DrawString(bottom, labelFont, labelBrush, bottomLeft,
                            plot.Bottom - BandStripHeight - 3 - (row + 1) * bottomSize.Height + row);
                        bottomRight[row] = bottomLeft + bottomSize.Width;
                        break;
                    }
                }
            }
        }

        internal void UpdateReceiverSignalInfo(int receiver, double frequencyMHz,
            float symbolRateMs, string serviceName, bool locked)
        {
            if (receiver < 0 || receiver >= lockedAtUtc.Length) return;
            lock (sync)
            {
                if (!locked || frequencyMHz < StartMHz || frequencyMHz > StartMHz + SpanMHz)
                {
                    lockedAtUtc[receiver] = DateTime.MinValue;
                    lockedServiceName[receiver] = null;
                }
                else
                {
                    lockedFrequencyMHz[receiver] = frequencyMHz;
                    lockedServiceName[receiver] = serviceName;
                    lockedAtUtc[receiver] = DateTime.UtcNow;
                }
            }
            SafeInvalidate();
        }

        private void DrawTunedMarkers(Graphics g, Rectangle plot)
        {
            Color[] colours = { Green, Color.Gold, Color.FromArgb(255, 142, 72),
                Color.FromArgb(194, 128, 255) };
            for (int rx = 0; rx < receiverCount; rx++)
            {
                signal.Sig? item = tuned[rx];
                if (!item.HasValue) continue;
                signal.Sig sig = item.Value;
                float x = plot.Left + (float)(((sig.frequency - StartMHz) / SpanMHz) * plot.Width);
                if (x < plot.Left || x > plot.Right) continue;
                float top = plot.Top + (plot.Height * rx / (float)receiverCount);
                float bottom = plot.Top + (plot.Height * (rx + 1) / (float)receiverCount);
                Color colour = colours[rx];
                using (Pen p = new Pen(colour, 2f))
                using (Brush b = new SolidBrush(colour))
                using (Font f = new Font("Segoe UI Semibold", 7.5f))
                {
                    g.DrawLine(p, x, top, x, bottom);
                    g.DrawLine(p, x - 4, top + 3, x, top);
                    g.DrawLine(p, x + 4, top + 3, x, top);
                    string label = "RX" + (rx + 1);
                    float labelX = Math.Max(plot.Left + 2,
                        Math.Min(plot.Right - g.MeasureString(label, f).Width - 2, x + 5));
                    // Tag sits just under the arrow head, clear of the frequency labels
                    // drawn along the bottom of the spectrum. RX1's arrow head is at the
                    // top edge, where callsign/dBb labels are drawn, so it goes one line lower.
                    float labelY = rx == 0 ? top + 4 + f.Height : top + 4;
                    g.DrawString(label, f, b, labelX, labelY);
                }
            }
        }

        private void DrawAxis(Graphics g, Rectangle plot)
        {
            using (Font f = new Font("Segoe UI", 7.5f))
            using (Brush b = new SolidBrush(Muted))
            {
                for (int i = 0; i <= 9; i++)
                {
                    double mhz = StartMHz + i;
                    string text = mhz.ToString("0.0");
                    SizeF s = g.MeasureString(text, f);
                    float x = plot.Left + (plot.Width * i / 9f) - s.Width / 2f;
                    x = Math.Max(0, Math.Min(Width - s.Width, x));
                    g.DrawString(text, f, b, x, plot.Bottom + 4);
                }
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            Rectangle plot = new Rectangle(12, 8, Math.Max(20, Width - 24), Math.Max(30, Height - 34));
            if (!plot.Contains(e.Location)) return;

            List<signal.Sig> local;
            lock (sync) local = new List<signal.Sig>(signals);
            if (local.Count == 0) return;

            double clickedMHz = StartMHz + ((e.X - plot.Left) / (double)Math.Max(1, plot.Width)) * SpanMHz;
            signal.Sig? best = null;
            double bestDelta = double.MaxValue;
            foreach (signal.Sig s in local)
            {
                double half = Math.Max(0.035, s.sr / 2.0);
                double delta = Math.Abs(s.frequency - clickedMHz);
                if (delta <= half && delta < bestDelta)
                {
                    best = s;
                    bestDelta = delta;
                }
            }
            if (!best.HasValue) return;

            int receiver = Math.Max(0, Math.Min(receiverCount - 1,
                (int)((e.Y - plot.Top) * receiverCount / (double)Math.Max(1, plot.Height))));
            signal.Sig selected = best.Value;
            tuned[receiver] = selected;
            detector.set_tuned(selected, receiver);
            Invalidate();

            uint freqKHz = Convert.ToUInt32(Math.Round(selected.frequency * 1000.0));
            uint srKs = Convert.ToUInt32(Math.Round(selected.sr * 1000.0));
            OnSignalSelected?.Invoke(receiver, freqKHz, srKs);
        }

        // Keep RX pointers in sync with the actual demodulator lock, not
        // merely the last click or auto-scan tuning attempt.
        internal void UpdateLockedReceiverMarker(int receiver, double frequencyMHz, float symbolRateMs)
        {
            if (receiver < 0 || receiver >= tuned.Length ||
                frequencyMHz < StartMHz || frequencyMHz > StartMHz + SpanMHz)
                return;
            signal.Sig best = new signal.Sig(0, 0, 0, 0, frequencyMHz, symbolRateMs, false, 0);
            lock (sync)
            {
                foreach (signal.Sig candidate in signals)
                {
                    if (Math.Abs(candidate.frequency - frequencyMHz) <=
                        Math.Max(0.08, candidate.sr / 2.0))
                    {
                        best = candidate;
                        break;
                    }
                }
                tuned[receiver] = best;
            }
            Invalidate();
        }

        internal bool TryDetectedSignalsSnapshot(out List<signal.Sig> snapshot)
        {
            lock (sync)
            {
                snapshot = new List<signal.Sig>(signals);
                // Never retune from stale FFT data or an offline BATC feed.
                return connected && lastFrame != DateTime.MinValue &&
                    (DateTime.Now - lastFrame).TotalSeconds < 5;
            }
        }

        public void UpdateSignalCallsign(string callsign, double freqMHz, float srMs)
        {
            try { detector.updateCurrentSignal(callsign, freqMHz, srMs); } catch { }
        }

        public void Close()
        {
            try { watchdog.Stop(); watchdog.Dispose(); } catch { }
            try { fftSocket.stop(); } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Close();
            base.Dispose(disposing);
        }
    }
}
