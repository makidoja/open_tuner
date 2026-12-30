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
        private readonly signal.Sig?[] tuned = new signal.Sig?[GlobalDefines.MaxReceivers];
        private readonly double[] lockedFrequencyMHz = new double[GlobalDefines.MaxReceivers];
        private readonly string[] lockedServiceName = new string[GlobalDefines.MaxReceivers];

        /// <summary>A station's callsign stays on its signal after the receiver moves on (clicking
        /// another signal), until that signal has gone for a while.</summary>
        private sealed class Heard { public double FreqMHz; public float SrMs; public string Name; public DateTime SeenUtc; }
        private readonly List<Heard> heard = new List<Heard>();
        private const double HeardKeepS = 20;   // gone this long: the signal has stopped

        private static bool SameSignal(double aMHz, float aSr, double bMHz, float bSr)
        {
            return Math.Abs(aMHz - bMHz) <= Math.Max(0.05, Math.Max(aSr, bSr) / 2.0);
        }

        /// <summary>The callsign kept for a signal on screen now (and keep it while it is there).</summary>
        private string HeardName(signal.Sig sig, DateTime now)
        {
            Heard best = null;
            foreach (var h in heard)
                if (SameSignal(h.FreqMHz, h.SrMs, sig.frequency, sig.sr) && (best == null || Math.Abs(h.FreqMHz - sig.frequency) < Math.Abs(best.FreqMHz - sig.frequency))) best = h;
            if (best == null) return "";
            best.SeenUtc = now;
            best.FreqMHz = sig.frequency;
            return best.Name;
        }
        private readonly DateTime[] lockedAtUtc = new DateTime[GlobalDefines.MaxReceivers];
        private bool connected;
        private int receiverCount = 2;
        private DateTime lastFrame = DateTime.MinValue;
        private readonly Timer watchdog;

        // QO-100: the BATC spectrum, 10490.5-10499.5 MHz. SDR: where sdrwh's radio is tuned.
        private double StartMHz = 10490.5;
        private double SpanMHz = 9.0;
        private const double QoStartMHz = 10490.5, QoSpanMHz = 9.0;

        private volatile bool sdrMode;
        // Every SDR's spectrum port stays open (SDR 1 base + 50, SDR 2-4 base + 100 x n + 50) and only the
        // chosen one is drawn: switching SDRs never closes a port an SDR is sending to.
        private readonly Dictionary<int, System.Net.Sockets.UdpClient> sdrUdps = new Dictionary<int, System.Net.Sockets.UdpClient>();
        private volatile int sdrPort;
        private volatile bool sdrFirstFrameLogged;

        public bool SdrMode { get { return sdrMode; } }

        // SDR: frames averaged over about a second (steady trace and stations), and the display range
        // (noise near the bottom, the strongest station near the top), which moves slowly.
        private readonly SdrSpectrum sdrProcessor = new SdrSpectrum();
        private readonly object sdrLock = new object();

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
                    if (!sdrMode)
                        try { fftSocket.stop(); fftSocket.start(); } catch { }
                    Invalidate();
                }
            };
            watchdog.Start();
        }

        private void OnFft(ushort[] data)
        {
            if (sdrMode || data == null || data.Length < 8) return;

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

        // SDR: frames from sdrwh on 127.0.0.1, base port + 50 ("SDRS", centre and span MHz, levels).
        public void SetSdrSource(bool on, int port) { SetSdrSource(on, port, new[] { port }); }

        /// <summary>QO-100 or an SDR: draw the SDR on <paramref name="port"/>, listening on all <paramref name="ports"/>.</summary>
        public void SetSdrSource(bool on, int port, int[] ports)
        {
            sdrMode = on;
            sdrPort = port;
            sdrFirstFrameLogged = false;
            lock (sync)
            {
                fft = null;
                signals = new List<signal.Sig>();
                for (int i = 0; i < tuned.Length; i++) tuned[i] = null;
                connected = false;
                lastFrame = DateTime.MinValue;
                StartMHz = QoStartMHz; SpanMHz = QoSpanMHz;
            }
            lock (sdrLock) sdrProcessor.Reset();
            if (on)
            {
                try { fftSocket.stop(); } catch { }
                lock (sdrUdps)
                {
                    foreach (int old in new List<int>(sdrUdps.Keys))
                        if (Array.IndexOf(ports, old) < 0) { try { sdrUdps[old].Close(); } catch { } sdrUdps.Remove(old); }
                    foreach (int p in ports)
                    {
                        if (sdrUdps.ContainsKey(p)) continue;
                        try
                        {
                            var u = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, p));
                            sdrUdps[p] = u;
                            int listenPort = p;
                            new System.Threading.Thread(delegate () { SdrListen(u, listenPort); }) { IsBackground = true, Name = "SDR spectrum " + p }.Start();
                            Log.Information("SDR spectrum: listening on 127.0.0.1:{Port}", p);
                        }
                        catch (Exception ex) { Log.Warning(ex, "SDR spectrum: cannot listen on {Port}", p); }
                    }
                }
                Log.Information("SDR spectrum: showing 127.0.0.1:{Port}", port);
            }
            else
            {
                StopSdrListener();
                try { fftSocket.start(); } catch { }
            }
            SafeInvalidate();
        }

        private void StopSdrListener()
        {
            lock (sdrUdps)
            {
                foreach (var u in sdrUdps.Values) { try { u.Close(); } catch { } }
                sdrUdps.Clear();
            }
        }

        private void SdrListen(System.Net.Sockets.UdpClient u, int port)
        {
            System.Net.IPEndPoint from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            while (true)
            {
                byte[] p;
                try { p = u.Receive(ref from); }
                catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionReset) { continue; }
                catch { return; }   // closed
                if (port != sdrPort) continue;          // another SDR's: not the one shown
                if (!sdrFirstFrameLogged && sdrMode) { sdrFirstFrameLogged = true; Log.Information("SDR spectrum: frames arriving on {Port}", port); }
                if (!sdrMode || p == null || p.Length < 22 || p[0] != 'S' || p[1] != 'D' || p[2] != 'R' || p[3] != 'S') continue;
                double centre = BitConverter.ToDouble(p, 4), span = BitConverter.ToDouble(p, 12);
                int n = BitConverter.ToUInt16(p, 20);
                if (n < 16 || p.Length < 22 + 2 * n || span <= 0 || span > 100) continue;
                ushort[] data = new ushort[n];
                Buffer.BlockCopy(p, 22, data, 0, 2 * n);
                double start = centre - span / 2;
                bool moved = Math.Abs(start - StartMHz) > 0.001 || Math.Abs(span - SpanMHz) > 0.001;
                ushort[] shown;
                List<signal.Sig> found;
                lock (sdrLock) sdrProcessor.Process(data, start, span, out shown, out found);
                lock (sync)
                {
                    if (moved)
                        for (int i = 0; i < tuned.Length; i++) tuned[i] = null;
                    StartMHz = start; SpanMHz = span;
                    fft = shown; signals = found;
                    lastFrame = DateTime.Now; connected = true;
                }
                SafeInvalidate();
            }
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
            g.DrawRectangle(BorderPen, plot);

            ushort[] localFft;
            List<signal.Sig> localSignals;
            lock (sync)
            {
                localFft = fft == null ? null : (ushort[])fft.Clone();
                localSignals = new List<signal.Sig>(signals);
            }

            if (!connected || localFft == null)
            {
                g.DrawString(sdrMode ? "SDR spectrum — waiting for the SDR (press CONNECT with the SDR receiver)…" :
                        "BATC wideband spectrum — connecting…", FontSemi9, MutedBrush, plot.Left + 10, plot.Top + 10);
                if (!sdrMode) DrawBandPlan(g, plot);
                DrawReceiverSplit(g, plot);
                DrawAxis(g, plot);
                return;
            }

            DrawGrid(g, plot);
            DrawSpectrum(g, plot, localFft);
            if (!sdrMode) DrawBandPlan(g, plot);
            DrawSignals(g, plot, localSignals);
            DrawReceiverSplit(g, plot);
            DrawTunedMarkers(g, plot);
            DrawAxis(g, plot);
        }

        // Made once, not on every repaint (fonts above all are costly to create; the spectrum repaints
        // several times a second).
        private static readonly Font FontSemi9 = new Font("Segoe UI Semibold", 9f);
        private static readonly Font FontSemi7 = new Font("Segoe UI Semibold", 7f);
        private static readonly Font FontSemi75 = new Font("Segoe UI Semibold", 7.5f);
        private static readonly Font FontAxis = new Font("Segoe UI", 7.5f);
        private static readonly Pen BorderPen = new Pen(Border);
        private static readonly Brush MutedBrush = new SolidBrush(Muted);
        private static readonly Brush TextBrush = new SolidBrush(Text);
        private static readonly Pen GridPen = new Pen(Color.FromArgb(55, 142, 165, 190)) { DashStyle = DashStyle.Dot };
        private static readonly Pen BandEdgePen = new Pen(Color.FromArgb(110, 142, 165, 190), 1f) { DashStyle = DashStyle.Dash };
        private static readonly Brush BandTextBrush = new SolidBrush(Color.FromArgb(235, 242, 247, 252));
        private static readonly Pen SplitPen = new Pen(Color.FromArgb(150, 190, 205, 220), 1f) { DashStyle = DashStyle.Dash };
        private static readonly Brush SplitBrush = new SolidBrush(Color.FromArgb(215, 220, 230, 240));
        private static readonly Pen TraceEdgePen = new Pen(Accent2, 1.4f);
        private static readonly Brush BlockBrush = new SolidBrush(Color.FromArgb(35, Accent2));
        private static readonly Pen BlockPen = new Pen(Color.FromArgb(135, Accent2));

        private void DrawGrid(Graphics g, Rectangle plot)
        {
            Pen p = GridPen;
            {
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
            receiverCount = Math.Max(1, Math.Min(GlobalDefines.MaxReceivers, count));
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
            Pen edge = BandEdgePen;
            Font f = FontSemi7;
            Brush text = BandTextBrush;
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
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

        private float MhzToX(Rectangle plot, double mhz)
        {
            return plot.Left + (float)((mhz - StartMHz) / SpanMHz * plot.Width);
        }

        private void DrawReceiverSplit(Graphics g, Rectangle plot)
        {
            Pen p = SplitPen;
            Font f = FontSemi75;
            Brush b = SplitBrush;
            {
                for (int rx = 0; rx < receiverCount; rx++)
                {
                    float laneTop = plot.Top + (plot.Height * rx / (float)receiverCount);
                    if (rx > 0)
                        g.DrawLine(p, plot.Left, laneTop, plot.Right, laneTop);
                    g.DrawString("RX " + (char)('A' + rx), f, b, plot.Left + 5,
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

            g.DrawLines(TraceEdgePen, points.Skip(1).Take(points.Length - 2).ToArray());
        }

        // Show callsign and BATC beacon-relative power density (dBb) above
        // the trace, with frequency and SR in the lower blue area. This is
        // not receiver MER or an absolute dBm measurement.
        private void DrawSignals(Graphics g, Rectangle plot, List<signal.Sig> localSignals)
        {
            DateTime now = DateTime.UtcNow;
            lock (sync) heard.RemoveAll(h => (now - h.SeenUtc).TotalSeconds > HeardKeepS);
            Font labelFont = FontSemi75;
            Brush labelBrush = TextBrush;
            Brush blockBrush = BlockBrush;
            Pen blockPen = BlockPen;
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
                    if (station.Length == 0) lock (sync) station = HeardName(sig, now);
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
                    string name = (serviceName ?? "").Trim();
                    if (name.Length > 0)
                    {
                        heard.RemoveAll(h => SameSignal(h.FreqMHz, h.SrMs, frequencyMHz, symbolRateMs));
                        heard.Add(new Heard { FreqMHz = frequencyMHz, SrMs = symbolRateMs, Name = name, SeenUtc = DateTime.UtcNow });
                    }
                }
            }
            SafeInvalidate();
        }

        private void DrawTunedMarkers(Graphics g, Rectangle plot)
        {
            Color[] colours = ModernLastHeard.RxColours;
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
                Font f = FontSemi75;
                using (Pen p = new Pen(colour, 2f))
                using (Brush b = new SolidBrush(colour))
                {
                    g.DrawLine(p, x, top, x, bottom);
                    g.DrawLine(p, x - 4, top + 3, x, top);
                    g.DrawLine(p, x + 4, top + 3, x, top);
                    string label = "RX " + (char)('A' + rx);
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
            Font f = FontAxis;
            Brush b = MutedBrush;
            {
                double start = StartMHz, span = SpanMHz;
                double step = span > 6 ? 1.0 : span > 3 ? 0.5 : span > 1.2 ? 0.25 : 0.1;
                string format = step >= 1 ? "0.0" : step >= 0.25 ? "0.00" : "0.0";
                for (double mhz = Math.Ceiling(start / step - 1e-9) * step; mhz <= start + span + 1e-9; mhz += step)
                {
                    string text = mhz.ToString(format);
                    SizeF s = g.MeasureString(text, f);
                    float x = plot.Left + (float)((mhz - start) / span * plot.Width) - s.Width / 2f;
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
            StopSdrListener();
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
