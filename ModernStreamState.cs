using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using opentuner.MediaSources;

namespace opentuner
{
    /// <summary>
    /// The stream's state in the top right of each video (after DH1RK's OpenReceiver): "OK" in green while the
    /// TS comes in clean, "TS err n" in amber for 10 s after new TS errors (the count since tuning); nothing
    /// without a lock. With 8 tiles it shows at a glance which receivers are clean.
    /// </summary>
    internal static class ModernStreamState
    {
        private static readonly Label[] labels = new Label[GlobalDefines.MaxReceivers];
        private static readonly long[] lastErrors = new long[GlobalDefines.MaxReceivers];
        private static readonly DateTime[] errorsAt = new DateTime[GlobalDefines.MaxReceivers];
        private static readonly Color Ok = Color.FromArgb(40, 222, 126), Warn = Color.FromArgb(255, 184, 0);
        private static readonly Font LabelFont = new Font("Segoe UI Semibold", 8.5f);
        private static ToolTip tips;

        /// <summary>From the form's receiver data (UI thread).</summary>
        public static void Update(ModernConceptForm form, int tuner, OTSourceData data)
        {
            if (form == null || form.IsDisposed || tuner < 0 || tuner >= labels.Length || data == null) return;
            Panel[] hosts = form.VideoHosts;
            if (hosts == null || tuner >= hosts.Length || hosts[tuner] == null || hosts[tuner].IsDisposed) return;
            Panel host = hosts[tuner];
            Label label = labels[tuner];
            if (label == null || label.IsDisposed)
            {
                label = labels[tuner] = new Label
                {
                    Name = "ModernStreamState" + tuner,
                    AutoSize = true,
                    BackColor = Color.FromArgb(10, 16, 24),
                    Font = LabelFont,
                    Padding = new Padding(4, 1, 4, 1),
                    Visible = false
                };
                host.Resize += delegate { Place(label); };
            }
            // Tiles (5-8 receivers): on the header's data line, under the full screen button;
            // otherwise in the top right of the video.
            // In the receiver's header, never on the picture: tiles at the end of the data line
            // (under the full screen button), otherwise at the right end of the header.
            Panel head = HeaderOf(form, tuner);
            bool tile = head != null && head.Height == ModernReceiverBottomLayoutPass.TileHeaderHeight;
            Control target = head ?? (Control)host;
            if (label.Parent != target)
            {
                target.Controls.Add(label);
                if (head != null && hooked[tuner] != head) { hooked[tuner] = head; head.Resize += delegate { Place(label); }; }
            }
            label.Tag = head == null ? (object)null : tile;
            Color back = head != null ? Color.Transparent : Color.FromArgb(10, 16, 24);
            if (label.BackColor != back) label.BackColor = back;

            // An SDR receiver on a PC that drops samples: say so (locked or not), it is why it fails.
            bool sdrSlow = data.stream_stats == null && MediaSources.WinterHill.WinterHillSource.SdrTooSlow &&
                           MediaSources.WinterHill.WinterHillSource.IsSdrReceiver(tuner);
            bool show = (data.demod_locked || sdrSlow) && data.stream_stats == null;   // receivers only, not stream windows
            if (!show)
            {
                if (label.Visible) label.Visible = false;
                lastErrors[tuner] = TsErrorMonitor.Errors(tuner);
                return;
            }
            long errors = TsErrorMonitor.Errors(tuner);
            if (errors < lastErrors[tuner]) lastErrors[tuner] = errors;            // counter reset (retuned)
            if (errors > lastErrors[tuner]) { errorsAt[tuner] = DateTime.UtcNow; lastErrors[tuner] = errors; }
            bool recent = errorsAt[tuner] != DateTime.MinValue && (DateTime.UtcNow - errorsAt[tuner]).TotalSeconds < 10;
            string text = sdrSlow ? "SDR: PC TOO SLOW" : recent ? "TS err " + errors.ToString(CultureInfo.InvariantCulture) : "OK";
            Color colour = sdrSlow || recent ? Warn : Ok;
            if (tips == null) tips = new ToolTip();
            string tip = sdrSlow ? "The SDR is losing samples: this PC is not keeping up. Try fewer SDR receivers (Settings)." : null;
            if (!string.Equals(tips.GetToolTip(label), tip ?? "")) tips.SetToolTip(label, tip);
            if (label.Text != text) label.Text = text;
            if (label.ForeColor != colour) label.ForeColor = colour;
            if (!label.Visible) label.Visible = true;
            Place(label);
            label.BringToFront();
        }

        private static readonly Panel[] hooked = new Panel[GlobalDefines.MaxReceivers];

        /// <summary>The receiver's header while it is a tile (two lines, 56 px), else null.</summary>
        /// <summary>The receiver's header (the panel with its RX title), or null.</summary>
        private static Panel HeaderOf(ModernConceptForm form, int tuner)
        {
            Control[] found = form.Controls.Find("ModernReceiverHeaderTitle" + tuner, true);
            Panel header = found.Length > 0 ? found[0].Parent as Panel : null;
            return header != null && header.Visible ? header : null;
        }

        private static void Place(Label label)
        {
            Control parent = label.Parent;
            if (parent == null || parent.IsDisposed || label.IsDisposed) return;
            bool inHeader = label.Tag is bool;
            bool tile = inHeader && (bool)label.Tag;
            var p = tile
                ? new Point(Math.Max(0, parent.ClientSize.Width - label.Width - 3), ModernReceiverBottomLayoutPass.TileLine + Math.Max(0, (parent.ClientSize.Height - ModernReceiverBottomLayoutPass.TileLine - label.Height) / 2))
                : inHeader
                    ? new Point(Math.Max(0, parent.ClientSize.Width - label.Width - 4), Math.Max(0, (parent.ClientSize.Height - label.Height) / 2))
                    : new Point(Math.Max(0, parent.ClientSize.Width - label.Width - 6), 6);
            if (label.Location != p) label.Location = p;
        }
    }
}
