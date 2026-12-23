using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace opentuner.MediaSources.Minitiouner
{
    public partial class MinitiounerSettingsForm : Form
    {
        private MinitiounerSettings _settings;
        public MinitiounerSettingsForm(ref MinitiounerSettings Settings)
        {
            InitializeComponent();
            _settings = Settings;

            // Every MiniTiouner interface (FTDI module, PicoTuner) is USB: the IP address box,
            // left over from the original form, was never used and only confused people.
            label2.Visible = false;
            txtIpAddress.Visible = false;
            int dy = txtIpAddress.Bottom - comboHardwareInterface.Bottom;
            groupHardwareInterface.Height -= dy;
            foreach (Control c in new Control[] { groupBox1, btnSave, btnCancel }) c.Top -= dy;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height - dy);

            comboHardwareInterface.SelectedIndex = _settings.DefaultInterface;
            // Offsets are stored in kHz but shown and entered in MHz.
            txtTuner1FreqOffset.Text = KHzToMHzText(_settings.Offset1);
            txtTuner2FreqOffset.Text = KHzToMHzText(_settings.Offset2);
            comboSupplyADefault.SelectedIndex = _settings.DefaultLnbASupply;
            comboSupplyBDefault.SelectedIndex = _settings.DefaultLnbBSupply;
            ComboDefaultRFInput.SelectedIndex = _settings.DefaultRFInput;

            // These are start-up defaults only. While running, LO and LNB supply
            // are changed live from the main window's LO box / L tick and LNB
            // selectors, which do not write back here.
            groupBox1.Text = "Default Tuner Properties";
            label3.Text = "Tuner 1 LO (MHz):";
            label4.Text = "Tuner 2 LO (MHz):";

            // Start on: the beacon, a set frequency, or the last used (asked for by G3UIS).
            var startGroup = new GroupBox { Text = "Start Frequency", Location = new Point(groupBox1.Left, groupBox1.Bottom + 8), Size = new Size(groupBox1.Width, 118) };
            startGroup.Controls.Add(new Label { Text = "Start on:", Location = new Point(21, 30), AutoSize = true });
            _startMode.Items.AddRange(new object[] { "QO-100 beacon (10491.500, 1500 kS)", "This frequency", "Last frequency used" });
            _startMode.SetBounds(179, 26, 212, 24);
            _startMode.SelectedIndex = Math.Min(2, (int)_settings.StartMode);
            startGroup.Controls.Add(_startMode);
            startGroup.Controls.Add(new Label { Text = "Frequency (MHz):", Location = new Point(21, 61), AutoSize = true });
            _startFreq.SetBounds(179, 57, 120, 22);
            _startFreq.Text = (_settings.StartFrequency / 1000M).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
            startGroup.Controls.Add(_startFreq);
            startGroup.Controls.Add(new Label { Text = "SR (kS):", Location = new Point(21, 90), AutoSize = true });
            _startSr.SetBounds(179, 86, 120, 22);
            _startSr.Text = _settings.StartSR.ToString(System.Globalization.CultureInfo.InvariantCulture);
            startGroup.Controls.Add(_startSr);
            _startMode.SelectedIndexChanged += delegate { _startFreq.Enabled = _startSr.Enabled = _startMode.SelectedIndex == 1; };
            _startFreq.Enabled = _startSr.Enabled = _startMode.SelectedIndex == 1;
            Controls.Add(startGroup);
            int grow = startGroup.Height + 8;
            btnSave.Top += grow; btnCancel.Top += grow;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + grow);
        }

        private readonly ComboBox _startMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox _startFreq = new TextBox();
        private readonly TextBox _startSr = new TextBox();

        private static string KHzToMHzText(uint kHz)
        {
            return (kHz / 1000M).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " MHz";
        }

        // Accepts "9750 MHz", "9750", "9750.0" or "9750,0"; 0 means no LO (direct).
        private static bool TryParseMHzToKHz(string text, out uint kHz)
        {
            kHz = 0;
            decimal mhz;
            string s = (text ?? string.Empty).Trim();
            if (s.EndsWith("MHz", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 3).Trim();
            s = s.Replace(',', '.');
            if (!decimal.TryParse(s, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out mhz))
                return false;
            if (mhz < 0 || mhz > 15000) return false;
            kHz = (uint)Math.Round(mhz * 1000M);
            return true;
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            uint offset1 = 0;
            if (!TryParseMHzToKHz(txtTuner1FreqOffset.Text, out offset1))
            {
                MessageBox.Show("Invalid Tuner 1 LO. Enter MHz, e.g. 9750 (or 0 for none).");
                return;
            }

            uint offset2 = 0;
            if (!TryParseMHzToKHz(txtTuner2FreqOffset.Text, out offset2))
            {
                MessageBox.Show("Invalid Tuner 2 LO. Enter MHz, e.g. 9750 (or 0 for none).");
                return;
            }

            _settings.DefaultInterface = (byte)comboHardwareInterface.SelectedIndex;
            _settings.DefaultLnbASupply = (byte)comboSupplyADefault.SelectedIndex;
            _settings.DefaultLnbBSupply = (byte)comboSupplyBDefault.SelectedIndex;
            _settings.DefaultRFInput = (byte)ComboDefaultRFInput.SelectedIndex;

            uint startKHz = _settings.StartFrequency, startSr = _settings.StartSR;
            if (_startMode.SelectedIndex == 1)
            {
                if (!TryParseMHzToKHz(_startFreq.Text, out startKHz) || startKHz == 0)
                {
                    MessageBox.Show("Invalid start frequency. Enter MHz, e.g. 10491.500 (the downlink: the LO is taken off).");
                    return;
                }
                if (!uint.TryParse(_startSr.Text.Trim(), out startSr) || startSr < 33 || startSr > 30000)
                {
                    MessageBox.Show("Invalid start SR. Enter kS, e.g. 1500 or 333.");
                    return;
                }
            }
            _settings.StartMode = (byte)Math.Max(0, _startMode.SelectedIndex);
            _settings.StartFrequency = startKHz;
            _settings.StartSR = startSr;

            _settings.Offset1 = offset1;
            _settings.Offset2 = offset2;

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
