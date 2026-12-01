using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

namespace opentuner
{
    /// <summary>
    /// Rounded, softer controls as in the Linux version: flat buttons (top bar,
    /// TUNE, receiver header buttons, themed selectors) and the FREQ / LO entry
    /// fields are drawn with slightly rounded corners and a subtle border.
    /// Selector buttons ("value  ▼") get a chevron on the right instead.
    /// Applies to controls present at start and any added later.
    /// </summary>
    internal static class ModernRoundedStyle
    {
        private const int Radius = 6;
        private static readonly Color FieldBorder = Color.FromArgb(46, 78, 108);
        private static readonly Color FieldFocus = Color.FromArgb(72, 150, 230);
        private static readonly Color ButtonBorder = Color.FromArgb(46, 78, 108);
        private static readonly HashSet<Control> styled = new HashSet<Control>();
        private static readonly Dictionary<Button, PaintEventHandler> contentPainters = new Dictionary<Button, PaintEventHandler>();
        private static readonly HashSet<string> TabTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Current", "TS Info", "Tuner Data", "Signal" };
        private static bool attached;

        public static void Attach(Form form)
        {
            if (attached || form == null) return;
            attached = true;
            form.Shown += delegate { Walk(form); };
            Hook(form);
        }

        /// <summary>For a button that draws its own content (e.g. DONATE): drawn after the rounded background.</summary>
        public static void SetContentPainter(Button b, PaintEventHandler painter)
        {
            contentPainters[b] = painter;
            b.Invalidate();
        }

        private static void Hook(Control parent)
        {
            parent.ControlAdded += (s, e) =>
            {
                try { Walk(e.Control); Hook(e.Control); } catch { }
            };
            foreach (Control c in parent.Controls) Hook(c);
        }

        private static void Walk(Control c)
        {
            if (c == null || c.IsDisposed) return;
            Style(c);
            foreach (Control child in c.Controls) Walk(child);
        }

        private static void Style(Control c)
        {
            if (styled.Contains(c)) return;

            Button b = c as Button;
            if (b != null && b.FlatStyle == FlatStyle.Flat && b.Image == null && b.BackgroundImage == null &&
                !TabTexts.Contains((b.Text ?? "").Trim()))
            {
                styled.Add(b);
                RoundButton(b);
                return;
            }

            Panel p = c as Panel;
            if (p != null && p.Name != null &&
                (p.Name.StartsWith("ModernFrequencyBorder", StringComparison.Ordinal) ||
                 p.Name.StartsWith("ModernLoBorder", StringComparison.Ordinal)))
            {
                styled.Add(p);
                RoundField(p);
            }
        }

        // ------------------------------------------------------------ fields

        private static void RoundField(Panel border)
        {
            border.BackColor = Color.Transparent;
            SetDoubleBuffered(border);
            border.Paint += (s, e) =>
            {
                TextBox t = FirstTextBox(border);
                Color fill = t != null ? t.BackColor : Color.FromArgb(18, 38, 60);
                bool focus = t != null && t.Focused;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, border.Width - 1, border.Height - 1);
                using (GraphicsPath path = RoundRect(r, Radius))
                using (SolidBrush brush = new SolidBrush(fill))
                using (Pen pen = new Pen(focus ? FieldFocus : FieldBorder))
                {
                    e.Graphics.FillPath(brush, path);
                    e.Graphics.DrawPath(pen, path);
                }
            };
            TextBox tb = FirstTextBox(border);
            if (tb != null)
            {
                tb.Enter += delegate { border.Invalidate(); };
                tb.Leave += delegate { border.Invalidate(); };
            }
            border.Invalidate();
        }

        private static TextBox FirstTextBox(Control c)
        {
            foreach (Control child in c.Controls)
                if (child is TextBox) return (TextBox)child;
            return null;
        }

        // ------------------------------------------------------------ buttons

        private static void RoundButton(Button b)
        {
            bool hover = false, down = false;
            b.MouseEnter += delegate { hover = true; b.Invalidate(); };
            b.MouseLeave += delegate { hover = false; down = false; b.Invalidate(); };
            b.MouseDown += delegate { down = true; b.Invalidate(); };
            b.MouseUp += delegate { down = false; b.Invalidate(); };
            b.EnabledChanged += delegate { b.Invalidate(); };
            b.TextChanged += delegate { b.Invalidate(); };
            b.BackColorChanged += delegate { b.Invalidate(); };
            SetDoubleBuffered(b);

            PaintEventHandler painter = (s, e) => PaintButton(b, e, hover, down);
            InsertFirstPaintHandler(b, painter);
            b.Invalidate();
        }

        private static void PaintButton(Button b, PaintEventArgs e, bool hover, bool down)
        {
            Graphics g = e.Graphics;
            g.Clear(SolidParentColour(b));
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill = b.BackColor;
            if (fill.A == 0) fill = SolidParentColour(b);
            if (b.Enabled && down && !b.FlatAppearance.MouseDownBackColor.IsEmpty) fill = b.FlatAppearance.MouseDownBackColor;
            else if (b.Enabled && down) fill = Blend(fill, Color.Black, 0.12f);
            else if (b.Enabled && hover && !b.FlatAppearance.MouseOverBackColor.IsEmpty) fill = b.FlatAppearance.MouseOverBackColor;
            else if (b.Enabled && hover) fill = Blend(fill, Color.White, 0.08f);

            Color border = b.FlatAppearance.BorderSize > 0 && !b.FlatAppearance.BorderColor.IsEmpty
                ? b.FlatAppearance.BorderColor : fill;
            // The old light-blue frame looked harsh; soften the default dark one.
            if (border.ToArgb() == Color.FromArgb(37, 67, 94).ToArgb()) border = ButtonBorder;

            Rectangle r = new Rectangle(0, 0, b.Width - 1, b.Height - 1);
            using (GraphicsPath path = RoundRect(r, Radius))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            string text = b.Text ?? "";
            bool selector = text.EndsWith("▼", StringComparison.Ordinal);
            if (selector) text = text.Substring(0, text.Length - 1).TrimEnd();
            Color fore = b.Enabled ? b.ForeColor : Blend(b.ForeColor, fill, 0.55f);

            Rectangle content = new Rectangle(b.Padding.Left + 2, 0,
                b.Width - b.Padding.Horizontal - 4 - (selector ? 16 : 0), b.Height);
            if (text.Length > 0)
            {
                TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | Align(b.TextAlign, selector);
                TextRenderer.DrawText(g, text, b.Font, content, fore, flags);
            }
            if (selector)
            {
                // Chevron, as the Linux / Fluent drop-downs.
                int cx = b.Width - b.Padding.Right - 11, cy = b.Height / 2;
                using (Pen p = new Pen(Blend(fore, fill, 0.2f), 1.6f))
                {
                    p.StartCap = p.EndCap = LineCap.Round;
                    g.DrawLines(p, new[] { new PointF(cx - 4.5f, cy - 2), new PointF(cx, cy + 2.5f), new PointF(cx + 4.5f, cy - 2) });
                }
            }

            PaintEventHandler extra;
            if (contentPainters.TryGetValue(b, out extra)) extra(b, e);
        }

        private static TextFormatFlags Align(ContentAlignment a, bool selector)
        {
            TextFormatFlags f = TextFormatFlags.VerticalCenter;
            switch (a)
            {
                case ContentAlignment.TopLeft: case ContentAlignment.MiddleLeft: case ContentAlignment.BottomLeft:
                    return f | TextFormatFlags.Left;
                case ContentAlignment.TopRight: case ContentAlignment.MiddleRight: case ContentAlignment.BottomRight:
                    return f | TextFormatFlags.Right;
                default:
                    return f | (selector ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
            }
        }

        // ------------------------------------------------------------ helpers

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            GraphicsPath path = new GraphicsPath();
            if (d <= 1) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color SolidParentColour(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
                if (p.BackColor.A == 255) return p.BackColor;
            return Color.FromArgb(11, 24, 40);
        }

        private static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(255,
                (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        private static void SetDoubleBuffered(Control c)
        {
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(c, true, null);
            }
            catch { }
        }

        /// <summary>
        /// Our painter must run before any Paint handler already on the button
        /// (e.g. the full-screen icon), so it doesn't paint over them.
        /// </summary>
        private static void InsertFirstPaintHandler(Control c, PaintEventHandler painter)
        {
            try
            {
                FieldInfo keyField = typeof(Control).GetField("EventPaint", BindingFlags.Static | BindingFlags.NonPublic);
                PropertyInfo eventsProp = typeof(Component).GetProperty("Events", BindingFlags.Instance | BindingFlags.NonPublic);
                object key = keyField?.GetValue(null);
                EventHandlerList events = eventsProp?.GetValue(c, null) as EventHandlerList;
                if (key != null && events != null)
                {
                    Delegate existing = events[key];
                    if (existing != null) events.RemoveHandler(key, existing);
                    events.AddHandler(key, painter);
                    if (existing != null) events.AddHandler(key, existing);
                    return;
                }
            }
            catch { }
            c.Paint += painter;
        }
    }
}
