using System;
using System.Drawing;
using System.Reflection;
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
                    ImproveNickDisplay(form);
                    BuildSidePanel(form, settings);
                }
                catch
                {
                    // Chat must still remain usable if the enhancement cannot be attached.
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

        private static void ImproveNickDisplay(WebChatForm form)
        {
            FieldInfo statusField = typeof(WebChatForm).GetField("statusStrip1", InstanceFields);
            StatusStrip status = statusField == null ? null : statusField.GetValue(form) as StatusStrip;
            if (status == null) return;

            status.AutoSize = false;
            status.Height = 30;
            status.BackColor = Surface;
            status.ForeColor = Text;
            status.SizingGrip = true;

            ToolStripStatusLabel nickLabel = GetNickLabel(form);
            if (nickLabel == null) return;

            string nick = nickLabel.Text;
            if (string.IsNullOrWhiteSpace(nick)) nick = "NONICK";
            // Keep the user's own capitalisation: this label is also the nick
            // that is sent to the chat and saved in the settings.
            nickLabel.Text = nick.Trim();

            if (status.Items["ModernBatcNickCaption"] == null)
            {
                ToolStripStatusLabel caption = new ToolStripStatusLabel
                {
                    Name = "ModernBatcNickCaption",
                    Text = "NICK:",
                    ForeColor = Text,
                    BackColor = Surface2,
                    Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                    Padding = new Padding(8, 3, 2, 3),
                    Margin = new Padding(2, 2, 0, 2)
                };

                int index = status.Items.IndexOf(nickLabel);
                if (index < 0) status.Items.Insert(0, caption);
                else status.Items.Insert(index, caption);
            }

            nickLabel.IsLink = true;
            nickLabel.LinkBehavior = LinkBehavior.NeverUnderline;
            nickLabel.LinkColor = Cyan;
            nickLabel.ActiveLinkColor = Green;
            nickLabel.VisitedLinkColor = Cyan;
            nickLabel.BackColor = Surface2;
            nickLabel.Font = new Font("Segoe UI Semibold", 11f, FontStyle.Bold);
            nickLabel.Padding = new Padding(2, 3, 10, 3);
            nickLabel.Margin = new Padding(0, 2, 4, 2);
            nickLabel.ToolTipText = "Click to set or change BATC chat nickname";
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

        // Left-hand panel under the user list: four signal report buttons sized to the
        // column, a Dish field for the report, and LOGIN with Stay on top beside it.
        // Everything is laid out from the panel's real width, so nothing spills into
        // the chat when the window theme or display scaling makes text larger.
        private static void BuildSidePanel(WebChatForm form, WebChatSettings settings)
        {
            GroupBox box = form.Controls.Find("groupBox1", true).Length > 0
                ? form.Controls.Find("groupBox1", true)[0] as GroupBox : null;
            if (box == null || box.Controls["ModernChatLogin"] != null) return;

            box.Text = "";
            box.BackColor = Surface;

            Button[] reports = new Button[4];
            string[] rx = { "A", "B", "C", "D" };
            for (int i = 0; i < 4; i++)
            {
                Control[] found = box.Controls.Find("btnSigReportTuner" + (i + 1), false);
                reports[i] = found.Length > 0 ? found[0] as Button : null;
                if (reports[i] == null) continue;
                reports[i].Text = "Signal Report RX " + rx[i];
                StyleButton(reports[i], Text, Border);
            }

            Label dishLabel = new Label
            {
                Name = "ModernChatDishLabel",
                Text = "Dish",
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Text,
                BackColor = Surface,
                Font = new Font("Segoe UI Semibold", 8.5f)
            };
            TextBox dish = new TextBox
            {
                Name = "ModernChatDish",
                Text = settings != null ? (settings.dish_size ?? "") : "",
                BackColor = Surface2,
                ForeColor = Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9f)
            };
            dish.HandleCreated += delegate { SendMessage(dish.Handle, EM_SETCUEBANNER, (IntPtr)1, "e.g. 1.2m"); };
            dish.TextChanged += delegate { if (settings != null) settings.dish_size = dish.Text.Trim(); };
            ToolTip tips = new ToolTip();
            tips.SetToolTip(dish, "Dish size, added to signal reports as \"Dish: 1.2m\". Leave empty to leave it out.");

            Button login = new Button { Name = "ModernChatLogin", Text = "LOGIN" };
            StyleButton(login, Green, Green);
            login.Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold);
            tips.SetToolTip(login, "Log in to the BATC chat, or change your nickname");

            CheckBox onTop = box.Controls.Find("checkStayOnTop", false).Length > 0
                ? box.Controls.Find("checkStayOnTop", false)[0] as CheckBox : null;
            if (onTop != null)
            {
                onTop.Text = "Stay on top";
                onTop.AutoSize = false;
                onTop.ForeColor = Text;
                onTop.BackColor = Surface;
            }

            box.Controls.Add(dishLabel);
            box.Controls.Add(dish);
            box.Controls.Add(login);

            ToolStripStatusLabel nickLabel = GetNickLabel(form);
            MethodInfo originalNickClick = typeof(WebChatForm).GetMethod("txtNick_Click", BindingFlags.Instance | BindingFlags.NonPublic);
            // Same path as clicking the nickname: the original dialog and setnick handler.
            login.Click += delegate
            {
                if (nickLabel == null || nickLabel.IsDisposed) return;
                try
                {
                    if (originalNickClick == null)
                        throw new MissingMethodException("WebChatForm.txtNick_Click was not found.");
                    originalNickClick.Invoke(form, new object[] { nickLabel, EventArgs.Empty });
                }
                catch (Exception ex)
                {
                    Exception inner = (ex as TargetInvocationException)?.InnerException ?? ex;
                    MessageBox.Show("BATC chat nickname could not be set.\r\n\r\n" + inner.Message,
                        "OpenTuner - BATC Chat", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            Action layout = delegate
            {
                const int margin = 8;
                const int rowHeight = 26;
                const int gap = 5;
                int width = Math.Max(60, box.ClientSize.Width - 2 * margin);
                int y = 10;
                foreach (Button report in reports)
                {
                    if (report == null) continue;
                    report.SetBounds(margin, y, width, rowHeight);
                    y += rowHeight + gap;
                }
                y += 2;
                int labelWidth = TextRenderer.MeasureText("Dish", dishLabel.Font).Width + 6;
                dishLabel.SetBounds(margin, y, labelWidth, dish.PreferredHeight);
                dish.SetBounds(margin + labelWidth, y, Math.Max(30, width - labelWidth), dish.PreferredHeight);
                y += Math.Max(rowHeight, dish.PreferredHeight) + gap + 2;

                // Stay on top gets the width its text needs (box + label); LOGIN takes the rest.
                int onTopWidth = onTop == null ? 0
                    : TextRenderer.MeasureText(onTop.Text, onTop.Font).Width + 22;
                int loginWidth = Math.Max(56, width - onTopWidth - 6);
                login.SetBounds(margin, y, loginWidth, rowHeight + 2);
                if (onTop != null)
                    onTop.SetBounds(margin + loginWidth + 6, y + 1, Math.Max(40, width - loginWidth - 6), rowHeight);
                y += rowHeight + 2 + margin;

                if (box.Height != y) box.Height = y;
            };
            box.Resize += delegate { layout(); };
            layout();

            Timer stateTimer = new Timer { Interval = 300 };
            stateTimer.Tick += delegate
            {
                if (form.IsDisposed)
                {
                    stateTimer.Stop();
                    stateTimer.Dispose();
                    return;
                }
                TextBox message = GetMessageBox(form);
                bool loggedIn = message != null && message.Enabled && nickLabel != null &&
                                !string.IsNullOrWhiteSpace(nickLabel.Text) &&
                                !string.Equals(nickLabel.Text.Trim(), "NONICK", StringComparison.OrdinalIgnoreCase);
                string text = loggedIn ? "CHANGE NICK" : "LOGIN";
                if (login.Text != text) login.Text = text;
                login.ForeColor = loggedIn ? Cyan : Green;
                login.FlatAppearance.BorderColor = loggedIn ? Border : Green;
            };
            stateTimer.Start();
        }
    }
}
