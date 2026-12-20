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
            FlowLayoutPanel leftBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Surface, Margin = Padding.Empty };
            FlowLayoutPanel rightBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, WrapContents = false, AutoSize = true,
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
            Button setNickButton = new Button { Name = "ModernChatSetNick", Text = "SET NICK", Width = 84, Height = RowHeight, Margin = Padding.Empty };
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
                Name = "ModernChatAutoLogOn", Text = "Auto log on", AutoSize = true,
                Checked = settings != null && settings.gui_autologin,
                ForeColor = Text, BackColor = Surface, Font = new Font("Segoe UI", 9.5f),
                Margin = Padding.Empty
            };
            FitToRow(autoLogOn);
            autoLogOn.CheckedChanged += delegate { if (settings != null) settings.gui_autologin = autoLogOn.Checked; };
            tips.SetToolTip(autoLogOn, "Set your nickname automatically when the chat connects");
            if (onTop != null)
            {
                onTop.Parent = null;
                onTop.Text = "Stay on top";
                onTop.AutoSize = true;
                onTop.ForeColor = Text;
                onTop.BackColor = Surface;
                onTop.Font = new Font("Segoe UI", 9.5f);
                onTop.Margin = Padding.Empty;
                FitToRow(onTop);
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
                reports[i].Text = "RX " + (char)('A' + i);
                StyleButton(reports[i], Text, Border);
                reports[i].AutoEllipsis = false;
                reports[i].Size = new Size(56, RowHeight);
                reports[i].Margin = Padding.Empty;
                tips.SetToolTip(reports[i], "Put a signal report for RX " + (char)('A' + i) + " in the message box (and the clipboard)");
            }

            // ---- connected indicator
            Label connected = new Label
            {
                Name = "ModernChatConnected", AutoSize = true, Text = "● Connecting…",
                ForeColor = Muted, BackColor = Surface, Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                Margin = Padding.Empty
            };
            FitToRow(connected);
            // Status text changes ("Connected", "Disconnected"): keep the width fitting it.
            connected.TextChanged += delegate { connected.Width = TextRenderer.MeasureText(connected.Text, connected.Font).Width + 6; };

            // ---- channel: QO-100 wideband or any BATC stream's chat
            Button channel = new Button { Name = "ModernChatChannel", Text = form.ChannelTitle + "  ▾", AutoSize = false, Height = RowHeight, Margin = Padding.Empty };
            StyleButton(channel, Text, Border);
            channel.Width = Math.Max(120, TextRenderer.MeasureText(channel.Text, channel.Font).Width + 24);
            tips.SetToolTip(channel, "Chat channel: the QO-100 wideband chat or a BATC stream's chat");
            channel.Click += async delegate
            {
                var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Surface2, ForeColor = Text, Font = new Font("Segoe UI", 9.5f) };
                Action<string, string> choose = (room, title) =>
                {
                    form.SwitchRoom(room, title);
                    channel.Text = form.ChannelTitle + "  ▾";
                    channel.Width = Math.Max(120, TextRenderer.MeasureText(channel.Text, channel.Font).Width + 24);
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
            add(channel, 16);
            add(Caption("NICK:"), 4);
            add(RowField(nick, 130), 6);
            add(setNickButton, 16);
            add(autoLogOn, 10);
            if (onTop != null) add(onTop, 16);
            target = rightBar;
            add(Caption("DISH (m):"), 4);
            add(RowField(dish, 80), 16);
            add(Caption("SIG REPORT:"), 4);
            for (int i = 0; i < reports.Length; i++)
                if (reports[i] != null) add(reports[i], i == reports.Length - 1 ? 16 : 6);
            add(connected, 0);

            form.Controls.Add(bar);
            // Height follows the left group, which wraps only when the window is narrow.
            Action sizeBar = delegate
            {
                int leftWidth = Math.Max(100, bar.ClientSize.Width - bar.Padding.Horizontal - rightBar.Width);
                int h = Math.Max(leftBar.GetPreferredSize(new Size(leftWidth, 0)).Height, rightBar.PreferredSize.Height);
                int want = h + bar.Padding.Vertical;
                if (bar.Height != want) bar.Height = want;
            };
            bar.Resize += delegate { sizeBar(); };
            rightBar.SizeChanged += delegate { sizeBar(); };
            sizeBar();
            BuildMessageRow(form, split);
            // Right-click menus (Copy / Paste) are not in the control tree, so
            // the global theme misses them: white text on the dark menu.
            foreach (string menuName in new[] { "chatContextMenuStrip", "textInputContextStrip" })
            {
                ContextMenuStrip menu = Field<ContextMenuStrip>(form, menuName);
                if (menu != null) ModernWindowTheme.ThemeContextMenu(menu);
            }
            // Narrower than this the transcript wraps into an unreadable column.
            form.MinimumSize = new Size(900, 420);
            // Dock order: the Fill split container must be in front of the Top bar.
            if (split != null) split.BringToFront();
            if (box != null) box.Visible = false;
            if (status != null) status.Visible = false;

            // Only receivers that exist get a report button.
            for (int i = 0; i < reports.Length; i++)
                if (reports[i] != null) reports[i].Visible = reports[i].Enabled;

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
                    if (reports[i] != null && reports[i].Visible != reports[i].Enabled) reports[i].Visible = reports[i].Enabled;
            };
            stateTimer.Start();
        }
    }
}
