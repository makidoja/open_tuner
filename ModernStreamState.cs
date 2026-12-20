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
                host.Resize += delegate { Place(host, label); };
            }
            if (label.Parent != host) { host.Controls.Add(label); }

            bool show = data.demod_locked && data.stream_stats == null;   // receivers only, not stream windows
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
            string text = recent ? "TS err " + errors.ToString(CultureInfo.InvariantCulture) : "OK";
            Color colour = recent ? Warn : Ok;
            if (label.Text != text) label.Text = text;
            if (label.ForeColor != colour) label.ForeColor = colour;
            if (!label.Visible) label.Visible = true;
            Place(host, label);
            label.BringToFront();
        }

        private static void Place(Panel host, Label label)
        {
            if (host.IsDisposed || label.IsDisposed) return;
            var p = new Point(Math.Max(0, host.ClientSize.Width - label.Width - 6), 6);
            if (label.Location != p) label.Location = p;
        }
    }
}
