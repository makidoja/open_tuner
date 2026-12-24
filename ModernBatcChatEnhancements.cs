using System;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.Windows.Forms;
using opentuner.ExtraFeatures.BATCWebchat;

namespace opentuner
{
    internal static class ModernBatcChatEnhancements
    {
        private static readonly Color Cyan = Color.FromArgb(77, 208, 255);
        private static readonly Color Green = Color.FromArgb(40, 222, 126);
        private static readonly Color Surface = Color.FromArgb(13, 28, 45);
        private static readonly Color Surface2 = Color.FromArgb(18, 38, 60);
        private static readonly Color Text = Color.FromArgb(242, 247, 252);
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Attach(WebChatForm form, WebChatSettings settings)
        {
            if (form == null) return;

            form.Shown += delegate
            {
                try
                {
                    BuildTopBar(form, settings);
                }
                catch (Exception ex)
                {
                    // Chat must still remain usable if the enhancement cannot be attached.
                    Serilog.Log.Warning(ex, "[BATC-CHAT] Could not build the chat top bar");
                }
            };
        }

        private static ToolStripStatusLabel GetNickLabel(WebChatForm form)
        {
            FieldInfo nickField = typeof(WebChatForm).GetField("txtNick", InstanceFields);
            return nickField == null ? null : nickField.GetValue(form) as ToolStripStatusLabel;
        }

        private static TextBox GetMessageBox(WebChatForm form)
        {
            FieldInfo field = typeof(WebChatForm).GetField("txtMessage", InstanceFields);
            return field == null ? null : field.GetValue(form) as TextBox;
        }

        private static readonly Color Border = Color.FromArgb(40, 70, 100);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;

        /// <summary>A check box as a latching button: green (as CONNECTED) when on.</summary>
        private static void Latch(CheckBox box, int width)
        {
            box.Appearance = Appearance.Button;
            box.FlatStyle = FlatStyle.Flat;
            box.AutoSize = false;
            box.Size = new Size(width, RowHeight);
            box.TextAlign = ContentAlignment.MiddleCenter;
            box.Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);
            box.Cursor = Cursors.Hand;
            box.FlatAppearance.BorderSize = 1;
            box.FlatAppearance.CheckedBackColor = Color.FromArgb(17, 91, 59);
            box.FlatAppearance.MouseOverBackColor = Color.FromArgb(28, 52, 76);
            Action paint = delegate
            {
                box.BackColor = box.Checked ? Color.FromArgb(17, 91, 59) : Surface2;
                box.ForeColor = box.Checked ? Color.White : Text;
                box.FlatAppearance.BorderColor = box.Checked ? Color.FromArgb(38, 140, 86) : Border;
            };
            box.CheckedChanged += delegate { paint(); box.Invalidate(); };
            paint();
            // Rounded, like every other button (a latch is a tick box drawn as a button, which the
            // rounded style doesn't reach): drawn over the square one.
            bool hover = false;
            box.MouseEnter += delegate { hover = true; box.Invalidate(); };
            box.MouseLeave += delegate { hover = false; box.Invalidate(); };
            box.Paint += delegate(object sender, PaintEventArgs e)
            {
                Color fill = box.Checked ? Color.FromArgb(17, 91, 59) : Surface2;
                if (hover) fill = box.Checked ? Color.FromArgb(24, 110, 72) : Color.FromArgb(28, 52, 76);
                Color edge = box.Checked ? Color.FromArgb(38, 140, 86) : Border;
                ModernRoundedStyle.PaintPill(e.Graphics, box, fill, edge, box.Text, box.Checked ? Color.White : Text, box.Font);
            };
        }

        private static void StyleButton(Button button, Color foreground, Color border)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = border;
            button.FlatAppearance.BorderSize = 1;
            button.BackColor = Surface2;
            button.ForeColor = foreground;
            button.UseVisualStyleBackColor = false;
            button.Font = new Font("Segoe UI Semibold", 8.5f);
            button.AutoEllipsis = true;
        }

        private static T Field<T>(WebChatForm form, string name) where T : class
        {
            FieldInfo f = typeof(WebChatForm).GetField(name, InstanceFields);
            return f == null ? null : f.GetValue(form) as T;
        }

        // Every control in the top bar is RowHeight tall with no top margin, and text is
        // centred vertically in it, so captions, boxes, buttons and tick boxes line up.
        private const int RowHeight = 30;

        private static Label Caption(string text)
        {
            Label l = new Label
            {
                Text = text, ForeColor = Muted, BackColor = Surface,
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Margin = new Padding(0, 0, 4, 0)
            };
            FitToRow(l);
            return l;
        }

        /// <summary>Fixed row height, width from the text, text centred vertically.</summary>
        private static void FitToRow(Control c)
        {
            Size preferred = c.GetPreferredSize(Size.Empty);
            if (c is Label) { ((Label)c).AutoSize = false; ((Label)c).TextAlign = ContentAlignment.MiddleLeft; }
            if (c is CheckBox) { ((CheckBox)c).AutoSize = false; ((CheckBox)c).CheckAlign = ContentAlignment.MiddleLeft; ((CheckBox)c).TextAlign = ContentAlignment.MiddleLeft; }
            c.Size = new Size(preferred.Width + 2, RowHeight);
            c.Margin = new Padding(c.Margin.Left, 0, c.Margin.Right, 0);
        }

        /// <summary>A borderless TextBox in a rounded field (ModernRoundedStyle) of the row height.</summary>
        private static Panel RowField(TextBox box, int width)
        {
            Panel field = new Panel { Name = "ModernChatField", Size = new Size(width, RowHeight), BackColor = Surface2, Margin = Padding.Empty };
            box.BorderStyle = BorderStyle.None;
            box.BorderStyleChanged += delegate { if (box.BorderStyle != BorderStyle.None) box.BorderStyle = BorderStyle.None; };
            box.Margin = Padding.Empty;
            box.Width = width - 14;
            box.Location = new Point(7, Math.Max(2, (RowHeight - box.Height) / 2));
            box.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            field.Controls.Add(box);
            return field;
        }

        private static readonly Color Muted = Color.FromArgb(142, 165, 190);
        private static readonly Color Accent = Color.FromArgb(28, 139, 253);

        // The message box in its own row under the transcript, outlined, with a
        // SEND button on the right (as the Linux version).
        private static void BuildMessageRow(WebChatForm form, SplitContainer split)
        {
            TextBox message = GetMessageBox(form);
            if (message == null || split == null || form.Controls.Find("ModernChatSend", true).Length > 0) return;
            Panel panel2 = split.Panel2;

            Panel row = new Panel { Name = "ModernChatMessageRow", Dock = DockStyle.Bottom, Height = 44, BackColor = Surface, Padding = new Padding(0, 6, 0, 2) };
            Button send = new Button { Name = "ModernChatSend", Text = "SEND", Dock = DockStyle.Right, Width = 96, Enabled = false };
            StyleButton(send, Muted, Accent);
            send.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
            // A bordered box around the single-line TextBox gives a clear, taller input line.
            // Drawn rounded by ModernRoundedStyle (name "ModernChatMessageFrame").
            Panel frame = new Panel { Name = "ModernChatMessageFrame", Dock = DockStyle.Fill, BackColor = Border, Padding = new Padding(3), Margin = Padding.Empty };
            Panel inner = new Panel { Dock = DockStyle.Fill, BackColor = Surface2, Padding = new Padding(6, 5, 6, 0) };
            Panel gap = new Panel { Dock = DockStyle.Right, Width = 8, BackColor = Surface };

            message.Parent = null;
            message.Dock = DockStyle.Fill;
            message.BorderStyle = BorderStyle.None;
            // The chat form's own layout code sets a border again later; the rounded frame is the border.
            message.BorderStyleChanged += delegate { if (message.BorderStyle != BorderStyle.None) message.BorderStyle = BorderStyle.None; };
            message.BackColor = Surface2;
            message.ForeColor = Text;
            message.Font = new Font("Segoe UI", 11f);
            inner.Controls.Add(message);
            frame.Controls.Add(inner);
            row.Controls.Add(frame);
            row.Controls.Add(gap);
            row.Controls.Add(send);
            panel2.Controls.Add(row);
            // Dock order: the transcript (Fill) in front of the bottom row.
            RichTextBox richChat = Field<RichTextBox>(form, "richChat");
            if (richChat != null) richChat.BringToFront();
            inner.Click += delegate { message.Focus(); };
            frame.Click += delegate { message.Focus(); };

            MethodInfo sendMessage = typeof(WebChatForm).GetMethod("sendMessage", BindingFlags.Instance | BindingFlags.NonPublic);
            send.Click += delegate
            {
                try { if (sendMessage != null) sendMessage.Invoke(form, null); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[BATC-CHAT] Send failed"); }
                message.Focus();
            };
            message.EnabledChanged += delegate { inner.BackColor = message.Enabled ? Surface2 : Surface; };
            inner.BackColor = message.Enabled ? Surface2 : Surface;
            send.Enabled = message.Enabled;
            send.BackColor = send.Enabled ? Accent : Surface2;
            send.ForeColor = send.Enabled ? Color.White : Muted;
            SendMessage(message.Handle, EM_SETCUEBANNER, (IntPtr)1, message.Enabled ? "Message (Enter to send)" : "Set your nick to chat");
        }
        private static readonly Color Red = Color.FromArgb(235, 80, 70);

        // One line across the top, left to right, as the Linux version:
        // NICK [box] SET NICK, Auto log on, Stay on top, DISH (m) [box],
        // SIG REPORT RX A..D, connected indicator. It wraps only when the
        // window is too narrow. The old side panel and status bar go.
        /// <summary>Ask for a BATC stream name (as in batc.org.uk/live/&lt;name&gt;).</summary>
        private static string AskStreamName(Form owner)
        {
            using (var f = new Form
            {
                Text = "Chat channel", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(420, 130), Font = new Font("Segoe UI", 9.5f)
            })
            {
                var label = new Label { Text = "BATC stream name, as in batc.org.uk/live/<name> (e.g. gb3fv):", AutoSize = true, Location = new Point(14, 16) };
                var box = new TextBox { Location = new Point(14, 42), Width = 390 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(236, 84), Size = new Size(80, 30) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(324, 84), Size = new Size(80, 30) };
                f.Controls.AddRange(new Control[] { label, box, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(owner) != DialogResult.OK) return null;
                string name = box.Text.Trim();
                int slash = name.LastIndexOf('/');
                if (slash >= 0) name = name.Substring(slash + 1);      // a pasted batc.org.uk/live/... link
                return name;
            }
        }

        public const string DefaultSigReport = "SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}";

        /// <summary>
        /// BATC Chat SETTINGS: the signal report text (with its {placeholders}) and the chat's font size.
        /// Saved straight away to settings\qo100_webchat_settings.json.
        /// </summary>
        private static void ShowChatSettings(Form owner, WebChatSettings settings)
        {
            if (settings == null) return;
            Color back = Color.FromArgb(10, 23, 38);
            using (var f = new Form
            {
                Text = "BATC Chat - Settings", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(760, 430),
                Font = new Font("Segoe UI", 9.5f), BackColor = back, ForeColor = Text
            })
            {
                ModernBranding.UseAppIcon(f);
                var head = new Label { Text = "SIGNAL REPORT TEXT  (the RX A-H buttons)", AutoSize = true, Location = new Point(16, 14), ForeColor = Muted, Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
                var template = new TextBox
                {
                    Location = new Point(16, 38), Size = new Size(728, 52), Multiline = true, WordWrap = true,
                    Text = string.IsNullOrWhiteSpace(settings.sigreport_template) ? DefaultSigReport : settings.sigreport_template,
                    BackColor = Surface2, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10f)
                };
                template.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) e.SuppressKeyPress = true; };   // one line
                var help = new Label
                {
                    Location = new Point(16, 98), Size = new Size(728, 150), ForeColor = Text, Font = new Font("Consolas", 9.5f),
                    Text = "{SN}     service (callsign)          {SP}     provider\r\n" +
                           "{DBM}    D margin                     {MER}    MER (dB)\r\n" +
                           "{MODCOD} modulation / FEC             {SR}     symbol rate (kS)\r\n" +
                           "{FREQ}   frequency (MHz)              {TSERR}  TS errors since tuning\r\n" +
                           "{CODEC}  codecs short, e.g. H.265/AAC  {VCODEC} video codec   {ACODEC} audio codec\r\n\r\n" +
                           "Anything else is sent as typed. The dish size (DISH box) is added on the end as \"Dish: 1.2m\"."
                };
                var previewHead = new Label { Text = "EXAMPLE", AutoSize = true, Location = new Point(16, 254), ForeColor = Muted, Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
                var preview = new Label { Location = new Point(16, 276), Size = new Size(728, 40), ForeColor = Color.FromArgb(40, 222, 126), Font = new Font("Segoe UI", 9.5f) };
                Action showPreview = delegate
                {
                    preview.Text = (template.Text ?? "")
                        .Replace("{SN}", "M0CKE").Replace("{SP}", "QO-100").Replace("{DBM}", "D4.2").Replace("{MER}", "9.3 dB")
                        .Replace("{MODCOD}", "QPSK 2/3").Replace("{CODEC}", "H.265/AAC").Replace("{VCODEC}", "H.265").Replace("{ACODEC}", "AAC")
                        .Replace("{SR}", "333").Replace("{FREQ}", "10494.750").Replace("{TSERR}", "0")
                        + (string.IsNullOrWhiteSpace(settings.dish_size) ? "" : " - Dish: " + settings.dish_size.Trim() + "m");
                };
                template.TextChanged += delegate { showPreview(); };
                showPreview();
                var fontLabel = new Label { Text = "Chat text size (reopen the chat to apply):", AutoSize = true, Location = new Point(16, 334), ForeColor = Text };
                var font = new NumericUpDown
                {
                    Location = new Point(300, 331), Width = 60, Minimum = 8, Maximum = 24,
                    Value = Math.Max(8, Math.Min(24, settings.chat_font_size)), BackColor = Surface2, ForeColor = Text
                };
                var reset = new Button { Text = "DEFAULT TEXT", Location = new Point(16, 382), Size = new Size(120, 32) };
                var save = new Button { Text = "SAVE", DialogResult = DialogResult.OK, Location = new Point(560, 382), Size = new Size(88, 32) };
                var cancel = new Button { Text = "CANCEL", DialogResult = DialogResult.Cancel, Location = new Point(656, 382), Size = new Size(88, 32) };
                StyleButton(reset, Text, Border);
                StyleButton(save, Green, Green);
                StyleButton(cancel, Text, Border);
                reset.Click += delegate { template.Text = DefaultSigReport; };
                f.Controls.AddRange(new Control[] { head, template, help, previewHead, preview, fontLabel, font, reset, save, cancel });
                f.AcceptButton = save; f.CancelButton = cancel;
                if (f.ShowDialog(owner) != DialogResult.OK) return;
                string t = (template.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                settings.sigreport_template = t.Length == 0 ? DefaultSigReport : t;
                settings.chat_font_size = (int)font.Value;
                try { new opentuner.Utilities.SettingsManager<WebChatSettings>("qo100_webchat_settings").SaveSettings(settings); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[BATC-CHAT] Could not save the chat settings"); }
                Serilog.Log.Information("[BATC-CHAT] Signal report text: {Template}", settings.sigreport_template);
            }
        }

        private static void BuildTopBar(WebChatForm form, WebChatSettings settings)
        {
            if (form.Controls.Find("ModernChatTopBar", false).Length > 0) return;
            ToolStripStatusLabel nickLabel = GetNickLabel(form);
            GroupBox box = Field<GroupBox>(form, "groupBox1");
            StatusStrip status = Field<StatusStrip>(form, "statusStrip1");
            ToolStripStatusLabel connectedLabel = Field<ToolStripStatusLabel>(form, "lblConnected");
            CheckBox onTop = Field<CheckBox>(form, "checkStayOnTop");
            SplitContainer split = Field<SplitContainer>(form, "splitContainer1");
            RichTextBox richChat = Field<RichTextBox>(form, "richChat");
            MethodInfo setNick = typeof(WebChatForm).GetMethod("setNick", BindingFlags.Instance | BindingFlags.NonPublic);
            ToolTip tips = new ToolTip();

            // Left: nick and options. Right (from DISH on): dish, signal reports, connected.
            Panel bar = new Panel { Name = "ModernChatTopBar", Dock = DockStyle.Top, BackColor = Surface, Padding = new Padding(8, 6, 8, 6) };
            FlowLayoutPanel leftBar = new FlowLayoutPanel { Dock = DockStyle.None, WrapContents = true, BackColor = Surface, Margin = Padding.Empty };
            FlowLayoutPanel rightBar = new FlowLayoutPanel
            {
                Dock = DockStyle.None, WrapContents = false, AutoSize = false,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Surface, Margin = Padding.Empty
            };
            bar.Controls.Add(leftBar);
            bar.Controls.Add(rightBar);
            FlowLayoutPanel target = leftBar;

            Func<Control, int, Control> add = (c, gap) =>
            {
                Padding m = c.Margin;
                c.Margin = new Padding(m.Left, m.Top, gap, m.Bottom);
                target.Controls.Add(c);
                return c;
            };

            // ---- nick
            string current = nickLabel != null ? (nickLabel.Text ?? "").Trim() : "";
            if (current.Equals("NONICK", StringComparison.OrdinalIgnoreCase) || current.StartsWith("toolStrip", StringComparison.Ordinal)) current = "";
            TextBox nick = new TextBox
            {
                Name = "ModernChatNick", Text = current, Width = 120,
                BackColor = Surface2, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10f), Margin = new Padding(0, 4, 0, 0)
            };
            nick.HandleCreated += delegate { SendMessage(nick.Handle, EM_SETCUEBANNER, (IntPtr)1, "callsign"); };
            Button setNickButton = new Button { Name = "ModernChatSetNick", Text = "SET NICK", Width = 68, Height = RowHeight, Margin = Padding.Empty };
            StyleButton(setNickButton, Green, Green);
            setNickButton.Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);
            tips.SetToolTip(setNickButton, "Log in to the BATC chat with this nickname, or change it");

            Action applyNick = delegate
            {
                string n = nick.Text.Trim();
                if (n.Length == 0 || n.Equals("NONICK", StringComparison.OrdinalIgnoreCase)) { nick.Focus(); return; }
                bool changed = nickLabel == null || nickLabel.Text != n;
                if (nickLabel != null) nickLabel.Text = n;    // keep the user's own capitalisation
                if (settings != null) settings.nickname = n;
                try
                {
                    if (setNick != null) setNick.Invoke(form, null);
                    if (changed && richChat != null)
                        WebChatForm.AddChat(richChat, DateTime.Now.ToString("HH:mm"), "Chat", "You are now known as '" + n + "'");
                }
                catch (Exception ex)
                {
                    Exception inner = (ex as TargetInvocationException)?.InnerException ?? ex;
                    Serilog.Log.Warning(inner, "[BATC-CHAT] Could not set nick");
                }
            };
            setNickButton.Click += delegate { applyNick(); };
            nick.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                applyNick();
            };

            // ---- options
            CheckBox autoLogOn = new CheckBox
            {
                Name = "ModernChatAutoLogOn", Text = "AUTO LOG ON",
                Checked = settings != null && settings.gui_autologin, Margin = Padding.Empty
            };
            Latch(autoLogOn, 96);
            autoLogOn.CheckedChanged += delegate { if (settings != null) settings.gui_autologin = autoLogOn.Checked; };
            tips.SetToolTip(autoLogOn, "Set your nickname automatically when the chat connects");
            CheckBox hideReports = new CheckBox
            {
                Name = "ModernChatHideReports", Text = "HIDE REPORTS",
                Checked = settings != null && settings.hide_sigreports, Margin = Padding.Empty
            };
            Latch(hideReports, 100);
            hideReports.CheckedChanged += delegate { form.SetHideSignalReports(hideReports.Checked); };
            tips.SetToolTip(hideReports, "Leave signal reports (SigReport: ...) out of the chat. Nothing is deleted: switch it off and they are back.");
            if (onTop != null)
            {
                onTop.Parent = null;
                onTop.Text = "STAY ON TOP";
                onTop.Margin = Padding.Empty;
                Latch(onTop, 96);
            }

            // ---- dish
            TextBox dish = new TextBox
            {
                Name = "ModernChatDish", Width = 70,
                Text = settings != null ? (settings.dish_size ?? "") : "",
                BackColor = Surface2, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10f), Margin = new Padding(0, 4, 0, 0)
            };
            dish.HandleCreated += delegate { SendMessage(dish.Handle, EM_SETCUEBANNER, (IntPtr)1, "e.g. 1.2"); };
            dish.TextChanged += delegate { if (settings != null) settings.dish_size = dish.Text.Trim(); };
            tips.SetToolTip(dish, "Dish size, added to signal reports as \"Dish: 1.2m\". Leave empty to leave it out.");

            // ---- signal reports (the original buttons, so their handlers stay)
            Button[] reports = new Button[GlobalDefines.MaxReceivers];
            for (int i = 0; i < reports.Length; i++)
            {
                if (i < 4) reports[i] = Field<Button>(form, "btnSigReportTuner" + (i + 1));
                else
                {
                    // RX E-H (5-8 receivers): no designer button, the same report.
                    int tuner = i;
                    reports[i] = new Button { Name = "ModernSigReport" + i, Enabled = tuner < form.ReportTunerCount };
                    reports[i].Click += delegate { form.ReportForTuner(tuner); };
                }
                if (reports[i] == null) continue;
                reports[i].Parent = null;
                // "● A" in the receiver's colour, as on the tiles.
                reports[i].Text = "\u25CF " + (char)('A' + i);
                StyleButton(reports[i], ModernLastHeard.RxColours[i % ModernLastHeard.RxColours.Length], Border);
                reports[i].Tag = ModernLastHeard.RxColours[i % ModernLastHeard.RxColours.Length];   // the rounded style paints dot and letter in it
                reports[i].AutoEllipsis = false;
                reports[i].Size = new Size(44, RowHeight);
                reports[i].Font = new Font("Segoe UI Semibold", 8f, FontStyle.Bold);
                reports[i].Padding = Padding.Empty;
                reports[i].Margin = Padding.Empty;
                tips.SetToolTip(reports[i], "Put a signal report for RX " + (char)('A' + i) + " in the message box (and the clipboard)");
            }

            // ---- connected indicator
            // A pill like the main window's CONNECTED button: green when connected, grey otherwise.
            Label connected = new Label
            {
                Name = "ModernChatConnected", AutoSize = false, Text = "\u25CF Connecting\u2026",
                ForeColor = Muted, BackColor = Surface, Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Margin = Padding.Empty, Size = new Size(124, RowHeight)
            };
            connected.Paint += delegate(object sender, PaintEventArgs e)
            {
                bool isOn = connected.Text.IndexOf("Not", StringComparison.Ordinal) < 0 && connected.Text.IndexOf("Connecting", StringComparison.Ordinal) < 0;
                Color fill = isOn ? Color.FromArgb(17, 91, 59) : Color.FromArgb(75, 84, 95);
                Color edge = isOn ? Color.FromArgb(38, 140, 86) : Color.FromArgb(108, 119, 131);
                string label = isOn ? "CONNECTED" : connected.Text.IndexOf("Connecting", StringComparison.Ordinal) >= 0 ? "CONNECTING" : "NOT CONNECTED";
                ModernRoundedStyle.PaintPill(e.Graphics, connected, fill, edge, label, Color.White, connected.Font);
            };
            connected.TextChanged += delegate { connected.Invalidate(); };

            // ---- channel: QO-100 wideband or any BATC stream's chat
            Button channel = new Button { Name = "ModernChatChannel", Text = form.ChannelTitle + "  ▾", AutoSize = false, Height = RowHeight, Margin = Padding.Empty };
            StyleButton(channel, Text, Border);
            channel.Width = Math.Max(100, TextRenderer.MeasureText(channel.Text, channel.Font).Width + 16);
            tips.SetToolTip(channel, "Chat channel: the QO-100 wideband chat or a BATC stream's chat");
            channel.Click += async delegate
            {
                var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Surface2, ForeColor = Text, Font = new Font("Segoe UI", 9.5f) };
                Action<string, string> choose = (room, title) =>
                {
                    form.SwitchRoom(room, title);
                    channel.Text = form.ChannelTitle + "  ▾";
                    channel.Width = Math.Max(100, TextRenderer.MeasureText(channel.Text, channel.Font).Width + 16);
                };
                menu.Items.Add(WebChatForm.WidebandTitle, null, (s, e) => choose("", ""));
                menu.Items.Add(new ToolStripSeparator());
                var header = new ToolStripMenuItem("BATC streams live now") { Enabled = false };
                menu.Items.Add(header);
                try { await opentuner.MediaSources.Network.BatcDirectory.RefreshAsync(false); } catch { }
                var live = opentuner.MediaSources.Network.BatcDirectory.Streams.FindAll(st => st.Live);
                foreach (var st in live.Take(30))
                {
                    var stream = st;
                    menu.Items.Add(stream.Title + "   (" + stream.Group + ")", null, (s, e) => choose(stream.Name, stream.Title));
                }
                if (live.Count == 0) menu.Items.Add(new ToolStripMenuItem("(none, or the BATC list could not be read)") { Enabled = false });
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Other stream's chat…", null, (s, e) =>
                {
                    string name = AskStreamName(form);
                    if (!string.IsNullOrWhiteSpace(name)) choose(name.Trim().ToLowerInvariant(), name.Trim().ToUpperInvariant());
                });
                menu.Show(channel, new Point(0, channel.Height));
            };

            add(Caption("CHAT:"), 4);
            add(channel, 10);
            add(Caption("NICK:"), 4);
            add(RowField(nick, 120), 4);
            add(setNickButton, 10);
            add(autoLogOn, 6);
            add(hideReports, 10);
            Button chatSettings = new Button { Name = "ModernChatSettings", Text = "SETTINGS", Width = 70, Height = RowHeight, Margin = Padding.Empty };
            StyleButton(chatSettings, Text, Border);
            chatSettings.Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);
            tips.SetToolTip(chatSettings, "Chat settings: the signal report text, the chat's text size");
            chatSettings.Click += delegate { ShowChatSettings(form, settings); };
            target = rightBar;
            add(Caption("DISH (m):"), 4);
            add(RowField(dish, 80), 10);
            add(Caption("SIG REPORT:"), 4);
            for (int i = 0; i < reports.Length; i++)
                if (reports[i] != null) add(reports[i], i == reports.Length - 1 ? 10 : 4);
            if (onTop != null) add(onTop, 6);
            add(chatSettings, 6);      // far right, before CONNECTED
            add(connected, 0);

            form.Controls.Add(bar);
            // One line when both groups fit; otherwise the right group (dish, the RX A-H report
            // buttons, connected) goes on a line of its own under the left one, instead of
            // squeezing the left group into a narrow column (8 report buttons are ~600 px).
            Func<FlowLayoutPanel, int> oneLine = panel =>
            {
                int w = 0;
                foreach (Control c in panel.Controls) if (c.Visible) w += c.Width + c.Margin.Horizontal;
                return w;
            };
            bool sizing = false;
            Action sizeBar = delegate
            {
                if (sizing) return;
                sizing = true;
                try
                {
                    // Placed by hand, not docked: switching the right group between the right edge
                    // and its own line by docking left it off the edge after maximising.
                    Rectangle area = bar.DisplayRectangle;   // inside the padding
                    int inner = area.Width;
                    int leftNeed = oneLine(leftBar), rightNeed = oneLine(rightBar);
                    int rightW = rightNeed + rightBar.Padding.Horizontal;
                    bool stacked = leftNeed + rightW + 12 > inner;
                    int rightH = rightBar.GetPreferredSize(new Size(rightW, 0)).Height;
                    int leftW = Math.Max(100, stacked ? inner : inner - rightW - 12);
                    int leftH = leftBar.GetPreferredSize(new Size(leftW, 0)).Height;
                    Rectangle leftRect = new Rectangle(area.Left, area.Top, leftW, leftH);
                    Rectangle rightRect = stacked
                        ? new Rectangle(area.Left, area.Top + leftH + 6, Math.Min(rightW, inner), rightH)
                        : new Rectangle(area.Right - rightW, area.Top + Math.Max(0, (leftH - rightH) / 2), rightW, rightH);
                    if (leftBar.Bounds != leftRect) leftBar.Bounds = leftRect;
                    if (rightBar.Bounds != rightRect) rightBar.Bounds = rightRect;
                    int want = (stacked ? leftH + rightH + 6 : Math.Max(leftH, rightH)) + bar.Padding.Vertical;
                    if (bar.Height != want) { bar.Height = want; form.Invalidate(true); }
                    // Never narrower than the wider group on its own line.
                    int minWidth = Math.Max(640, Math.Max(leftNeed, rightNeed) + bar.Padding.Horizontal + (form.Width - form.ClientSize.Width) + 8);
                    if (form.MinimumSize.Width != minWidth) form.MinimumSize = new Size(minWidth, 420);
                }
                finally { sizing = false; }
            };
            bar.Resize += delegate { sizeBar(); };
            // Maximise / restore: once the window has its new size.
            form.SizeChanged += delegate { if (form.IsHandleCreated) form.BeginInvoke((MethodInvoker)delegate { sizeBar(); }); };
            sizeBar();
            BuildMessageRow(form, split);
            // Right-click menus (Copy / Paste) are not in the control tree, so
            // the global theme misses them: white text on the dark menu.
            foreach (string menuName in new[] { "chatContextMenuStrip", "textInputContextStrip" })
            {
                ContextMenuStrip menu = Field<ContextMenuStrip>(form, menuName);
                if (menu != null) ModernWindowTheme.ThemeContextMenu(menu);
            }
            // The minimum width follows the top bar (sizeBar): narrower, the transcript is unreadable.
            // Dock order: the Fill split container must be in front of the Top bar.
            if (split != null) split.BringToFront();
            if (box != null) box.Visible = false;
            if (status != null) status.Visible = false;

            // Only receivers that exist get a report button.
            for (int i = 0; i < reports.Length; i++)
                if (reports[i] != null) reports[i].Visible = reports[i].Enabled;
            sizeBar();

            Timer stateTimer = new Timer { Interval = 300 };
            stateTimer.Tick += delegate
            {
                if (form.IsDisposed)
                {
                    stateTimer.Stop();
                    stateTimer.Dispose();
                    return;
                }
                bool on = connectedLabel != null && (connectedLabel.Text ?? "").IndexOf("True", StringComparison.OrdinalIgnoreCase) >= 0;
                string text = on ? "● Connected" : "● Not connected";
                if (connected.Text != text)
                {
                    connected.Text = text;
                    connected.ForeColor = on ? Green : Red;
                }
                TextBox message = GetMessageBox(form);
                bool loggedIn = message != null && message.Enabled;
                Button send = form.Controls.Find("ModernChatSend", true).Length > 0 ? form.Controls.Find("ModernChatSend", true)[0] as Button : null;
                if (send != null && send.Enabled != loggedIn)
                {
                    send.Enabled = loggedIn;
                    send.BackColor = loggedIn ? Accent : Surface2;
                    send.ForeColor = loggedIn ? Color.White : Muted;
                    if (message != null)
                        SendMessage(message.Handle, EM_SETCUEBANNER, (IntPtr)1, loggedIn ? "Message (Enter to send)" : "Set your nick to chat");
                }
                string label = loggedIn ? "CHANGE" : "SET NICK";
                if (setNickButton.Text != label)
                {
                    setNickButton.Text = label;
                    setNickButton.ForeColor = loggedIn ? Cyan : Green;
                    setNickButton.FlatAppearance.BorderColor = loggedIn ? Border : Green;
                }
                for (int i = 4; i < reports.Length; i++)
                    if (reports[i] != null) reports[i].Enabled = i < form.ReportTunerCount;
                for (int i = 0; i < reports.Length; i++)
                    if (reports[i] != null && reports[i].Visible != reports[i].Enabled) { reports[i].Visible = reports[i].Enabled; sizeBar(); }
                sizeBar();   // "Connected" / "Not connected" changes the right group's width
            };
            stateTimer.Start();
        }
    }
}
