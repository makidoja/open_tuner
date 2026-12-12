using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// TS Info tab, laid out as the Windows build: four two-line groups at
    /// the top (TS bitrate / nulls, where the TS goes, video, audio) and the
    /// TS bitrate over the last 120 s underneath. The groups sit in one row
    /// when there is room, and 2 x 2 in the narrow 4-receiver panels.
    /// </summary>
    public sealed class TsInfoView : Control
    {
        private double[] _total = new double[0];
        private double _kbps, _nullPct = double.NaN;
        private string _size = "", _audioRate = "";
        private ReceiverStatus _st = new ReceiverStatus();

        private static readonly Color Panel = Color.FromRgb(10, 23, 38);
        private static readonly Color GraphBack = Color.FromRgb(7, 19, 31);
        private static readonly Color GridLine = Color.FromArgb(150, 52, 170, 205);
        private static readonly Color Trace = Color.FromRgb(240, 205, 60);
        private static HashSet<string> _local;

        public TsInfoView() { ClipToBounds = true; }

        public void UpdateStats(TsStats s)
        {
            _total = s.History();
            _kbps = s.Kbps; _nullPct = s.NullPercent;
            InvalidateVisual();
        }

        public void UpdateStatus(ReceiverStatus st) { _st = st; InvalidateVisual(); }

        private OpenTuner.Linux.Player.StreamStats _stream;

        /// <summary>A URL stream (stream window): the player's figures, or null for a tuner.</summary>
        public void UpdateStream(OpenTuner.Linux.Player.StreamStats s) { _stream = s; InvalidateVisual(); }

        private string[][] StreamGroups()
        {
            var s = _stream;
            string F(double v, string fmt) { return v.ToString(fmt, CultureInfo.InvariantCulture); }
            string input = _kbps > 0 ? F(_kbps / 1000.0, "0.00") + " Mbps" : "—";
            string video = Or(s.VideoCodec).ToUpperInvariant() + (string.IsNullOrEmpty(_size) ? "" : "  " + _size);
            string vrate = (s.Fps > 0 ? F(s.Fps, "0.#") + " fps" : "— fps") + (s.VideoKbps > 0 ? ", " + F(s.VideoKbps / 1000.0, "0.00") + " Mbps" : "");
            string arate = (string.IsNullOrEmpty(_audioRate) ? "" : _audioRate) + (s.AudioKbps > 0 ? (string.IsNullOrEmpty(_audioRate) ? "" : ", ") + F(s.AudioKbps, "0") + " kbps" : "");
            return new[]
            {
                new[] { "Input: " + input, "Buffer: " + F(s.BufferSeconds, "0.0") + " s" },
                new[] { "Stream: " + Or(_st.StreamState) + (string.IsNullOrEmpty(s.Container) ? "" : " (" + s.Container + ")"),
                        "Dropped frames: " + s.DroppedFrames },
                new[] { "Video: " + video, "Rate: " + vrate },
                new[] { "Audio: " + Or(s.AudioCodec).ToUpperInvariant(), "Rate: " + Or(arate) }
            };
        }

        /// <summary>Picture size and audio format from the player.</summary>
        public void UpdateMedia(string size, string audioRate)
        {
            if (size == _size && audioRate == _audioRate) return;
            _size = size ?? ""; _audioRate = audioRate ?? "";
            InvalidateVisual();
        }

        private static FormattedText T(string s, double size, bool semi, Color c) { return LTheme.T(s, size, semi, c); }
        private static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(); }

        private static bool IsThisPc(string address)
        {
            if (_local == null)
            {
                _local = new HashSet<string> { "127.0.0.1" };
                try
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                        foreach (var a in ni.GetIPProperties().UnicastAddresses)
                            if (a.Address.AddressFamily == AddressFamily.InterNetwork) _local.Add(a.Address.ToString());
                }
                catch { }
            }
            return _local.Contains(address);
        }

        private string[][] Groups()
        {
            bool receiving = _kbps > 0;
            string mbps = receiving ? (_kbps / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Mbps" : "—";
            string nulls = double.IsNaN(_nullPct) ? "—" : _nullPct.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            string ts = !string.IsNullOrEmpty(_st.TsAddress) && !IsThisPc(_st.TsAddress)
                ? "TS → " + _st.TsAddress + " (not here)"
                : "TS: " + (receiving ? "Receiving" : "No stream");
            string service = Or(_st.Service) + (string.IsNullOrWhiteSpace(_st.Provider) ? "" : " (" + _st.Provider.Trim() + ")");
            return new[]
            {
                new[] { "TS bitrate: " + mbps, "Null: " + nulls },
                new[] { ts, "Service: " + service },
                new[] { "Video: " + Or(_st.VideoType), "Size: " + Or(_size) },
                new[] { "Audio: " + Or(_st.AudioType), "Rate: " + Or(_audioRate) }
            };
        }

        public override void Render(DrawingContext g)
        {
            g.FillRectangle(LTheme.B(Panel), new Rect(Bounds.Size));
            var groups = _stream != null ? StreamGroups() : Groups();
            bool oneRow = Bounds.Width >= 620;
            int columns = oneRow ? 4 : 2, rows = oneRow ? 1 : 2;
            double fs = oneRow ? 11.5 : 10.5;
            double lineH = T("Ag", fs, false, LTheme.Text).Height;
            double cellW = (Bounds.Width - 12) / columns;
            double cellH = 2 * lineH + (oneRow ? 4 : 8);

            for (int i = 0; i < 4; i++)
            {
                double x = 6 + (i % columns) * cellW, y = 4 + (i / columns) * cellH;
                using (g.PushClip(new Rect(x, y, cellW - 6, cellH)))
                {
                    g.DrawText(T(groups[i][0], fs, true, LTheme.Text), new Point(x, y));
                    g.DrawText(T(groups[i][1], fs, true, LTheme.Text), new Point(x, y + lineH));
                }
            }

            // ---- TS bitrate, last 120 s
            double top = 4 + rows * cellH + 4;
            var graph = new Rect(6, top, Math.Max(10, Bounds.Width - 12), Bounds.Height - top - 6);
            if (graph.Height < 36) return;
            g.FillRectangle(LTheme.B(GraphBack), graph);
            var title = T(_stream != null ? "STREAM INPUT · LAST 120 S" : "TS BITRATE · LAST 120 S", 9.5, true, LTheme.Text);
            double plotTop = graph.Top + title.Height + 4;
            var plot = new Rect(graph.Left + 8, plotTop, graph.Width - 16, graph.Bottom - plotTop - 6);
            if (plot.Height < 12) return;

            var grid = new Pen(new SolidColorBrush(GridLine), 1);
            for (int i = 0; i <= 3; i++)
            {
                double gy = plot.Top + plot.Height * i / 3;
                g.DrawLine(grid, new Point(plot.Left, gy), new Point(plot.Right, gy));
            }
            for (int i = 1; i < 8; i++)
            {
                double gx = plot.Left + plot.Width * i / 8;
                g.DrawLine(grid, new Point(gx, plot.Top), new Point(gx, plot.Bottom));
            }

            double max = 0.5;
            foreach (double v in _total) max = Math.Max(max, v / 1000.0);
            max *= 1.15;
            if (_total.Length >= 2)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    int n = TsStats.HistorySeconds;
                    int offset = n - _total.Length;
                    for (int i = 0; i < _total.Length; i++)
                    {
                        double x = plot.Left + (offset + i) / (double)(n - 1) * plot.Width;
                        double y = plot.Bottom - Math.Min(1, _total[i] / 1000.0 / max) * plot.Height;
                        if (i == 0) ctx.BeginFigure(new Point(x, y), false); else ctx.LineTo(new Point(x, y));
                    }
                    ctx.EndFigure(false);
                }
                g.DrawGeometry(null, new Pen(new SolidColorBrush(Trace), 1.6), geo);
            }
            g.DrawText(title, new Point(graph.Left + 8, graph.Top + 2));
            var scale = T(max.ToString("0.0", CultureInfo.InvariantCulture) + " Mbps", 9, false, LTheme.Muted);
            g.DrawText(scale, new Point(graph.Right - scale.Width - 8, graph.Top + 2));
        }
    }
}
