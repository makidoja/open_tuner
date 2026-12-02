using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace opentuner.MediaSources.Longmynd
{
    public partial class LongmyndSettingsForm : Form
    {

        private LongmyndSettings _settings;
        public LongmyndSettingsForm(ref LongmyndSettings Settings)
        {
            InitializeComponent();
            _settings = Settings;

            comboHardwareInterface.SelectedIndex = _settings.DefaultInterface;
            txtWSIpAddress.Text = _settings.LongmyndWSHost;
            txtWSPort.Text = _settings.LongmyndWSPort.ToString();
            txtMqttIpAddress.Text = _settings.LongmyndMqttHost;
            txtMqttPort.Text = _settings.LongmyndMqttPort.ToString();
            txtBaseCmdTopic.Text = _settings.CmdTopic;
            txtTuner1FreqOffset.Text = _settings.Offset1.ToString();
            txtTSPort.Text = _settings.TS_Port.ToString();
            BuildAdvancedGroup();
        }

        // TS address / multicast, frequency correction and test mode (from DH1RK's fork).
        private TextBox txtTsAddress;
        private TextBox txtFreqCorrection;
        private CheckBox checkTestMode;

        private void BuildAdvancedGroup()
        {
            const int extra = 150;   // height of the group (+ margin)
            GroupBox group = new GroupBox
            {
                Text = "Advanced",
                Location = new Point(groupBox1.Left, groupBox1.Bottom + 10),
                Size = new Size(groupBox1.Width, extra - 14),
                ForeColor = groupBox1.ForeColor
            };
            int labelX = 20, boxX = txtTuner1FreqOffset.Left, boxW = txtTuner1FreqOffset.Width;

            group.Controls.Add(new Label { Text = "TS address:", Location = new Point(labelX, 30), AutoSize = true });
            txtTsAddress = new TextBox { Location = new Point(boxX, 27), Width = boxW, Text = _settings.TS_Address ?? "" };
            group.Controls.Add(txtTsAddress);
            group.Controls.Add(new Label
            {
                Text = "Blank = this PC. A multicast address lets several PCs watch.",
                Location = new Point(labelX, 54), Size = new Size(group.Width - 30, 18), ForeColor = Color.FromArgb(140, 160, 180)
            });

            group.Controls.Add(new Label { Text = "Freq correction (ppm):", Location = new Point(labelX, 81), AutoSize = true });
            txtFreqCorrection = new TextBox
            {
                Location = new Point(boxX, 78), Width = 90,
                Text = _settings.FreqCorrectionPpm.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
            };
            group.Controls.Add(txtFreqCorrection);

            checkTestMode = new CheckBox
            {
                Text = "Test mode: only receive the TS, no Longmynd control",
                Location = new Point(labelX, 108), AutoSize = true, Checked = _settings.TestMode
            };
            group.Controls.Add(checkTestMode);

            Controls.Add(group);
            // Buttons under the new group, and the window just tall enough for them.
            btnCancel.Top = btnSave.Top = group.Bottom + 12;
            ClientSize = new Size(ClientSize.Width, btnSave.Bottom + 14);
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            uint offset = 0;
            int wsport = 0;
            int mqttport = 0;
            int tsport = 0;

            if (!uint.TryParse(txtTuner1FreqOffset.Text, out offset))
            {
                MessageBox.Show("Invalid Offset");
                return;
            }

            if (!int.TryParse(txtWSPort.Text, out wsport))
            {
                MessageBox.Show("Invalid WS Port");
                return;
            }

            if (!int.TryParse(txtMqttPort.Text, out mqttport))
            {
                MessageBox.Show("Invalid Mqtt Port");
                return;
            }

            if (!int.TryParse(txtTSPort.Text, out tsport))
            {
                MessageBox.Show("Invalid TS Port");
                return;
            }

            string tsAddress = txtTsAddress.Text.Trim();
            System.Net.IPAddress parsed;
            if (tsAddress.Length > 0 && !System.Net.IPAddress.TryParse(tsAddress, out parsed))
            {
                MessageBox.Show("Invalid TS address (leave it blank for this PC)");
                return;
            }

            double ppm;
            if (!double.TryParse(txtFreqCorrection.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out ppm) || Math.Abs(ppm) > 1000)
            {
                MessageBox.Show("Invalid frequency correction (ppm, e.g. 0 or -2.5)");
                return;
            }

            _settings.TS_Address = tsAddress;
            _settings.FreqCorrectionPpm = ppm;
            _settings.TestMode = checkTestMode.Checked;
            _settings.DefaultInterface = (byte)comboHardwareInterface.SelectedIndex;
            _settings.TS_Port = tsport;
            _settings.LongmyndWSHost = txtWSIpAddress.Text;
            _settings.LongmyndWSPort = wsport;
            _settings.LongmyndMqttHost = txtMqttIpAddress.Text;
            _settings.LongmyndMqttPort  = mqttport;
            _settings.Offset1 = offset;
            _settings.CmdTopic = txtBaseCmdTopic.Text;

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
