using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Serilog;

namespace opentuner.Utilities
{
    public class VolumeInfoContainer : PictureBox
    {
        private int _last_volume = 0;
        private Timer _timer;

        public VolumeInfoContainer()
        {
            BackColor = Color.Black;
            Dock = DockStyle.Right;
            Width = 28;
            Visible = false;

            _timer = new Timer();
            _timer.Tick += _timer_Tick;
            _timer.Interval = 1500;
        }

        private void _timer_Tick(object sender, EventArgs e)
        {
            _timer.Stop();
            Visible = false;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Do not call base.OnPaintBackground(pevent) to prevent clearing the background
        }

        public void UpdateVolume(int volume)
        {
            _last_volume = volume;
            Invalidate();

            Visible = true;
            _timer.Stop();
            _timer.Start();
        }

        // Theme colours (as the receiver cards): lit segments green, the rest dim.
        private static readonly Color Panel = Color.FromArgb(7, 17, 29);
        private static readonly Color Edge = Color.FromArgb(37, 67, 94);
        private static readonly Color Lit = Color.FromArgb(40, 222, 126);
        private static readonly Color Unlit = Color.FromArgb(22, 52, 40);
        private static readonly SolidBrush PanelBrush = new SolidBrush(Panel), LitBrush = new SolidBrush(Lit), UnlitBrush = new SolidBrush(Unlit);
        private static readonly Pen EdgePen = new Pen(Edge);
        private static readonly Font LabelFont = new Font("Segoe UI", 7f);

        protected override void OnPaint(PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            g.FillRectangle(PanelBrush, 0, 0, Width, Height);
            g.DrawRectangle(EdgePen, 0, 0, Width - 1, Height - 1);

            // The level (0-100 %) on top, then the segments over the full height below it.
            string text = Math.Max(0, Math.Min(100, _last_volume)).ToString();
            SizeF ts = g.MeasureString(text, LabelFont);
            g.DrawString(text, LabelFont, LitBrush, (Width - ts.Width) / 2f, 2);

            int top = (int)ts.Height + 4, bottom = Height - 4, x = 4, w = Width - 8;
            int span = bottom - top;
            if (span < 10 || w < 2) return;
            int pitch = Math.Max(4, (int)Math.Round(5 * DeviceDpi / 96.0));   // segment + gap
            int count = Math.Max(5, span / pitch);
            float step = span / (float)count;
            int lit = (int)Math.Round(count * Math.Max(0, Math.Min(100, _last_volume)) / 100.0);
            for (int i = 0; i < count; i++)
            {
                float y = bottom - (i + 1) * step;
                float h = Math.Max(1f, step - Math.Max(1f, step * 0.3f));
                g.FillRectangle(i < lit ? LitBrush : UnlitBrush, x, y + (step - h), w, h);
            }
        }
    }


}
