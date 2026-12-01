using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenTuner.Linux.Core;

namespace OpenTuner.Linux.UI
{
    /// <summary>
    /// TS Info tab: measured transport stream bitrate (total and without null
    /// packets) over the last two minutes, plus the stream details.
    /// </summary>
    public sealed class TsInfoView : Control
    {
        private double[] _total = new double[0], _useful = new double[0];
        private double _kbps, _usefulKbps, _nullPct = double.NaN;
        private ReceiverStatus _st = new ReceiverStatus();
        private static readonly Color TotalColour = Color.FromRgb(28, 139, 253);
        private static readonly Color UsefulColour = Color.FromRgb(60, 200, 90);

        public TsInfoView() { ClipToBounds = true; }

        public void UpdateStats(TsStats s)
        {
            _total = s.History();
            _useful = s.UsefulHistory();
            _kbps = s.Kbps; _usefulKbps = s.UsefulKbps; _nullPct = s.NullPercent;
            InvalidateVisual();
        }

        public void UpdateStatus(ReceiverStatus st) { _st = st; InvalidateVisual(); }

        private static FormattedText T(string s, double size, bool semi, Color c) { return LTheme.T(s, size, semi, c); }
        private static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(); }

        public override void Render(DrawingContext g)
        {
            g.FillRectangle(LTheme.B(Color.FromRgb(10, 23, 38)), new Rect(Bounds.Size));
            string[,] rows =
            {
                { "TS bitrate", _kbps > 0 ? _kbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—" },
                { "Without nulls", _kbps > 0 ? _usefulKbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—" },
                { "Null packets", double.IsNaN(_nullPct) ? "—" : _nullPct.ToString("0", CultureInfo.InvariantCulture) + " %" },
                { "Service", Or(_st.Service) },
                { "Provider", Or(_st.Provider) },
                { "Video / audio", Or(_st.VideoType) + " / " + Or(_st.AudioType) },
                { "TS to", string.IsNullOrEmpty(_st.TsAddress) ? "—" : _st.TsAddress + ":" + _st.TsPort }
            };
            int count = rows.GetLength(0);

            // Wide (1 or 2 receivers): details left, graph right.
            // Narrow (4 receivers, ~330 px column): details on top, graph underneath.
            bool stacked = Bounds.Width < 560;
            double fs = stacked ? 10.5 : Math.Max(8.5, Math.Min(11.5, (Bounds.Height - 10) / 7 / 1.45));
            double lineH = T("Ag", fs, false, LTheme.Muted).Height + 1;
            double labelW = T("Video / audio", fs, false, LTheme.Muted).Width + 10;
            double textW = stacked ? Bounds.Width - 16 : Math.Min(labelW + 170, Bounds.Width * 0.45);
            // Narrow: a 2 x 2 grid of two-line cells above the graph, as the Windows 4-receiver layout.
            double textH = stacked ? Math.Min(4 * lineH + 4, Math.Max(0, Bounds.Height - 6)) : Bounds.Height;
            double keyH = T("Ag", 9.5, true, LTheme.Muted).Height + 4;

            Rect graph;
            if (stacked)
            {
                double top = 6 + textH + 6;
                double h = Bounds.Height - top - keyH - 4;
                graph = h >= 40 ? new Rect(8, top, Math.Max(40, Bounds.Width - 16), h) : default(Rect);
            }
            else graph = new Rect(textW + 16, 8, Math.Max(40, Bounds.Width - textW - 26), Math.Max(30, Bounds.Height - 8 - keyH - 4));

            // ---- details (clipped to their own area so nothing runs under the graph)
            double y = 6;
            if (stacked)
            {
                string kbps = _kbps > 0 ? _kbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—";
                string useful = _kbps > 0 ? _usefulKbps.ToString("0", CultureInfo.InvariantCulture) + " kb/s" : "—";
                string nulls = double.IsNaN(_nullPct) ? "—" : _nullPct.ToString("0", CultureInfo.InvariantCulture) + " %";
                string tsTo = string.IsNullOrEmpty(_st.TsAddress) ? "—" : _st.TsAddress + ":" + _st.TsPort;
                string[,] cells =
                {
                    { "TS", kbps, "Null", nulls },
                    { "No nulls", useful, "TS to", tsTo },
                    { "Video", Or(_st.VideoType), "Service", Or(_st.Service) },
                    { "Audio", Or(_st.AudioType), "Provider", Or(_st.Provider) }
                };
                double cellW = (Bounds.Width - 16) / 2;
                double cellLabel = T("Provider", fs, false, LTheme.Muted).Width + 6;
                for (int c = 0; c < 4; c++)
                {
                    double cx = 8 + (c % 2) * cellW, cy = 6 + (c / 2) * (2 * lineH + 2);
                    using (g.PushClip(new Rect(cx, cy, cellW - 6, 2 * lineH)))
                    {
                        for (int line = 0; line < 2; line++)
                        {
                            g.DrawText(T(cells[c, line * 2], fs, false, LTheme.Muted), new Point(cx, cy + line * lineH));
                            g.DrawText(T(cells[c, line * 2 + 1], fs, true, LTheme.Text), new Point(cx + cellLabel, cy + line * lineH));
                        }
                    }
                }
            }
            else using (g.PushClip(new Rect(0, 0, 8 + textW, 6 + textH)))
            {
                for (int i = 0; i < count; i++)
                {
                    if (y + lineH > 6 + textH + 1) break;
                    g.DrawText(T(rows[i, 0], fs, false, LTheme.Muted), new Point(8, y));
                    g.DrawText(T(rows[i, 1], fs, true, LTheme.Text), new Point(8 + labelW, y));
                    y += lineH;
                }
            }
            if (graph.Width <= 0 || graph.Height <= 0) return;

            // ---- graph
            g.FillRectangle(LTheme.B(Color.FromRgb(7, 19, 31)), graph);
            g.DrawRectangle(new Pen(LTheme.B(Color.FromRgb(40, 70, 95)), 1), graph);
            double max = 100;
            foreach (double v in _total) max = Math.Max(max, v);
            max = Math.Ceiling(max * 1.15 / 100) * 100;
            var grid = new Pen(new SolidColorBrush(Color.FromArgb(50, 142, 165, 190)), 1, DashStyle.Dot);
            for (int i = 1; i < 4; i++)
            {
                double gy = graph.Bottom - graph.Height * i / 4;
                g.DrawLine(grid, new Point(graph.Left, gy), new Point(graph.Right, gy));
                var l = T((max * i / 4).ToString("0", CultureInfo.InvariantCulture), 9, false, LTheme.Muted);
                if (graph.Height >= 60 || i == 2) g.DrawText(l, new Point(graph.Left + 3, gy - l.Height));
            }
            Line(g, graph, _total, max, TotalColour);
            Line(g, graph, _useful, max, UsefulColour);

            // ---- key under the graph: drop "last 2 minutes" if it would collide
            var key1 = T("■ TS kb/s", 9.5, true, TotalColour);
            var key2 = T("■ without nulls", 9.5, true, UsefulColour);
            var span = T("last 2 min", 9.5, false, LTheme.Muted);
            double ky = graph.Bottom + 3;
            using (g.PushClip(new Rect(0, ky, Bounds.Width, keyH)))
            {
                g.DrawText(key1, new Point(graph.Left, ky));
                double x2 = graph.Left + key1.Width + 10;
                g.DrawText(key2, new Point(x2, ky));
                if (x2 + key2.Width + 12 + span.Width <= graph.Right)
                    g.DrawText(span, new Point(graph.Right - span.Width, ky));
            }
        }

        private static void Line(DrawingContext g, Rect r, double[] data, double max, Color c)
        {
            if (data.Length < 2) return;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                int n = TsStats.HistorySeconds;
                int offset = n - data.Length;
                for (int i = 0; i < data.Length; i++)
                {
                    double x = r.Left + (offset + i) / (double)(n - 1) * r.Width;
                    double y = r.Bottom - Math.Min(1, data[i] / max) * r.Height;
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false); else ctx.LineTo(new Point(x, y));
                }
                ctx.EndFigure(false);
            }
            g.DrawGeometry(null, new Pen(new SolidColorBrush(c), 1.6), geo);
        }
    }
}
