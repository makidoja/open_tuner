using SocketIOClient;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using Serilog;
using opentuner.ExtraFeatures.BATCWebchat;
using opentuner.MediaSources;

namespace opentuner
{
    public partial class WebChatForm : Form
    {
        static Font consoleFont; 
        static Font consoleFontBold;

        public string prop_title { set { this.Text = value; } }

        WebChatSettings _settings;
        OTSource _source;

        public WebChatForm(WebChatSettings Settings, OTSource Source)
        {
            InitializeComponent();

            // The legacy ListBox must not compete with the visible chat
            // transcript for Dock.Fill. Keep the input permanently docked
            // beneath the transcript rather than BringToFront on each show.
            lbChat.Visible = false;
            lbChat.Dock = DockStyle.None;
            richChat.Visible = true;
            richChat.Dock = DockStyle.Fill;
            richChat.BorderStyle = BorderStyle.None;
            txtMessage.Dock = DockStyle.Bottom;
            txtMessage.MinimumSize = new Size(0, 28);
            txtMessage.Height = 30;
            // Docking is applied from the back of the z-order to the front, so the
            // Fill control must be at the front (index 0) to take only the space
            // left above the Bottom-docked input. The reverse order made the
            // transcript fill the whole panel with the input laid over its last line.
            splitContainer1.Panel2.Controls.SetChildIndex(richChat, 0);
            splitContainer1.Panel2.Controls.SetChildIndex(txtMessage, 1);
            Shown += delegate { EnsureChatLayout(); };
            Resize += delegate { EnsureChatLayout(); };

            _settings = Settings;
            _source = Source;
            consoleFont = new Font("Consolas", _settings.chat_font_size);
            consoleFontBold = new Font("Consolas", _settings.chat_font_size + 1, FontStyle.Bold);
        }

        private void EnsureChatLayout()
        {
            if (IsDisposed || splitContainer1.IsDisposed) return;
            // The modern UI moves the message box into its own row with a SEND
            // button (ModernBatcChatEnhancements); that row manages the layout.
            if (txtMessage.Parent != splitContainer1.Panel2)
            {
                if (richChat.Dock != DockStyle.Fill) richChat.Dock = DockStyle.Fill;
                lbChat.Visible = false;
                return;
            }
            if (txtMessage.Dock != DockStyle.Bottom) txtMessage.Dock = DockStyle.Bottom;
            if (txtMessage.Height < 28) txtMessage.Height = 30;
            if (richChat.Dock != DockStyle.Fill) richChat.Dock = DockStyle.Fill;
            lbChat.Visible = false;
            Control.ControlCollection panel = splitContainer1.Panel2.Controls;
            if (panel.GetChildIndex(richChat) != 0 || panel.GetChildIndex(txtMessage) != 1)
            {
                panel.SetChildIndex(richChat, 0);
                panel.SetChildIndex(txtMessage, 1);
            }
        }

        private SocketIO client = null;

        private void wbchat_Load(object sender, EventArgs e)
        {
            if (_settings.nickname.Length > 0)
            {
                txtNick.Text = _settings.nickname;
            }
            else
            {
                txtNick.Text = "NONICK";
            }

            lbUsers.Font = consoleFontBold;
            lbUsers.ForeColor = Color.FromArgb(204, 204, 204);
            txtMessage.BackColor = Color.FromArgb(63, 70, 76);
            txtMessage.ForeColor = Color.FromArgb(204, 204, 204);
            txtMessage.Font = consoleFontBold;

            ConnectRoom(_settings.chat_room);

            if (_source.GetVideoSourceCount() > 0)
                btnSigReportTuner1.Enabled = true;
            if (_source.GetVideoSourceCount() > 1)
                btnSigReportTuner2.Enabled = true;
            if (_source.GetVideoSourceCount() > 2)
            {
                btnSigReportTuner3.Enabled = true;
                btnSigReportTuner4.Enabled = true;
            }
            // Socket.IO connects asynchronously; never block the UI thread
            // here waiting up to 20 seconds. Auto-login runs in OnConnected.
        }

        // ---- chat channels: the QO-100 wideband chat, or any BATC stream's chat room.
        // Both use the same Socket.IO events; a stream's room is its stream name
        // (batc.org.uk/live/<name>), served from batc.org.uk/live-chat.
        public const string WidebandTitle = "QO-100 Wideband";

        public string ChannelTitle => string.IsNullOrWhiteSpace(_settings.chat_room) ? WidebandTitle
            : string.IsNullOrWhiteSpace(_settings.chat_room_title) ? _settings.chat_room : _settings.chat_room_title;

        /// <summary>Switch the chat to another channel ("" = QO-100 wideband).</summary>
        public void SwitchRoom(string room, string title)
        {
            room = (room ?? "").Trim();
            _settings.chat_room = room;
            _settings.chat_room_title = (title ?? "").Trim();
            var old = client;
            client = null;
            if (old != null)
            {
                try { old.DisconnectAsync().ContinueWith(_ => { try { old.Dispose(); } catch { } }); } catch { }
            }
            lock (_messages) _messages.Clear();
            try { richChat.Clear(); lbUsers.Items.Clear(); } catch { }
            ConnectRoom(room);
        }

        /// <summary>Ask the Socket.IO client for Engine.IO protocol 3 (Socket.IO 2.x servers).</summary>
        internal static void UseEngineIo3(SocketIOOptions options)
        {
            try
            {
                var p = options.GetType().GetProperty("EIO");
                if (p == null || !p.CanWrite) return;
                var t = p.PropertyType;
                p.SetValue(options, t.IsEnum ? Enum.ToObject(t, 3) : Convert.ChangeType(3, t));
            }
            catch (Exception ex) { Log.Warning("[BATC-CHAT] Could not select Engine.IO 3: " + ex.Message); }
        }

        private void ConnectRoom(string room)
        {
            bool wideband = string.IsNullOrWhiteSpace(room) || room == "eshail-wb";
            string server = wideband ? "https://eshail.batc.org.uk/" : "https://batc.org.uk/";
            string path = wideband ? "/wb/chat/socket.io" : "/live-chat/socket.io";
            var options = new SocketIOOptions
            {
                Path = path,
                Query = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("room", wideband ? "eshail-wb" : room),
                    }
            };
            // The stream chats on batc.org.uk run an older Socket.IO 2.x server
            // (Engine.IO 3); the wideband chat runs Engine.IO 4.
            if (!wideband) UseEngineIo3(options);
            client = new SocketIO(server, options);

            client.OnConnected += Client_OnConnected;
            client.OnDisconnected += Client_OnDisconnected;

            Action<SocketIOResponse> callbackHistory = new Action<SocketIOResponse>(onHistoryCallback);
            Action<SocketIOResponse> callbackMessage = new Action<SocketIOResponse>(onMessageCallback);
            Action<SocketIOResponse> callbackNicks = new Action<SocketIOResponse>(onNicksCallback);
            Action<SocketIOResponse> callbackViewers = new Action<SocketIOResponse>(onViewersCallback);

            client.On("history", callbackHistory);
            client.On("message", callbackMessage);
            client.On("nicks", callbackNicks);
            client.On("viewers", callbackViewers);

            AddChat(richChat, "", "", "Connecting to " + ChannelTitle + "...");
            Text = ChannelTitle + " Chat";
            client.OnError += delegate (object errorSender, string error)
            {
                Log.Warning("[BATC-CHAT] Socket.IO error: " + error);
            };
            Log.Information("[BATC-CHAT] Connecting to {Server}{Path} room {Room}", server, path, wideband ? "eshail-wb" : room);
            try
            {
                // Fire and forget, but record why it failed instead of sitting
                // on "Connecting..." with nothing in the log.
                client.ConnectAsync().ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        Exception ex = t.Exception != null ? t.Exception.GetBaseException() : null;
                        Log.Error(ex, "[BATC-CHAT] Connection failed");
                        ShowChatStatus("Chat connection failed: " + (ex != null ? ex.Message : "unknown error"));
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[BATC-CHAT] Could not start the chat connection");
                AddChat(richChat, "", "", "Chat connection failed: " + ex.Message);
            }
        }

        private void ShowChatStatus(string text)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!IsDisposed) AddChat(richChat, "", "", text);
                });
            }
            catch (InvalidOperationException) { }
        }

        private void Client_OnDisconnected(object sender, string e)
        {
            Log.Information("[BATC-CHAT] Disconnected: " + e);
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    lblConnected.Text = "Connected: False";
                    txtMessage.Enabled = false;
                });
            }
            catch (InvalidOperationException) { }
        }

        private delegate void UpdateLBDelegate(System.Windows.Forms.ListBox LB, Object obj);

        public static void AddItem(System.Windows.Forms.ListBox LB, Object obj)
        {
            if (LB.InvokeRequired)
            {
                UpdateLBDelegate ulb = new UpdateLBDelegate(AddItem);
                
                    LB.Invoke(ulb, new object[] { LB, obj });
            }
            else
            {
                if (LB.Items.Count > 1000)
                {
                    LB.Items.Remove(0);
                }

                int i = LB.Items.Add(obj);
                LB.TopIndex = i;
            }
        }

        private delegate void UpdateFormTitle(WebChatForm frm, string new_title);

        public void updateTitle(WebChatForm frm, string new_title)
        {

            if (frm.InvokeRequired)
            {
                UpdateFormTitle ulb = new UpdateFormTitle(updateTitle);

                    frm.Invoke(ulb, new object[] { frm, new_title });
            }
            else
            {
                frm.prop_title = new_title;
            }
        }

        private delegate void UpdateRTBDelegate(RichTextBox LB, string tstr, string nick, string msg);

        public static void AddChat(RichTextBox rtb, string tstr, string nick, string msg)
        {
            if (rtb.InvokeRequired)
            {
                UpdateRTBDelegate ulb = new UpdateRTBDelegate(AddChat);
                
                rtb.Invoke(ulb, new object[] { rtb, tstr, nick, msg });
            }
            else
            {
                // 204, 204, 204
                rtb.SelectionStart = rtb.TextLength;
                rtb.ScrollToCaret();
                rtb.SelectionFont = consoleFont;
                rtb.SelectionColor = Color.FromArgb(204, 204, 204);
                rtb.SelectionStart = rtb.TextLength;
                rtb.AppendText(tstr);

                rtb.SelectionFont = consoleFontBold;
                rtb.SelectionStart = rtb.TextLength;
                rtb.SelectionLength = 0;
                rtb.SelectionColor = Color.FromArgb(251, 222, 45);
                rtb.AppendText(" <" + nick + "> ");

                rtb.SelectionFont = consoleFont;
                rtb.SelectionColor = Color.FromArgb(204, 204, 204);
                rtb.SelectionStart = rtb.TextLength;
                rtb.AppendText(msg + "\n");
                rtb.SelectionStart = rtb.TextLength;
                rtb.ScrollToCaret();
            }
        }

        // Every message of this channel, so hidden signal reports come back when they are shown again.
        private sealed class ChatLine { public string Time, Nick, Message; }
        private readonly List<ChatLine> _messages = new List<ChatLine>();
        private const int MaxMessages = 1500;

        /// <summary>A signal report, as sent by OpenTuner, DATV-OT, OpenReceiver and others.</summary>
        internal static bool IsSignalReport(string message)
        {
            return message != null && message.IndexOf("SigReport:", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ShowMessage(string time, string nick, string message)
        {
            lock (_messages)
            {
                _messages.Add(new ChatLine { Time = time, Nick = nick, Message = message });
                if (_messages.Count > MaxMessages) _messages.RemoveAt(0);
            }
            if (_settings.hide_sigreports && IsSignalReport(message)) return;
            AddChat(richChat, time, nick, message);
        }

        /// <summary>HIDE REPORTS: leave signal reports out of the transcript, or show them again.</summary>
        internal void SetHideSignalReports(bool hide)
        {
            if (_settings.hide_sigreports == hide) return;
            _settings.hide_sigreports = hide;
            ChatLine[] lines;
            lock (_messages) lines = _messages.ToArray();
            ClearChat(richChat);
            foreach (ChatLine line in lines)
                if (!hide || !IsSignalReport(line.Message)) AddChat(richChat, line.Time, line.Nick, line.Message);
        }

        private delegate void ClearRTBDelegate(RichTextBox rtb);

        public static void ClearChat(RichTextBox rtb)
        {
            if (rtb.InvokeRequired)
            {
                ClearRTBDelegate crd = new ClearRTBDelegate(ClearChat);
                    rtb.Invoke(crd, new Object[] { rtb });
            }
            else
            {
                rtb.Clear();
            }
        }

        public static void ClearAll(System.Windows.Forms.ListBox LB, Object obj)
        {
            if (LB.InvokeRequired)
            {
                UpdateLBDelegate ulb = new UpdateLBDelegate(ClearAll);
                LB.Invoke(ulb, new object[] { LB, obj });
            }
            else
            {
                LB.Items.Clear();
            }
        }

        private void initUsers(SocketIOResponse response)
        {
            ClearAll(lbUsers, "");

            var nicks = response.GetValue(0).GetProperty("nicks").EnumerateArray();

            foreach (System.Text.Json.JsonElement nick in nicks)
            {
                AddItem(lbUsers, nick.ToString());
            }
        }

        private void initHistory(SocketIOResponse response)
        {
            //ClearAll(lbChat, "");
            lock (_messages) _messages.Clear();
            ClearChat(richChat);

            var history = response.GetValue(0).GetProperty("history").EnumerateArray();

            foreach (System.Text.Json.JsonElement hist_item in history)
            {
                string time = hist_item.GetProperty("time").ToString();
                DateTime timeobj = Convert.ToDateTime(time);

                //string historymsg = timeobj.ToString("HH:mm") + " <" + hist_item.GetProperty("name").ToString() + ">" + " " + hist_item.GetProperty("message").ToString();
                //AddItem(lbChat, historymsg);
                ShowMessage(timeobj.ToString("HH:mm"), hist_item.GetProperty("name").ToString(), hist_item.GetProperty("message").ToString());
            }
        }

        private void onViewersCallback(SocketIOResponse response)
        {
            updateTitle(this, ChannelTitle + " Chat - Viewers: " + response.GetValue(0).GetProperty("num").ToString());
        }

        private void onMessageCallback(SocketIOResponse response)
        {
            var newMessage = response.GetValue(0);
            string time = newMessage.GetProperty("time").ToString();
            DateTime timeobj = Convert.ToDateTime(time);
            //string newMsg = timeobj.ToString("HH:mm") + " <" + newMessage.GetProperty("name").ToString() + ">" + " " + newMessage.GetProperty("message").ToString();
            //AddItem(lbChat, newMsg);

            ShowMessage(timeobj.ToString("HH:mm"), newMessage.GetProperty("name").ToString(), newMessage.GetProperty("message").ToString());
        }

        private void onNicksCallback(SocketIOResponse response)
        {
            initUsers(response);
        }

        private void onHistoryCallback(SocketIOResponse response)
        {
            initUsers(response);
            initHistory(response);
        }

        class nickInfo
        {
            [JsonPropertyName("nick")]
            public string nick { get; set; }
        }

        class chatMessage
        {
            [JsonPropertyName("message")]
            public string message { get; set; }
        }

        private void Client_OnConnected(object sender, EventArgs e)
        {
            Log.Information("Connected socketio");
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    lblConnected.Text = "Connected: True";
                    if (_settings.gui_autologin) setNick();
                });
            }
            catch (InvalidOperationException) { }
        }

        private void setNick()
        {
            if (client != null && client.Connected)
            {
                string nick = txtNick.Text.Trim();

                if (nick.Length > 0 && nick != "NONICK")
                {
                    client.EmitAsync("setnick", new nickInfo { nick = nick });
                    txtMessage.Enabled = true;
                    AddItem(lbChat, "*** Your nick is set to " + nick + " ***");
                    _settings.nickname = nick;
                }
            }
        }

        private void btnSetNick_Click(object sender, EventArgs e)
        {
            setNick();
        }

        private void btnSend_Click(object sender, EventArgs e)
        {
            sendMessage();
        }

        private void sendMessage()
        {
            if (client != null && client.Connected)
            {
                string msg = txtMessage.Text.Trim();

                if (msg.Length > 0)
                {
                    client.EmitAsync("message", new chatMessage { message = msg });
                }

                txtMessage.Text = "";
            }

        }

        private void txtMessage_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == 13)
            {
                sendMessage();
            }
        }

        private void wbchat_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        }

        private void lbUsers_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (txtMessage.Enabled && lbUsers.SelectedIndex >= 0)
            {
                string selectedName = lbUsers.SelectedItem.ToString();
                txtMessage.Text = txtMessage.Text + " @" + selectedName + " ";
            }
        }

        private void checkStayOnTop_CheckedChanged(object sender, EventArgs e)
        {
            
            if ( checkStayOnTop.Checked )
            {
                TopMost = true;
            }
            else
            {
                TopMost = false;
            }
           
        }

        private void copySelectedTextToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Clipboard.SetText(richChat.SelectedText, TextDataFormat.UnicodeText);
        }

        private void txtNick_Click(object sender, EventArgs e)
        {
            setnickdialog nickDialog = new setnickdialog();

            nickDialog.txtNick.Text = txtNick.Text;

            _settings.nickname = txtNick.Text;

            if (nickDialog.ShowDialog() == DialogResult.OK)
            {
                txtNick.Text = nickDialog.txtNick.Text;
                setNick();

                if (txtNick.Text.Length > 0 && txtNick.Text != "NONICK")
                {
                    DateTime timeobj = DateTime.Now;
                    AddChat(richChat, timeobj.ToString("HH:mm"), "Chat", "You are now known as '" + txtNick.Text + "'");
                }
            }
        }

        private void lbChat_Resize(object sender, EventArgs e)
        {
        }

        private void richChat_LinkClicked(object sender, LinkClickedEventArgs e)
        {
            if (MessageBox.Show("Are you sure you want to follow this link?", "Warning", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                System.Diagnostics.Process.Start(e.LinkText);
            }
        }

        private void lbUsers_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (lbUsers.SelectedIndex > 0)
            {
                // from Chris - DH3CS
                string user = lbUsers.GetItemText(lbUsers.SelectedItem);

                try
                {
                    richChat.SelectionStart = 0;
                    richChat.SelectionLength = richChat.Text.Length - 1;
                    richChat.SelectionBackColor = Color.FromArgb(63, 70, 76);
                    // set the current caret position to the end, if nothing will be found
                    richChat.SelectionStart = richChat.Text.Length;

                    foreach (Match match in Regex.Matches(richChat.Text, user))
                    {
                        richChat.SelectionStart = match.Index;
                        richChat.SelectionLength = match.Length;
                        richChat.SelectionBackColor = Color.FromArgb(0, 255, 0);
                    }
                    // scroll it automatically
                    richChat.ScrollToCaret();
                }
                catch { }
            }
            else
            {
                richChat.SelectionStart = 0;
                richChat.SelectionLength = richChat.Text.Length - 1;
                richChat.SelectionBackColor = Color.FromArgb(63, 70, 76);
                richChat.SelectionStart = richChat.Text.Length;
                richChat.ScrollToCaret();
            }
        }

        private void lbUsers_MouseClick(object sender, MouseEventArgs e)
        {
        }

        private void lbUsers_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { lbUsers.SelectedIndex = -1; }
        }

        // Paste: insert at the cursor (replacing only any highlighted text), as Ctrl+V does.
        // It used to replace the whole message with the clipboard.
        private void selectAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!Clipboard.ContainsText()) return;
            txtMessage.Focus();
            txtMessage.SelectedText = Clipboard.GetText().Replace("\r", " ").Replace("\n", " ");
        }

        private void getSignalReportData(int tuner)
        {
            var data = _source.GetSignalData(tuner);

            //string signalReport = "SigReport: " + lblServiceName.Text.ToString() + "/" + lblServiceProvider.Text.ToString() + " - " + lbldbMargin.Text.ToString() + " (" + lblMer.Text.ToString() + ") - " + lblSR.Text.ToString() + "" + " - " + (freq).ToString() + " ";
            // Video type, MODCOD and TS errors ({CODEC}, {MODCOD}, {TSERR}); the old default
            // template is upgraded to the new one that includes them.
            string signalReport = SigReportExtras.Apply(_settings.sigreport_template, tuner);

            // SigReport: {SN}/{SP} - {DBM} - ({MER}) - {MODCOD} - {CODEC} - {SR} - {FREQ} - TS err: {TSERR}

            signalReport = signalReport.Replace("{SN}", data["ServiceName"]);
            signalReport = signalReport.Replace("{SP}", data["ServiceProvider"]);
            signalReport = signalReport.Replace("{DBM}", data["dbMargin"]);
            signalReport = signalReport.Replace("{MER}", data["Mer"] + " dB");
            signalReport = signalReport.Replace("{SR}", data["SR"] + "");
            signalReport = signalReport.Replace("{FREQ}", data["Frequency"] + "");

            // Dish size: {DISH} in the template, otherwise appended when set.
            string dish = FormatDish(_settings.dish_size);
            if (signalReport.Contains("{DISH}"))
                signalReport = signalReport.Replace("{DISH}", dish);
            else if (dish.Length > 0)
                signalReport = signalReport.TrimEnd() + " - Dish: " + dish;

            txtMessage.Text = signalReport;

            Clipboard.SetText(signalReport);
        }

        // "1.2" -> "1.2m"; text that already has a unit ("120cm", "1.2 m") is kept as typed.
        private static string FormatDish(string dish)
        {
            if (string.IsNullOrWhiteSpace(dish)) return "";
            dish = dish.Trim();
            double metres;
            if (double.TryParse(dish.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out metres))
                return dish + "m";
            return dish;
        }

        /// <summary>A signal report for any receiver (RX E-H have no designer button).</summary>
        internal void ReportForTuner(int tuner) { if (tuner >= 0 && tuner < _source.GetVideoSourceCount()) getSignalReportData(tuner); }
        internal int ReportTunerCount { get { try { return _source.GetVideoSourceCount(); } catch { return 0; } } }

        private void btnSigReportTuner1_Click(object sender, EventArgs e)
        {
            getSignalReportData(0);
        }

        private void btnSigReportTuner2_Click(object sender, EventArgs e)
        {
            getSignalReportData(1);
        }

        private void btnSigReportTuner3_Click(object sender, EventArgs e)
        {
            getSignalReportData(2);
        }

        private void btnSigReportTuner4_Click(object sender, EventArgs e)
        {
            getSignalReportData(3);
        }
    }
}
