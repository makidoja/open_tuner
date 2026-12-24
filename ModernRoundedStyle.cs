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
            { "Current", "TS Info", "Tuner Data", "Signal", "PIDs" };
        private static readonly HashSet<Form> attachedForms = new HashSet<Form>();
        private static readonly Dictionary<TextBoxBase, int> roundedBoxes = new Dictionary<TextBoxBase, int>();
        private static readonly HashSet<Control> framedParents = new HashSet<Control>();

        /// <summary>Main window: styled once it is shown.</summary>
        public static void Attach(Form form)
        {
            if (form == null) return;
            form.Shown += delegate { AttachForm(form); };
        }

        /// <summary>
        /// Any window (called for every open form by ModernWindowTheme): dialogs
        /// (Source / Media settings, BATC Chat …) get rounded buttons, text boxes and,
        /// for pick-from-list combos, the same rounded selector as the main window.
        /// </summary>
        public static void AttachForm(Form form)
        {
            if (form == null || form.IsDisposed || attachedForms.Contains(form)) return;
            attachedForms.Add(form);
            form.Disposed += delegate { attachedForms.Remove(form); };
            try
            {
                bool dialog = !(form is ModernConceptForm);
                if (dialog) ModernSelectorFixPass.StyleDialogListSelectors(form);
                Walk(form);
                Hook(form);
                if (dialog) HookTabs(form);
                // Styled as it is about to show (no white flash): buttons its own Shown code makes
                // flat afterwards (BATC Chat's top bar) were missed and stayed square. Look again once shown.
                if (dialog)
                    form.Shown += delegate
                    {
                        try { Walk(form); } catch { }
                        try { form.BeginInvoke((MethodInvoker)delegate { try { if (!form.IsDisposed) Walk(form); } catch { } }); } catch { }
                    };
            }
            catch { }
        }

        private static void HookTabs(Control c)
        {
            TabControl tabs = c as TabControl;
            if (tabs != null)
                tabs.SelectedIndexChanged += delegate
                {
                    // Combos on a tab that was hidden were skipped; style them when shown.
                    try { ModernSelectorFixPass.StyleDialogListSelectors(tabs.SelectedTab); Walk(tabs.SelectedTab); } catch { }
                };
            foreach (Control child in c.Controls) HookTabs(child);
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

            Label lockLabel = c as Label;
            if (lockLabel != null && lockLabel.Name != null && lockLabel.Name.StartsWith("ModernReceiverLock", StringComparison.Ordinal))
            {
                styled.Add(lockLabel);
                RoundLockLabel(lockLabel);
                return;
            }

            Panel framePanel = c as Panel;
            if (framePanel != null && framePanel.Name != null &&
                (framePanel.Name.StartsWith("ModernTunerControlBox", StringComparison.Ordinal) ||
                 framePanel.Name.StartsWith("ModernReceiverInfoTabs", StringComparison.Ordinal)))
            {
                styled.Add(framePanel);
                RoundPanel(framePanel);
                return;
            }

            Panel p = c as Panel;
            if (p != null && p.Name != null &&
                (p.Name.StartsWith("ModernFrequencyBorder", StringComparison.Ordinal) ||
                 p.Name.StartsWith("ModernLoBorder", StringComparison.Ordinal) ||
                 p.Name == "ModernChatMessageFrame" || p.Name == "ModernChatField"))
            {
                styled.Add(p);
                RoundField(p);
                return;
            }

            // TextBox and MaskedTextBox (IP address fields); not RichTextBox.
            TextBoxBase t = c as TextBoxBase;
            if (t != null && !(t is RichTextBox) && !t.Multiline && t.BorderStyle == BorderStyle.FixedSingle &&
                t.Parent != null && !InsideRoundedField(t))
            {
                styled.Add(t);
                RoundTextBox(t);
            }
        }

        private static bool InsideRoundedField(Control c)
        {
            for (Control p = c.Parent; p != null; p = p.Parent)
                if (p is Panel && styled.Contains(p)) return true;
            return false;
        }

        // ------------------------------------------------------------ plain text boxes

        /// <summary>
        /// A bordered TextBox becomes borderless, inset a little, and its parent draws
        /// the rounded field around it (the TextBox window itself can't be rounded).
        /// </summary>
        private static void RoundTextBox(TextBoxBase t)
        {
            int oldHeight = t.Height;
            Rectangle old = t.Bounds;
            t.BorderStyle = BorderStyle.None;
            int dy = Math.Max(3, (oldHeight - t.Height) / 2);
            if (t.Dock == DockStyle.None)
            {
                t.Bounds = new Rectangle(old.Left + 5, old.Top + (oldHeight - t.Height) / 2,
                    Math.Max(10, old.Width - 10), t.Height);
            }
            roundedBoxes[t] = dy;

            Control parent = t.Parent;
            EventHandler redraw = delegate { if (t.Parent != null) t.Parent.Invalidate(); };
            t.LocationChanged += redraw; t.SizeChanged += redraw; t.VisibleChanged += redraw;
            t.Enter += redraw; t.Leave += redraw; t.EnabledChanged += redraw;
            t.ParentChanged += delegate { FrameParent(t.Parent); };
            t.Disposed += delegate { roundedBoxes.Remove(t); };
            FrameParent(parent);
            parent.Invalidate();
        }

        private static void FrameParent(Control parent)
        {
            if (parent == null || framedParents.Contains(parent)) return;
            framedParents.Add(parent);
            parent.Disposed += delegate { framedParents.Remove(parent); };
            parent.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Control c in parent.Controls)
                {
                    TextBoxBase t = c as TextBoxBase;
                    int dy;
                    if (t == null || !t.Visible || !roundedBoxes.TryGetValue(t, out dy)) continue;
                    Rectangle r = new Rectangle(t.Left - 5, t.Top - dy, t.Width + 9, t.Height + dy * 2 - 1);
                    using (GraphicsPath path = RoundRect(r, Radius))
                    using (SolidBrush brush = new SolidBrush(t.BackColor))
                    using (Pen pen = new Pen(t.Focused ? FieldFocus : FieldBorder))
                    {
                        e.Graphics.FillPath(brush, path);
                        e.Graphics.DrawPath(pen, path);
                    }
                }
            };
        }

        // ------------------------------------------------------------ pills

        /// <summary>
        /// Rounded filled shape with centred text, for controls that paint themselves
        /// (CONNECT, the lock badge, the SPECTRUM toggle).
        /// </summary>
        public static void PaintPill(Graphics g, Control c, Color fill, Color border, string text, Color fore, Font font)
        {
            g.Clear(SolidParentColour(c));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, c.Width - 1, c.Height - 1);
            using (GraphicsPath path = RoundRect(r, Radius))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            if (!string.IsNullOrEmpty(text))
                TextRenderer.DrawText(g, text, font, new Rectangle(0, 0, c.Width, c.Height), fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private static void RoundLockLabel(Label l)
        {
            SetDoubleBuffered(l);
            l.Paint += (s, e) => PaintPill(e.Graphics, l, l.BackColor, Blend(l.BackColor, Color.White, 0.10f),
                l.Text, l.ForeColor, l.Font);
            l.BackColorChanged += delegate { l.Invalidate(); };
            l.Invalidate();
        }

        // ------------------------------------------------------------ panels

        private static readonly HashSet<Panel> roundedPanels = new HashSet<Panel>();
        private static readonly Color PanelBorder = Color.FromArgb(37, 67, 94);

        /// <summary>
        /// The tabs panel and the tune box: the panel is clipped to a rounded shape
        /// (so its children are too) and its parent draws the rounded frame just
        /// outside it, where no child can paint over it.
        /// </summary>
        private static void RoundPanel(Panel p)
        {
            roundedPanels.Add(p);
            p.BorderStyle = BorderStyle.None;
            Action clip = delegate
            {
                if (p.Width < 4 || p.Height < 4) return;
                using (GraphicsPath path = RoundRect(new Rectangle(0, 0, p.Width, p.Height), Radius))
                {
                    Region old = p.Region;
                    p.Region = new Region(path);
                    if (old != null) old.Dispose();
                }
                if (p.Parent != null) p.Parent.Invalidate(Rectangle.Inflate(p.Bounds, 3, 3));
            };
            p.SizeChanged += delegate { clip(); };
            p.LocationChanged += delegate { if (p.Parent != null) p.Parent.Invalidate(); };
            p.VisibleChanged += delegate { if (p.Parent != null) p.Parent.Invalidate(); };
            p.ParentChanged += delegate { FramePanelsIn(p.Parent); clip(); };
            p.Disposed += delegate { roundedPanels.Remove(p); };
            FramePanelsIn(p.Parent);
            clip();
        }

        private static readonly HashSet<Control> panelFrameParents = new HashSet<Control>();

        private static void FramePanelsIn(Control parent)
        {
            if (parent == null || panelFrameParents.Contains(parent)) return;
            panelFrameParents.Add(parent);
            parent.Disposed += delegate { panelFrameParents.Remove(parent); };
            parent.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Control c in parent.Controls)
                {
                    Panel p = c as Panel;
                    if (p == null || !p.Visible || !roundedPanels.Contains(p)) continue;
                    Rectangle r = new Rectangle(p.Left - 1, p.Top - 1, p.Width + 1, p.Height + 1);
                    using (GraphicsPath path = RoundRect(r, Radius + 1))
                    using (Pen pen = new Pen(PanelBorder))
                        e.Graphics.DrawPath(pen, path);
                }
            };
            parent.Invalidate();
        }

        // ------------------------------------------------------------ fields

        private static void RoundField(Panel border)
        {
            border.BackColor = Color.Transparent;
            SetDoubleBuffered(border);
            border.Paint += (s, e) =>
            {
                TextBox t = FindTextBox(border);
                Control first = border.Controls.Count > 0 ? border.Controls[0] : null;
                Color fill = first != null ? first.BackColor : Color.FromArgb(18, 38, 60);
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
            TextBox tb = FindTextBox(border);
            if (tb != null)
            {
                tb.Enter += delegate { border.Invalidate(); };
                tb.Leave += delegate { border.Invalidate(); };
            }
            foreach (Control child in border.Controls)
                child.BackColorChanged += delegate { border.Invalidate(); };
            border.Invalidate();
        }

        private static TextBox FindTextBox(Control c)
        {
            foreach (Control child in c.Controls)
            {
                if (child is TextBox) return (TextBox)child;
                TextBox inner = FindTextBox(child);
                if (inner != null) return inner;
            }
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
            if (text.StartsWith("●", StringComparison.Ordinal) || text.StartsWith("•", StringComparison.Ordinal))
            {
                // "● RECORD": a bigger red dot, centred with the text (the glyph sat low and small).
                string rest = text.Substring(1).TrimStart();
                Size ts = TextRenderer.MeasureText(g, rest, b.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                int dot = Math.Max(8, b.Font.Height / 2 + 1), gap = 5;
                int x = (b.Width - (dot + gap + ts.Width)) / 2;
                float cy = b.Height / 2f;
                // A button tagged with a colour (the chat's "● A" report buttons) uses it for the dot
                // and the letter, as the receiver headers; otherwise the RECORD red.
                Color dotColour = b.Tag is Color ? (Color)b.Tag : Color.FromArgb(235, 64, 64);
                Color textColour = b.Tag is Color ? (b.Enabled ? (Color)b.Tag : Blend((Color)b.Tag, fill, 0.55f)) : fore;
                using (SolidBrush red = new SolidBrush(b.Enabled ? dotColour : Blend(dotColour, fill, 0.55f)))
                    g.FillEllipse(red, x, cy - dot / 2f, dot, dot);
                TextRenderer.DrawText(g, rest, b.Font, new Rectangle(x + dot + gap, 0, ts.Width + 4, b.Height), textColour,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                text = "";
            }
            if (text.Length > 0)
            {
                // "&Save": the & marks the keyboard shortcut, it is not shown.
                TextFormatFlags flags = TextFormatFlags.SingleLine |
                    (b.UseMnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix) |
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
