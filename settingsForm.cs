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

            Shown += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    ModernSelectorFixPass.StyleDialogSelectors(this);
                });
            };
        }

        private void ApplyModernSettingsStyle()
        {
            ModernTheme.ApplyToForm(this);
            Text = "OpenTuner Settings";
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
