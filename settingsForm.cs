using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace opentuner
{
    public partial class settingsForm : Form
    {
        private CheckBox checkBoxRememberAudio, checkBoxRecordThrough;

        MainSettings _settings;

        public settingsForm(ref MainSettings settings)
        {
            InitializeComponent();
            ApplyModernSettingsStyle();

            _settings = settings;
            _settings.Normalize();   // one entry per receiver for all 8

            comboDefaultSource.SelectedIndex = _settings.default_source;
            comboMediaPlayer1.SelectedIndex = _settings.mediaplayer_preferences[0];
            comboMediaPlayer2.SelectedIndex = _settings.mediaplayer_preferences[1];
            comboMediaPlayer3.SelectedIndex = _settings.mediaplayer_preferences[2];
            comboMediaPlayer4.SelectedIndex = _settings.mediaplayer_preferences[3];

            checkWindowed1.Checked = _settings.mediaplayer_windowed[0];
            checkWindowed2.Checked = _settings.mediaplayer_windowed[1];
            checkWindowed3.Checked = _settings.mediaplayer_windowed[2];
            checkWindowed4.Checked = _settings.mediaplayer_windowed[3];

            txtStreaming1IP.Text = _settings.streamer_udp_hosts[0];
            txtStreaming2IP.Text = _settings.streamer_udp_hosts[1];
            txtStreaming3IP.Text = _settings.streamer_udp_hosts[2];
            txtStreaming4IP.Text = _settings.streamer_udp_hosts[3];

            txtStreaming1Port.Text = _settings.streamer_udp_ports[0].ToString();
            txtStreaming2Port.Text = _settings.streamer_udp_ports[1].ToString();
            txtStreaming3Port.Text = _settings.streamer_udp_ports[2].ToString();
            txtStreaming4Port.Text = _settings.streamer_udp_ports[3].ToString();

            txtSnapshotPath.Text = _settings.media_path;
            txtVideoPath.Text = _settings.media_video_path;

            checkBoxMuted.Checked = _settings.mute_at_startup;

            // Sticky mute / volume (modern window). Shares the audio group box.
            checkBoxMuted.Location = new System.Drawing.Point(checkBoxMuted.Left, 22);
            checkBoxRememberAudio = new CheckBox
            {
                Text = "Remember mute and volume per receiver",
                AutoSize = true,
                Location = new System.Drawing.Point(checkBoxMuted.Left, 48),
                Checked = _settings.remember_audio
            };
            checkBoxMuted.Parent.Controls.Add(checkBoxRememberAudio);
            checkBoxMuted.Enabled = !checkBoxRememberAudio.Checked;
            checkBoxRememberAudio.CheckedChanged += delegate { checkBoxMuted.Enabled = !checkBoxRememberAudio.Checked; };

            checkBoxRecordThrough = new CheckBox
            {
                Text = "Keep recording when a station drops (one file for a whole net)",
                AutoSize = true,
                Location = new System.Drawing.Point(20, btnSave.Top + 6),
                Checked = _settings.record_through_lost_lock
            };
            Controls.Add(checkBoxRecordThrough);
            BuildPlayerGrid();

            Shown += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    ModernSelectorFixPass.StyleDialogSelectors(this);
                });
            };
        }

        // ---- Media player per receiver for all 8 (after DH1RK's OpenReceiver): one player for all
        // receivers, or a grid with a player and "own window" for each. Replaces the four rows.
        private RadioButton radioOnePlayer, radioEachPlayer;
        private ComboBox comboAllPlayers;
        private RadioButton[,] playerChoice;
        private CheckBox[] playerWindow;
        private static readonly string[] PlayerNames = { "VLC", "FFmpeg", "MPV" };   // the settings' 0, 1, 2

        private void BuildPlayerGrid()
        {
            int n = GlobalDefines.MaxReceivers;
            Control box = comboMediaPlayer1.Parent;
            foreach (Control c in new Control[] { comboMediaPlayer1, comboMediaPlayer2, comboMediaPlayer3, comboMediaPlayer4,
                checkWindowed1, checkWindowed2, checkWindowed3, checkWindowed4, label1, label2, label7, label8 })
                if (c != null) c.Visible = false;

            int[] prefs = _settings.mediaplayer_preferences;
            bool[] win = _settings.mediaplayer_windowed;
            bool same = true;
            for (int i = 1; i < n; i++) same &= prefs[i] == prefs[0] && win[i] == win[0];

            int x0 = 18, y = comboMediaPlayer1.Top - 4;
            radioOnePlayer = new RadioButton { Text = "One player for all receivers:", AutoSize = true, Location = new Point(x0, y + 3), Checked = same };
            comboAllPlayers = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(250, y), Size = new Size(140, 24) };
            comboAllPlayers.Items.AddRange(PlayerNames);
            comboAllPlayers.SelectedIndex = Math.Max(0, Math.Min(2, prefs[0]));
            box.Controls.Add(radioOnePlayer);
            box.Controls.Add(comboAllPlayers);
            y += 30;
            radioEachPlayer = new RadioButton { Text = "A player for each receiver:", AutoSize = true, Location = new Point(x0, y), Checked = !same };
            box.Controls.Add(radioEachPlayer);
            y += 24;

            const int colW = 30, labelW = 70;
            int gx = x0 + labelW;
            for (int i = 0; i < n; i++)
                box.Controls.Add(new Label { Text = ((char)('A' + i)).ToString(), AutoSize = false, Size = new Size(colW, 18),
                    Location = new Point(gx + i * colW, y), TextAlign = ContentAlignment.MiddleCenter });
            y += 20;
            playerChoice = new RadioButton[n, 3];
            playerWindow = new CheckBox[n];
            // One panel per receiver, so each column's buttons are one group.
            for (int i = 0; i < n; i++)
            {
                var col = new Panel { Location = new Point(gx + i * colW, y), Size = new Size(colW, 3 * 22), BackColor = Color.Transparent };
                for (int k = 0; k < 3; k++)
                {
                    var rb = new RadioButton { AutoSize = false, Size = new Size(18, 18), Location = new Point((colW - 14) / 2, k * 22 + 2),
                        Checked = prefs[i] == k };
                    playerChoice[i, k] = rb;
                    col.Controls.Add(rb);
                }
                box.Controls.Add(col);
                playerWindow[i] = new CheckBox { AutoSize = false, Size = new Size(18, 18), Location = new Point(gx + i * colW + (colW - 14) / 2, y + 3 * 22 + 4),
                    Checked = win[i] };
                box.Controls.Add(playerWindow[i]);
            }
            for (int k = 0; k < 3; k++)
                box.Controls.Add(new Label { Text = PlayerNames[k], AutoSize = false, Size = new Size(labelW, 18), Location = new Point(x0, y + k * 22 + 2) });
            box.Controls.Add(new Label { Text = "Window", AutoSize = false, Size = new Size(labelW, 18), Location = new Point(x0, y + 3 * 22 + 4) });

            EventHandler mode = delegate
            {
                bool each = radioEachPlayer.Checked;
                comboAllPlayers.Enabled = !each;
                foreach (RadioButton rb in playerChoice) rb.Enabled = each;
                foreach (CheckBox cb in playerWindow) cb.Enabled = each;
            };
            radioOnePlayer.CheckedChanged += mode;
            radioEachPlayer.CheckedChanged += mode;
            mode(null, EventArgs.Empty);
        }

        private void SavePlayerGrid()
        {
            if (playerChoice == null) return;
            int n = GlobalDefines.MaxReceivers;
            for (int i = 0; i < n; i++)
            {
                if (radioOnePlayer.Checked)
                {
                    _settings.mediaplayer_preferences[i] = Math.Max(0, comboAllPlayers.SelectedIndex);
                    _settings.mediaplayer_windowed[i] = false;
                    continue;
                }
                for (int k = 0; k < 3; k++)
                    if (playerChoice[i, k].Checked) _settings.mediaplayer_preferences[i] = k;
                _settings.mediaplayer_windowed[i] = playerWindow[i].Checked;
            }
        }

        private void ApplyModernSettingsStyle()
        {
            ModernTheme.ApplyToForm(this);
            Text = "DATV-OT Settings";
            BackColor = ModernTheme.Background;
            ForeColor = ModernTheme.TextPrimary;
            Font = ModernTheme.FontBody;

            Control[] saveButtons = Controls.Find("button2", true);
            if (saveButtons.Length > 0)
            {
                Button save = saveButtons[0] as Button;
                if (save != null)
                {
                    save.BackColor = ModernTheme.Accent;
                    save.FlatAppearance.BorderColor = ModernTheme.Accent;
                    save.FlatAppearance.MouseOverBackColor = ModernTheme.AccentHover;
                    save.ForeColor = ModernTheme.TextPrimary;
                    save.Font = ModernTheme.FontBodySemibold;
                }
            }
        }

        private void button3_Click(object sender, EventArgs e)
        {
            this.DialogResult = DialogResult.Cancel;
            Close();
        }

        private void button2_Click(object sender, EventArgs e)
        {
            int streamingPort1 = 0;
            int streamingPort2 = 0;
            int streamingPort3 = 0;
            int streamingPort4 = 0;

            if (!int.TryParse(txtStreaming1Port.Text, out streamingPort1))
            {
                MessageBox.Show("Streaming Port 1 is invalid");
                return;
            }

            if (!int.TryParse(txtStreaming2Port.Text, out streamingPort2))
            {
                MessageBox.Show("Streaming Port 2 is invalid");
                return;
            }

            if (!int.TryParse(txtStreaming3Port.Text, out streamingPort3))
            {
                MessageBox.Show("Streaming Port 3 is invalid");
                return;
            }

            if (!int.TryParse(txtStreaming4Port.Text, out streamingPort4))
            {
                MessageBox.Show("Streaming Port 4 is invalid");
                return;
            }

            _settings.streamer_udp_ports[0] = streamingPort1;
            _settings.streamer_udp_ports[1] = streamingPort2;
            _settings.streamer_udp_ports[2] = streamingPort3;
            _settings.streamer_udp_ports[3] = streamingPort4;

            _settings.streamer_udp_hosts[0] = txtStreaming1IP.Text;
            _settings.streamer_udp_hosts[1] = txtStreaming2IP.Text;
            _settings.streamer_udp_hosts[2] = txtStreaming3IP.Text;
            _settings.streamer_udp_hosts[3] = txtStreaming4IP.Text;

            _settings.mediaplayer_preferences[0] = comboMediaPlayer1.SelectedIndex;
            _settings.mediaplayer_preferences[1] = comboMediaPlayer2.SelectedIndex;
            _settings.mediaplayer_preferences[2] = comboMediaPlayer3.SelectedIndex;
            _settings.mediaplayer_preferences[3] = comboMediaPlayer4.SelectedIndex;

            _settings.mediaplayer_windowed[0] = checkWindowed1.Checked;
            _settings.mediaplayer_windowed[1] = checkWindowed2.Checked;
            _settings.mediaplayer_windowed[2] = checkWindowed3.Checked;
            _settings.mediaplayer_windowed[3] = checkWindowed4.Checked;

            _settings.Normalize();
            SavePlayerGrid();
            _settings.media_path = txtSnapshotPath.Text;
            _settings.media_video_path = txtVideoPath.Text;
            _settings.default_source = comboDefaultSource.SelectedIndex;
            _settings.mute_at_startup = checkBoxMuted.Checked;
            if (checkBoxRememberAudio != null) _settings.remember_audio = checkBoxRememberAudio.Checked;
            if (checkBoxRecordThrough != null)
            {
                _settings.record_through_lost_lock = checkBoxRecordThrough.Checked;
                TSRecorder.KeepThroughLostLock = checkBoxRecordThrough.Checked;
            }

            this.DialogResult = DialogResult.OK;
            Close();
        }

        private void button1_Click(object sender, EventArgs e)
        {
            FolderBrowserDialog fbd = new FolderBrowserDialog();
            fbd.SelectedPath = txtSnapshotPath.Text;

            if (fbd.ShowDialog() == DialogResult.OK)
                txtSnapshotPath.Text = fbd.SelectedPath + "\\";
        }

        private void btnBrowseFolder1_Click(object sender, EventArgs e)
        {
            FolderBrowserDialog fbd = new FolderBrowserDialog();
            fbd.SelectedPath = txtVideoPath.Text;

            if (fbd.ShowDialog() == DialogResult.OK)
                txtVideoPath.Text = fbd.SelectedPath + "\\";
        }
    }
}
